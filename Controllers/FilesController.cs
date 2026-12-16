using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using CipherTrack.Models;

namespace CipherTrack.Controllers
{
    /// <summary>Отдаёт загруженные картинки (аватары, баннеры) из базы.</summary>
    [Authorize]
    public class FilesController : Controller
    {
        private readonly AppDbContext _db;

        public FilesController(AppDbContext db)
        {
            _db = db;
        }

        [HttpGet("/Files/{id:int}")]
        [ResponseCache(Duration = 2592000, Location = ResponseCacheLocation.Client)]
        public async Task<IActionResult> Get(int id)
        {
            var file = await _db.StoredFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id);
            if (file == null)
                return NotFound();

            // Файл не меняется: при новой загрузке создаётся новая запись с новым id.
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            return File(file.Data, file.ContentType);
        }
    }
}
