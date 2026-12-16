using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using CipherTrack.Models;
using CipherTrack.Services;

namespace CipherTrack.Controllers
{
    /// <summary>Отдаёт загруженные картинки (аватары, баннеры) из базы.</summary>
    [Authorize]
    public class FilesController : Controller
    {
        private readonly AppDbContext _db;
        private readonly ChatService _chat;

        public FilesController(AppDbContext db, ChatService chat)
        {
            _db = db;
            _chat = chat;
        }

        [HttpGet("/Files/{id:int}")]
        [ResponseCache(Duration = 2592000, Location = ResponseCacheLocation.Client)]
        public async Task<IActionResult> Get(int id)
        {
            var file = await _db.StoredFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id);
            if (file != null && file.ChannelId is int channelId && !await CanSeeChannelAsync(channelId))
                return NotFound(); // фото из чужого канала или чужой лички
            if (file == null)
                return NotFound();

            // Файл не меняется: при новой загрузке создаётся новая запись с новым id.
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            return File(file.Data, file.ContentType);
        }

        private async Task<bool> CanSeeChannelAsync(int channelId)
        {
            var userId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
            var access = await _chat.GetAccessAsync(userId);
            var channel = await _chat.FindChannelAsync(channelId);
            return access != null && channel != null && _chat.CanView(access, channel);
        }
    }
}
