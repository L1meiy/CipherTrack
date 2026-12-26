using CipherTrack.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace CipherTrack.Controllers;

public partial class OrgsController
{
    [HttpGet, ResponseCache(NoStore = true)]
    public async Task<IActionResult> Image(int id)
    {
        var user = await CurrentUserAsync();
        var org = user == null || user.IsBanned ? null : await MyOrgAsync(user);
        if (org == null) return NotFound();
        var image = await _db.OrgImages.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.OrganizationId == org.Id);
        if (image == null) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(image.Data, image.Mime);
    }

    [HttpPost, RequestSizeLimit(2400000)]
    public async Task<IActionResult> SaveImage(int orgId, IFormFile? file, string? name, bool banner, int remove)
    {
        var user = await CurrentUserAsync();
        var org = user == null || user.IsBanned ? null : await MyOrgAsync(user);
        if (user == null || org == null || org.Id != orgId || !IsOrgAdmin(user, org)) return Forbid();
        var images = _db.OrgImages.Where(i => i.OrganizationId == org.Id);
        if (remove > 0)
        {
            await images.Where(i => i.Id == remove).ExecuteDeleteAsync();
            return ManageDone("Изображение удалено", "art");
        }
        if (file == null || file.Length < 12 || file.Length > (banner ? 2097152 : 131072))
            return ManageFail(banner ? "Выберите обложку до 2 МБ" : "Выберите эмодзи до 128 КБ", "art");
        name = banner ? "#banner" : name?.Trim().ToLowerInvariant() ?? "";
        if (!banner && !Regex.IsMatch(name, @"\A[a-z0-9_]{2,24}\z"))
            return ManageFail("Имя эмодзи — от 2 до 24 латинских букв, цифр или подчёркиваний", "art");
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream);
        var bytes = stream.ToArray();
        var mime = bytes.AsSpan().StartsWith(new byte[] {137,80,78,71,13,10,26,10}) ? "image/png"
            : bytes.AsSpan().StartsWith(new byte[] {255,216,255}) ? "image/jpeg"
            : bytes.AsSpan(0,4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8,4).SequenceEqual("WEBP"u8) ? "image/webp" : null;
        if (mime == null) return ManageFail("Поддерживаются PNG, JPEG и WebP", "art");
        var slots = await images.Select(i => new { i.Name, i.Slot }).ToListAsync();
        if (!banner && slots.Any(i => i.Name == name)) return ManageFail("Эмодзи с таким именем уже есть", "art");
        int slot = banner ? 0 : Enumerable.Range(1,32).FirstOrDefault(n => slots.All(i => i.Slot != n));
        if (!banner && slot == 0) return ManageFail("В наборе уже 32 эмодзи", "art");
        var image = banner ? await images.FirstOrDefaultAsync(i => i.Slot == 0) : null;
        if (image == null)
        {
            image = new OrgImage { OrganizationId = org.Id, Slot = slot, Name = name };
            _db.OrgImages.Add(image);
        }
        image.Data = bytes;
        image.Mime = mime;
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateException) { return ManageFail("Не удалось сохранить. Обновите страницу и повторите попытку", "art"); }
        return ManageDone(banner ? "Обложка сохранена" : "Эмодзи добавлен", "art");
    }
}
