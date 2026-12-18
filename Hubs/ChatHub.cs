using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using CipherTrack.Services;

namespace CipherTrack.Hubs
{
    /// <summary>
    /// Чат в реальном времени. Группы: "ch-{id}" — открытый канал, "user-{id}" — все окна пользователя,
    /// "org-{id}" — вся организация (онлайн-статусы).
    /// </summary>
    [Authorize]
    public class ChatHub : Hub
    {
        private const string CurrentChannelKey = "channel";
        private readonly ChatService _chat;

        public ChatHub(ChatService chat)
        {
            _chat = chat;
        }

        public static string ChannelGroup(int channelId) => $"ch-{channelId}";
        public static string UserGroup(int userId) => $"user-{userId}";
        public static string OrgGroup(int orgId) => $"org-{orgId}";

        private int UserId => int.TryParse(Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;

        public override async Task OnConnectedAsync()
        {
            var access = await _chat.GetAccessAsync(UserId);
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(UserId));

            if (access != null)
            {
                Context.Items["org"] = access.Org.Id;
                await Groups.AddToGroupAsync(Context.ConnectionId, OrgGroup(access.Org.Id));
                PresenceTracker.Connected(UserId, access.User.OrgCode);
                var status = PresenceTracker.StatusFor(UserId);
                if (PresenceTracker.MarkAnnounced(UserId, status))
                    await Clients.Group(OrgGroup(access.Org.Id)).SendAsync("presence", UserId, status);
            }

            await base.OnConnectedAsync();
        }

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            if (Context.Items.TryGetValue("org", out var org) && org is int orgId)
            {
                PresenceTracker.Disconnected(UserId);
                var status = PresenceTracker.StatusFor(UserId);
                if (PresenceTracker.MarkAnnounced(UserId, status))
                    await Clients.Group(OrgGroup(orgId)).SendAsync("presence", UserId, status);
            }

            await base.OnDisconnectedAsync(exception);
        }

        /// <summary>Подписаться на сообщения канала (и отписаться от предыдущего).</summary>
        public async Task<bool> JoinChannel(int channelId)
        {
            var access = await _chat.GetAccessAsync(UserId);
            var channel = await _chat.FindChannelAsync(channelId);
            if (access == null || channel == null || !_chat.CanView(access, channel))
                return false;

            if (Context.Items.TryGetValue(CurrentChannelKey, out var previous) && previous is int prevId && prevId != channelId)
                await Groups.RemoveFromGroupAsync(Context.ConnectionId, ChannelGroup(prevId));

            Context.Items[CurrentChannelKey] = channelId;
            await Groups.AddToGroupAsync(Context.ConnectionId, ChannelGroup(channelId));
            return true;
        }

        /// <summary>
        /// Новое сообщение: в открытый канал — само сообщение, а всем, кто видит канал, — уведомление
        /// (оно приходит на любой странице приложения). В личке второй участник получает ещё и dmNotify для списка диалогов.
        /// </summary>
        public static async Task BroadcastNewAsync(IHubClients<IClientProxy> clients, ChatService chat, ChatAccess access, int channelId, MessageDto message)
        {
            await clients.Group(ChannelGroup(channelId)).SendAsync("message", message);

            var channel = await chat.FindChannelAsync(channelId);
            if (channel == null) return;
            var isDm = channel.Type == ChatService.DmType;
            if (isDm)
                await clients.Group(UserGroup(ChatService.OtherDmUserId(channel, access.User.Id))).SendAsync("dmNotify", channelId, message);

            var recipients = await chat.RecipientsAsync(access, channel);
            if (recipients.Count == 0) return;
            var title = isDm ? message.Name : $"{message.Name} · #{channel.Name}";
            await clients.Groups(recipients.Select(UserGroup).ToList()).SendAsync("notify", new
            {
                channelId,
                isDm,
                title,
                text = ChatService.Preview(message.Text, message.Image.Length > 0, message.FileKind, message.FileName),
                avatar = message.Avatar,
                userId = message.UserId,
                url = $"/Chats/Index?channelId={channelId}"
            });
        }

        public async Task<string?> SendMessage(int channelId, string text)
        {
            var access = await _chat.GetAccessAsync(UserId);
            if (access == null)
                return "Нет доступа";

            var message = await _chat.SendAsync(access, channelId, text);
            if (message == null)
                return "Не удалось отправить: нет права писать в этот канал";

            await BroadcastNewAsync(Clients, _chat, access, channelId, message);

            return null;
        }

        public async Task<bool> DeleteMessage(int messageId)
        {
            var access = await _chat.GetAccessAsync(UserId);
            var channelId = access == null ? null : await _chat.DeleteMessageAsync(access, messageId);
            if (channelId == null)
                return false;

            await Clients.Group(ChannelGroup(channelId.Value)).SendAsync("deleted", messageId);
            return true;
        }

        public async Task<bool> TogglePin(int messageId)
        {
            var access = await _chat.GetAccessAsync(UserId);
            var result = access == null ? null : await _chat.TogglePinAsync(access, messageId);
            if (result == null)
                return false;

            await Clients.Group(ChannelGroup(result.Value.ChannelId)).SendAsync("pinned", messageId, result.Value.Pinned);
            return true;
        }

        public async Task Typing(int channelId)
        {
            if (!Context.Items.TryGetValue(CurrentChannelKey, out var current) || current is not int joined || joined != channelId)
                return;

            var name = Context.User?.FindFirst("FullName")?.Value ?? "";
            await Clients.OthersInGroup(ChannelGroup(channelId)).SendAsync("typing", UserId, name);
        }
    }
}
