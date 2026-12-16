using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using CipherTrack.Models;

namespace CipherTrack.ViewComponents
{
    /// <summary>Баннеры с активными объявлениями администрации платформы.</summary>
    public class PlatformNoticeViewComponent : ViewComponent
    {
        private readonly AppDbContext _db;

        public PlatformNoticeViewComponent(AppDbContext db)
        {
            _db = db;
        }

        public async Task<IViewComponentResult> InvokeAsync()
        {
            var notices = await _db.PlatformNotices.AsNoTracking()
                .Where(n => n.IsActive)
                .OrderByDescending(n => n.Id)
                .Take(5)
                .ToListAsync();
            return View(notices);
        }
    }
}
