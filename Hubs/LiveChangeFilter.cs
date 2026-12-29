using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.SignalR;
using CipherTrack.Services;

namespace CipherTrack.Hubs
{
    /// <summary>
    /// После успешного изменения в общем разделе организации (POST, который вернул перенаправление или JSON)
    /// всем участникам уходит "orgChanged" {area, by}. Открытая у них страница этого раздела обновится сама.
    /// </summary>
    public sealed class LiveChangeFilter : IAsyncActionFilter
    {
        /// <summary>Разделы, которые видят все участники организации. Задачи и чаты обновляются своими событиями.</summary>
        private static readonly HashSet<string> Areas = new(StringComparer.OrdinalIgnoreCase)
        {
            "Projects", "Documents", "Tables", "Calendar", "Teams", "Budget", "Departments", "Roles", "Forms"
        };

        private readonly IHubContext<ChatHub> _hub;
        private readonly ChatService _chat;
        private readonly ILogger<LiveChangeFilter> _log;

        public LiveChangeFilter(IHubContext<ChatHub> hub, ChatService chat, ILogger<LiveChangeFilter> log)
        {
            _hub = hub;
            _chat = chat;
            _log = log;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var executed = await next();

            if (!HttpMethods.IsPost(context.HttpContext.Request.Method)) return;
            if (context.ActionDescriptor is not ControllerActionDescriptor action || !Areas.Contains(action.ControllerName)) return;
            if (action is { ControllerName: "Tables", ActionName: "Save" }) return; // ячейки приходят в открытые таблицы сами, событием sheet
            if (executed.Exception != null && !executed.ExceptionHandled) return;
            if (executed.Result is not (RedirectResult or RedirectToActionResult or LocalRedirectResult or JsonResult or OkResult or OkObjectResult or NoContentResult)) return;
            if (context.HttpContext.Response.StatusCode >= 400) return;

            var userId = int.TryParse(context.HttpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
            if (userId == 0) return;
            try
            {
                var access = await _chat.GetAccessAsync(userId);
                if (access == null) return;
                await _hub.Clients.Group(ChatHub.OrgGroup(access.Org.Id))
                    .SendAsync("orgChanged", new { area = action.ControllerName, by = userId });
            }
            catch (Exception ex)
            {
                // Живое обновление — приятная мелочь: если не вышло, само изменение уже сохранено.
                _log.LogWarning(ex, "orgChanged broadcast failed");
            }
        }
    }
}
