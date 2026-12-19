using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public sealed class DocRow
    {
        public int Id { get; init; }
        public string Folder { get; init; } = "";
        public string Name { get; init; } = "";
        public long Size { get; init; }
        public string Author { get; init; } = "";
        public int AuthorId { get; init; }
        public DateTime CreatedAt { get; init; }
        public bool CanDelete { get; init; }
        public string Ext => Path.GetExtension(Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 and <= 5 } e ? e : "ФАЙЛ";
    }

    public sealed class DocFolder
    {
        public string Name { get; init; } = "";
        public int Count { get; init; }
        public long Size { get; init; }
    }

    public sealed class DocumentsIndexModel
    {
        public List<DocFolder> Folders { get; set; } = new();
        public List<DocRow> Files { get; set; } = new();
        public string Folder { get; set; } = "";
        public string Query { get; set; } = "";
        public long UsedBytes { get; set; }
        public long QuotaBytes { get; set; }
        public int TotalFiles { get; set; }
        public bool CanUpload { get; set; }
    }

    /// <summary>
    /// «Документы»: общие файлы организации по папкам. Видят все участники, загружают — с правом «Загружать файлы»,
    /// удаляет автор или администратор. Файлы хранятся в базе (как вложения чата), поэтому есть лимит на организацию.
    /// </summary>
    public class DocumentsController : WorkspaceBase
    {
        public const int MaxFileBytes = ChatService.MaxFileBytes;
        public const long QuotaBytes = 100L * 1024 * 1024;
        // Не больше 5 файлов за раз: у бесплатного сервера мало памяти, а файл целиком держится в ней до записи в базу.
        public const int MaxFolder = 40, MaxFilesPerUpload = 5;

        public DocumentsController(AppDbContext db) : base(db) { }
        protected override string Area => "Docs";
        protected override string HomeUrl => "/Documents/Index";

        public static string CleanFolder(string? folder)
        {
            var f = new string((folder ?? "").Where(c => !char.IsControl(c) && c != '/' && c != '\\').ToArray()).Trim();
            if (f.Length > MaxFolder) f = f[..MaxFolder].Trim();
            return f;
        }

        public static string SizeLabel(long b) =>
            b < 1024 ? $"{b} Б" : b < 1024 * 1024 ? $"{b / 1024.0:0.#} КБ" : $"{b / 1024.0 / 1024.0:0.#} МБ";

        private bool CanUpload(WsCtx ctx) => ctx.Can("Загружать файлы");

        public async Task<IActionResult> Index(string? folder, string? q)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();

            var all = await Db.OrgDocuments.AsNoTracking().Where(d => d.OrganizationId == ctx.Org.Id)
                .Select(d => new { d.Id, d.Folder, d.Name, d.Size, d.UploadedById, d.CreatedAt })
                .ToListAsync();
            var authorIds = all.Select(a => a.UploadedById).Distinct().ToList();
            var authors = await Db.Users.AsNoTracking().Where(u => authorIds.Contains(u.Id))
                .Select(u => new { u.Id, u.Name, u.Login }).ToDictionaryAsync(u => u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Login : u.Name);

            var current = CleanFolder(folder);
            var query = (q ?? "").Trim();
            if (query.Length > 100) query = query[..100];
            var shown = all.AsEnumerable();
            if (current.Length > 0) shown = shown.Where(d => d.Folder == current);
            if (query.Length > 0) shown = shown.Where(d => d.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase));

            return View(new DocumentsIndexModel
            {
                Folders = all.Where(d => d.Folder.Length > 0).GroupBy(d => d.Folder)
                    .Select(g => new DocFolder { Name = g.Key, Count = g.Count(), Size = g.Sum(x => x.Size) })
                    .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                Files = shown.OrderByDescending(d => d.CreatedAt).Take(300).Select(d => new DocRow
                {
                    Id = d.Id, Folder = d.Folder, Name = d.Name, Size = d.Size, AuthorId = d.UploadedById, CreatedAt = d.CreatedAt,
                    Author = authors.TryGetValue(d.UploadedById, out var n) ? n : "Бывший участник",
                    CanDelete = ctx.IsAdmin || d.UploadedById == ctx.Me.Id,
                }).ToList(),
                Folder = current,
                Query = query,
                UsedBytes = all.Sum(d => d.Size),
                QuotaBytes = QuotaBytes,
                TotalFiles = all.Count,
                CanUpload = CanUpload(ctx),
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(MaxFilesPerUpload * (long)MaxFileBytes + 256 * 1024)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxFilesPerUpload * (long)MaxFileBytes + 256 * 1024)]
        public async Task<IActionResult> Upload(string? folder, List<IFormFile>? files)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();
            var cleanFolder = CleanFolder(folder);
            var back = "/Documents/Index" + (cleanFolder.Length > 0 ? "?folder=" + Uri.EscapeDataString(cleanFolder) : "");
            if (!CanUpload(ctx)) return Fail("Загружать файлы может роль с правом «Загружать файлы»", back);
            if (files == null || files.Count == 0) return Fail("Выберите файлы", back);
            if (files.Count > MaxFilesPerUpload) return Fail($"За раз — не больше {MaxFilesPerUpload} файлов", back);

            var used = await Db.OrgDocuments.Where(d => d.OrganizationId == ctx.Org.Id).SumAsync(d => (long?)d.Size) ?? 0;
            var added = 0;
            var skipped = new List<string>();
            foreach (var file in files)
            {
                var name = ChatService.CleanFileName(file.FileName);
                if (name == null) { skipped.Add($"{file.FileName} — программы и скрипты загружать нельзя"); continue; }
                if (file.Length == 0) { skipped.Add($"{name} — пустой файл"); continue; }
                if (file.Length > MaxFileBytes) { skipped.Add($"{name} — больше {MaxFileBytes / 1024 / 1024} МБ"); continue; }
                if (used + file.Length > QuotaBytes) { skipped.Add($"{name} — закончилось место ({SizeLabel(QuotaBytes)} на организацию)"); continue; }
                using var ms = new MemoryStream();
                await file.CopyToAsync(ms);
                Db.OrgDocuments.Add(new OrgDocument
                {
                    OrganizationId = ctx.Org.Id, Folder = cleanFolder, Name = name, Size = ms.Length, Data = ms.ToArray(),
                    UploadedById = ctx.Me.Id, CreatedAt = DateTime.Now,
                });
                used += ms.Length;
                added++;
            }
            if (added > 0)
            {
                Log(ctx, "DOC_UPLOAD", $"org={ctx.Org.Id} files={added} folder=«{cleanFolder}»");
                await Db.SaveChangesAsync();
            }
            if (skipped.Count > 0)
                TempData["DocsErr"] = "Не загружены: " + string.Join("; ", skipped.Take(5)) + (skipped.Count > 5 ? "…" : "");
            if (added == 0) return Redirect(back);
            return Done(added == 1 ? "Файл загружен" : $"Загружено файлов: {added}", back);
        }

        [HttpGet("/Documents/Download/{id:int}")]
        public async Task<IActionResult> Download(int id)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NotFound();
            var doc = await Db.OrgDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id && d.OrganizationId == ctx.Org.Id);
            if (doc == null) return NotFound();
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            // Всегда как скачивание: браузер не открывает и не исполняет загруженное.
            return File(doc.Data, "application/octet-stream", doc.Name);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id, string? back)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();
            var doc = await Db.OrgDocuments.Where(d => d.Id == id && d.OrganizationId == ctx.Org.Id)
                .Select(d => new { d.Id, d.Name, d.UploadedById }).FirstOrDefaultAsync();
            if (doc == null) return Fail("Файл уже удалён", back);
            if (!ctx.IsAdmin && doc.UploadedById != ctx.Me.Id) return Fail("Удалить файл может тот, кто его загрузил, или администратор", back);
            await Db.OrgDocuments.Where(d => d.Id == doc.Id).ExecuteDeleteAsync();
            Log(ctx, "DOC_DELETE", $"org={ctx.Org.Id} «{doc.Name}»");
            await Db.SaveChangesAsync();
            return Done($"«{doc.Name}» удалён", back);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Move(int id, string? folder, string? back)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();
            var doc = await Db.OrgDocuments.Where(d => d.Id == id && d.OrganizationId == ctx.Org.Id)
                .Select(d => new { d.Id, d.UploadedById }).FirstOrDefaultAsync();
            if (doc == null) return Fail("Файл не найден", back);
            if (!ctx.IsAdmin && doc.UploadedById != ctx.Me.Id) return Fail("Переносить файл может тот, кто его загрузил, или администратор", back);
            var target = CleanFolder(folder);
            await Db.OrgDocuments.Where(d => d.Id == doc.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.Folder, target));
            return Done(target.Length > 0 ? $"Файл перенесён в «{target}»" : "Файл перенесён в общие", back);
        }
    }
}
