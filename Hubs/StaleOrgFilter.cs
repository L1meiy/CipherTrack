using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.SignalR;

namespace CipherTrack.Hubs;

/// <summary>Переключение между организациями: ссылка «открыть в другой» и сообщение остальным вкладкам.</summary>
public static class OrgSwitch
{
    /// <summary>Id открытой организации (кладёт проверка сессии), 0 — её нет.</summary>
    public const string ItemKey = "OrgId";

    public static string Link(int orgId, string to) => $"/Orgs/Open?id={orgId}&to={Uri.EscapeDataString(to)}";

    /// <summary>Остальные вкладки человека перейдут в ту же организацию. Вкладка, где её выбрали, уже уходит на новую страницу и сигнал пропускает.</summary>
    public static void AnnounceAfterResponse(HttpContext http, int userId, int orgId)
    {
        var hub = http.RequestServices.GetRequiredService<IHubContext<ChatHub>>();
        var log = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("OrgSwitch");
        http.Response.OnCompleted(() =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(400);
                    await hub.Clients.Group(ChatHub.UserGroup(userId)).SendAsync("orgSwitched", new { orgId });
                }
                catch (Exception ex) { log.LogWarning(ex, "orgSwitched was not delivered"); }
            });
            return Task.CompletedTask;
        });
    }
}

/// <summary>
/// Страница помнит, из какой она организации (ui.js добавляет её id к каждому POST). Если человек тем временем
/// открыл другую в соседней вкладке, действие не выполняется — иначе задача или документ ушли бы не в ту команду.
/// </summary>
public sealed class StaleOrgFilter : IAsyncActionFilter
{
    /// <summary>Личные разделы и звонки: им всё равно, какая организация открыта.</summary>
    private static readonly HashSet<string> Personal = new(StringComparer.OrdinalIgnoreCase)
    {
        "Auth", "Calls", "Files", "Help", "Home", "Notes", "Notifications", "Platform", "Presence", "Pro", "Profile"
    };

    /// <summary>Действия, которые сами называют организацию, канал, сообщение или таблицу, и настройки аккаунта.</summary>
    private static readonly HashSet<string> Explicit = new(StringComparer.OrdinalIgnoreCase)
    {
        "Orgs.Switch", "Orgs.Join", "Orgs.Apply", "Orgs.CancelRequest", "Orgs.JoinByCode", "Orgs.RedeemToken",
        "Chats.Send", "Chats.SendImage", "Chats.SendFile", "Chats.DeleteMessage", "Chats.TogglePinMessage", "Chats.Mute",
        "Tables.Save", "Tables.Update", "Tables.Copy", "Tables.Delete",
        "Settings.UpdateAccount", "Settings.ChangePassword", "Settings.JoinOrg", "Settings.LeaveOrg",
        "Settings.TwoFactorEnable", "Settings.TwoFactorDisable", "Settings.TwoFactorCodes"
    };

    private const string FetchMessage = "В соседней вкладке открыта другая организация, поэтому ничего не изменилось. Обновите страницу или вернитесь в прежнюю через меню слева";
    private const string FormMessage = "Та страница была из другой организации, поэтому ничего не изменилось. Повторите здесь или вернитесь в прежнюю через меню слева";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        if (HttpMethods.IsPost(request.Method)
            && context.ActionDescriptor is ControllerActionDescriptor action
            && !Personal.Contains(action.ControllerName) && !Explicit.Contains($"{action.ControllerName}.{action.ActionName}")
            && context.HttpContext.Items[OrgSwitch.ItemKey] is int open)
        {
            var header = request.Headers["X-Org"].ToString();
            var sent = header.Length > 0 ? header : request.HasFormContentType ? request.Form["__org"].ToString() : "";
            if (int.TryParse(sent, out var page) && page != open)
            {
                if (header.Length > 0)
                {
                    context.Result = new JsonResult(new { ok = false, error = FetchMessage }) { StatusCode = StatusCodes.Status409Conflict };
                    return;
                }
                var factory = context.HttpContext.RequestServices.GetRequiredService<ITempDataDictionaryFactory>();
                factory.GetTempData(context.HttpContext)["OrgNotice"] = FormMessage;
                context.Result = new RedirectResult($"/{action.ControllerName}/Index");
                return;
            }
        }
        await next();
    }
}
