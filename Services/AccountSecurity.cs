using System.Collections.Concurrent;
using System.Security.Claims;
using CipherTrack.Hubs;
using CipherTrack.Models;
using Microsoft.AspNetCore.SignalR;

namespace CipherTrack.Services;

/// <summary>
/// Смена пароля и выход на других устройствах. В cookie входа лежит метка User.SessionStamp:
/// новый пароль меняет метку, и все старые cookie перестают действовать.
/// </summary>
public static class AccountSecurity
{
    public const string StampClaim = "Stamp";
    private static readonly ConcurrentDictionary<string, (int UserId, HubCallerContext Context)> Connections = new();

    public static void SetPassword(User user, string password)
    {
        user.PasswordHash = Passwords.Hash(password);
        user.SessionStamp = Guid.NewGuid().ToString("N");
    }

    public static bool IsCurrent(ClaimsPrincipal principal, string stamp) =>
        (principal.FindFirst(StampClaim)?.Value ?? "") == stamp;

    public static void Connected(int userId, HubCallerContext context) => Connections[context.ConnectionId] = (userId, context);
    public static void Disconnected(string connectionId) => Connections.TryRemove(connectionId, out _);

    /// <summary>
    /// Закрывает живые подключения пользователя. Ждём, пока браузер, где меняли пароль, получит новую cookie:
    /// его вкладки переподключатся сами, остальные устройства попадут на страницу входа.
    /// </summary>
    public static void DropConnectionsAfterResponse(HttpContext http, int userId) => CloseAfterResponse(http, userId, "signedOut", 1500);

    /// <summary>
    /// Человека исключили из организации или она удалена: его вкладки обновятся, а живые подключения
    /// откроются заново — без каналов, к которым больше нет доступа.
    /// </summary>
    public static void ReconnectAfterResponse(HttpContext http, int userId) => CloseAfterResponse(http, userId, "orgSwitched", 100);

    private static void CloseAfterResponse(HttpContext http, int userId, string message, int delay)
    {
        var hub = http.RequestServices.GetRequiredService<IHubContext<ChatHub>>();
        var log = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AccountSecurity");
        http.Response.OnCompleted(() =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var old = Connections.Where(c => c.Value.UserId == userId).ToList();
                    if (old.Count == 0) return;
                    await Task.Delay(delay);
                    await hub.Clients.Clients(old.Select(c => c.Key).ToList()).SendAsync(message);
                    await Task.Delay(500);
                    foreach (var (_, connection) in old) connection.Context.Abort();
                }
                catch (Exception ex) { log.LogWarning(ex, "Could not close old connections"); }
            });
            return Task.CompletedTask;
        });
    }
}
