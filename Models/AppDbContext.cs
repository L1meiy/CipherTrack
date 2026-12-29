using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Models
{
    public class User
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Login { get; set; } = "";
        public string PasswordHash { get; set; } = "";
        public string Email { get; set; } = "";
        public string? EmailKey { get; set; }
        public string? LoginKey { get; set; }
        public DateTime? EmailConfirmedAt { get; set; }
        // OrgCode, IsAdmin, Role, RolesJson, ExtraPermsJson и DepartmentId — копия членства (OrgMember) в открытой сейчас организации.
        public string Role { get; set; } = "";
        public string RolesJson { get; set; } = "[]"; // Несколько ролей
        public string ExtraPermsJson { get; set; } = "[]"; // Индивидуальные права сверх ролей
        public int? DepartmentId { get; set; } // Отдел в организации
        public string OrgCode { get; set; } = "";
        public bool IsAdmin { get; set; } = false;
        public string AvatarUrl { get; set; } = "";
        public string BannerColor { get; set; } = "linear-gradient(135deg,#0078d4,#00bcf2)";
        public string Status { get; set; } = "";
        public DateTime? StatusUntil { get; set; }
        public string CurrentStatus => StatusUntil <= DateTime.UtcNow ? "" : Status;
        /// <summary>Администратор всей платформы (не путать с IsAdmin — админом организации).</summary>
        public bool IsPlatformAdmin { get; set; } = false;
        public bool IsBanned { get; set; } = false;
        public string BanReason { get; set; } = "";
        /// <summary>Пока админ платформы «внутри» чужой организации: его собственное членство {OrgCode, IsAdmin, Role, RolesJson}. Пусто — не в режиме просмотра.</summary>
        public string PlatformHomeJson { get; set; } = "";
        /// <summary>Личная подписка CipherTrack Pro оплачена до этой даты. null или в прошлом — Pro нет.</summary>
        public DateTime? ProUntil { get; set; }
        public string ProPeriod { get; set; } = "month";
        public bool ProAutoRenew { get; set; } = true;
        /// <summary>Pro: переливающийся цвет имени в чатах (ключ из BillingService.NameStyles). Пусто — обычный.</summary>
        public string NameStyle { get; set; } = "";
        /// <summary>Pro: свой акцентный цвет интерфейса (#rrggbb). Пусто — стандартный.</summary>
        public string AccentColor { get; set; } = "";
        /// <summary>Статус присутствия: "" — в сети, "dnd" — не беспокоить, "invisible" — невидимка.</summary>
        public string PresenceMode { get; set; } = "";
        /// <summary>Настройки финансов (валюта, уведомления, бюджеты, копилки) — JSON FinanceSettings.</summary>
        public string FinanceJson { get; set; } = "";
        /// <summary>Двухфакторный вход включён.</summary>
        public bool TwoFactorEnabled { get; set; }
        /// <summary>Секрет TOTP, зашифрованный Data Protection.</summary>
        public string TotpSecret { get; set; } = "";
        /// <summary>Последний использованный шаг TOTP — один код нельзя ввести дважды.</summary>
        public long TotpLastStep { get; set; }
        /// <summary>SHA-256 хеши неиспользованных резервных кодов (JSON-массив).</summary>
        public string RecoveryCodesJson { get; set; } = "";
        /// <summary>Метка сессий: меняется вместе с паролем, старые cookie перестают действовать. Пусто — пароль ещё не меняли.</summary>
        public string SessionStamp { get; set; } = "";
        /// <summary>Часовой пояс браузера (IANA) — чтобы напоминания приходили утром по часам человека.</summary>
        public string TimeZone { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public ICollection<Transaction> Transactions { get; set; } = new List<Transaction>();
        public ICollection<Log> Logs { get; set; } = new List<Log>();
    }

    public class Transaction
    {
        public int Id { get; set; }
        public decimal Amount { get; set; }
        public string Comment { get; set; } = "";
        public string Category { get; set; } = "другое";
        public string Currency { get; set; } = "USD";
        public bool IsStriked { get; set; } = false;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public int UserId { get; set; }
        public User? User { get; set; }
    }

    public class Organization
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string InviteCode { get; set; } = "";
        public string Color { get; set; } = "#e74856";
        public int OwnerId { get; set; }
        public string Description { get; set; } = "";
        /// <summary>"open" — вступление сразу, "request" — по заявке (или по коду приглашения), "token" — только по одноразовому токену (только для официальных).</summary>
        public string JoinMode { get; set; } = "request";
        /// <summary>Официальная организация. Ставит админ платформы или включает подписка «Официальная».</summary>
        public bool IsOfficial { get; set; } = false;
        /// <summary>Тариф: free | pro | official. Меняется оплатой подписки (см. BillingService).</summary>
        public string Plan { get; set; } = "free";
        /// <summary>Администратор разрешил ИИ-функции: краткие итоги каналов, отчёты, задачи. Данные организации уходят в ИИ только при true.</summary>
        public bool AiEnabled { get; set; } = false;
        /// <summary>Роль, которую новичок получает при вступлении ("" — без роли).</summary>
        public string DefaultRole { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public ICollection<Channel> Channels { get; set; } = new List<Channel>();
        public ICollection<OrgRole> Roles { get; set; } = new List<OrgRole>();
        public ICollection<FormType> FormTypes { get; set; } = new List<FormType>();
    }

    public class OrgRole
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Color { get; set; } = "#aaaaaa";
        public string Badge { get; set; } = "USER";
        /// <summary>Кому подходит роль — видно на странице ролей.</summary>
        public string Description { get; set; } = "";
        public string PermissionsJson { get; set; } = "[]";
        public int SortOrder { get; set; } = 0;
        public int OrganizationId { get; set; }
        public Organization? Organization { get; set; }
    }

    public class Channel
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Category { get; set; } = "Общее";
        public string Type { get; set; } = "text";
        public string Description { get; set; } = ""; // Описание канала
        public bool IsPrivate { get; set; } = false;  // Приватный канал
        public string AllowedRolesJson { get; set; } = "[]"; // Роли с доступом
        /// <summary>Для личного чата (Type = "dm"): id двух участников "меньший:больший". Пусто у обычных каналов.</summary>
        public string DmKey { get; set; } = "";
        public int SortOrder { get; set; } = 0;
        public int OrganizationId { get; set; }
        public Organization? Organization { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public ICollection<ChatMessage> Messages { get; set; } = new List<ChatMessage>();
    }

    public class ChatMessage
    {
        public int Id { get; set; }
        public string Text { get; set; } = "";
        public bool IsPinned { get; set; } = false;
        /// <summary>Прикреплённое фото (StoredFile.Id) или null.</summary>
        public int? ImageId { get; set; }
        /// <summary>Прикреплённый файл или голосовое (StoredFile.Id) или null.</summary>
        public int? FileId { get; set; }
        /// <summary>"file" — документ, "voice" — голосовое сообщение. Пусто — без вложения.</summary>
        public string FileKind { get; set; } = "";
        public string FileName { get; set; } = "";
        public int FileSize { get; set; }
        /// <summary>Длительность голосового в секундах.</summary>
        public int Duration { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public int ChannelId { get; set; }
        public Channel? Channel { get; set; }
        public int UserId { get; set; }
        public User? User { get; set; }
        /// <summary>Когда автор изменил текст. null — не менял.</summary>
        public DateTime? EditedAt { get; set; }
        /// <summary>Ответ в треде: Id корневого сообщения. null — обычное сообщение канала.</summary>
        public int? ParentId { get; set; }
    }

    /// <summary>До какого сообщения человек дочитал канал (счётчики непрочитанного) и выключены ли уведомления.</summary>
    public class ChannelRead
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public int ChannelId { get; set; }
        public int LastReadId { get; set; }
        public bool Muted { get; set; }
    }

    public class FormType
    {
        public int Id { get; set; }
        public string TypeKey { get; set; } = "";
        public string Name { get; set; } = "";
        public string Icon { get; set; } = "📋";
        public string Color { get; set; } = "#1da1f2";
        public int SortOrder { get; set; } = 0;
        public int OrganizationId { get; set; }
        public Organization? Organization { get; set; }
    }

    public class Form
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string Type { get; set; } = "poll";
        public string Color { get; set; } = "#0078d4";
        public string ColorBar { get; set; } = "linear-gradient(90deg,#0078d4,#00bcf2)";
        public bool IsActive { get; set; } = true;
        public string SettingsJson { get; set; } = "{}";
        public string QuestionsJson { get; set; } = "[]";
        public int? OrganizationId { get; set; }
        public Organization? Organization { get; set; }
        public int CreatedById { get; set; }
        public User? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public ICollection<FormResponse> Responses { get; set; } = new List<FormResponse>();
    }

    public class FormResponse
    {
        public int Id { get; set; }
        public string AnswersJson { get; set; } = "{}";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public int FormId { get; set; }
        public Form? Form { get; set; }
        public int UserId { get; set; }
        public User? User { get; set; }
    }

    /// <summary>Загруженная картинка (аватар, баннер). Хранится в базе, потому что диск бесплатного хостинга очищается при перезапуске.</summary>
    public class StoredFile
    {
        public int Id { get; set; }
        public string ContentType { get; set; } = "image/jpeg";
        public byte[] Data { get; set; } = Array.Empty<byte>();
        public int UserId { get; set; }
        /// <summary>Фото из чата: открыть его может только тот, кто видит этот канал (личка остаётся личной).</summary>
        public int? ChannelId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    public class Log
    {
        public int Id { get; set; }
        public string Action { get; set; } = "";
        public string Details { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public int? UserId { get; set; }
        public User? User { get; set; }
        /// <summary>Организация, в которой это сделано: её журнал видят только её администраторы. Пусто — вне организаций.</summary>
        public int? OrganizationId { get; set; }
    }

    /// <summary>Операция в общей кассе организации. Amount со знаком: плюс — доход, минус — расход.</summary>
    public class OrgTransaction
    {
        public int Id { get; set; }
        public int OrganizationId { get; set; }
        public Organization? Organization { get; set; }
        public int UserId { get; set; }
        public User? User { get; set; }
        public decimal Amount { get; set; }
        public string Category { get; set; } = "другое";
        public string Comment { get; set; } = "";
        public string Currency { get; set; } = "USD";
        public bool IsVoided { get; set; } = false;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>Заявка на вступление в закрытую организацию.</summary>
    public class OrgJoinRequest
    {
        public int Id { get; set; }
        public int OrganizationId { get; set; }
        public Organization? Organization { get; set; }
        public int UserId { get; set; }
        public User? User { get; set; }
        public string Message { get; set; } = "";
        /// <summary>pending | approved | rejected | cancelled</summary>
        public string Status { get; set; } = "pending";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public int? ReviewedById { get; set; }
        public DateTime? ReviewedAt { get; set; }
    }

    /// <summary>Одноразовый токен доступа в официальную организацию.</summary>
    public class OrgAccessToken
    {
        public int Id { get; set; }
        public int OrganizationId { get; set; }
        public Organization? Organization { get; set; }
        public string Code { get; set; } = "";
        public string Note { get; set; } = "";
        public int CreatedById { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? ExpiresAt { get; set; }
        public int? UsedById { get; set; }
        public DateTime? UsedAt { get; set; }
    }

    /// <summary>Объявление администрации платформы, показывается баннером на страницах.</summary>
    public class PlatformNotice
    {
        public int Id { get; set; }
        /// <summary>Заголовок (необязательный) — для ленты «Обновления».</summary>
        public string Title { get; set; } = "";
        public string Text { get; set; } = "";
        /// <summary>info | warn | ok</summary>
        public string Kind { get; set; } = "info";
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>Подписка организации на платный тариф.</summary>
    public class OrgSubscription
    {
        public int Id { get; set; }
        public int OrganizationId { get; set; }
        public Organization? Organization { get; set; }
        /// <summary>pro | official</summary>
        public string Plan { get; set; } = "pro";
        /// <summary>month | year</summary>
        public string Period { get; set; } = "month";
        /// <summary>active | cancelled | expired</summary>
        public string Status { get; set; } = "active";
        public DateTime StartedAt { get; set; } = DateTime.Now;
        public DateTime CurrentPeriodEnd { get; set; } = DateTime.Now;
        /// <summary>Пользователь отменил продление: тариф действует до конца оплаченного периода.</summary>
        public bool CancelAtPeriodEnd { get; set; } = false;
        /// <summary>Официальный статус включила именно эта подписка (тогда при её окончании он снимается).</summary>
        public bool GrantedOfficial { get; set; } = false;
        public int CreatedById { get; set; }
    }

    /// <summary>Платёж за подписку. Сейчас только демо-провайдер: деньги не списываются, данные карты не сохраняются.</summary>
    public class Payment
    {
        public int Id { get; set; }
        public int OrganizationId { get; set; }
        public int UserId { get; set; }
        public string Plan { get; set; } = "";
        public string Period { get; set; } = "month";
        public decimal Amount { get; set; }
        public string Currency { get; set; } = "RUB";
        /// <summary>succeeded | declined</summary>
        public string Status { get; set; } = "succeeded";
        public string Provider { get; set; } = "demo";
        public string CardBrand { get; set; } = "";
        public string CardLast4 { get; set; } = "";
        public string ReceiptNo { get; set; } = "";
        public string Description { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>Личная заметка пользователя. Видна только владельцу.</summary>
    /// <summary>Обращение в поддержку платформы. Видят автор и администраторы платформы.</summary>
    public class SupportTicket
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public string Subject { get; set; } = "";
        /// <summary>open — ждёт ответа поддержки | answered — поддержка ответила | closed — закрыто.</summary>
        public string Status { get; set; } = "open";
        /// <summary>Есть ответ поддержки, который автор ещё не открыл.</summary>
        public bool UserUnread { get; set; }
        /// <summary>Есть сообщение автора, которое поддержка ещё не открыла.</summary>
        public bool StaffUnread { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime UpdatedAt { get; set; } = DateTime.Now;
    }

    public class SupportMessage
    {
        public int Id { get; set; }
        public int TicketId { get; set; }
        public int UserId { get; set; }
        public string Text { get; set; } = "";
        /// <summary>Ответ от имени поддержки.</summary>
        public bool IsStaff { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    public class UserNote
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        /// <summary>Ключ цвета карточки: default | blue | green | yellow | red | purple.</summary>
        public string Color { get; set; } = "default";
        public bool IsPinned { get; set; } = false;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime UpdatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>Задача организации на доске «Задачи».</summary>
    public class OrgTask
    {
        public int Id { get; set; }
        public int OrganizationId { get; set; }
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>todo | doing | review | done</summary>
        public string Status { get; set; } = "todo";
        /// <summary>low | normal | high | urgent</summary>
        public string Priority { get; set; } = "normal";
        public int? AssigneeId { get; set; }
        public int CreatedById { get; set; }
        /// <summary>Проект, к которому относится задача (OrgProject.Id) или null.</summary>
        public int? ProjectId { get; set; }
        /// <summary>Срок — дата без времени, как её выбрал человек.</summary>
        public DateTime? DueAt { get; set; }
        /// <summary>Подзадачи: JSON [{"t":"текст","d":true}].</summary>
        public string ChecklistJson { get; set; } = "[]";
        /// <summary>Порядок внутри колонки: меньше — выше.</summary>
        public double SortOrder { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime UpdatedAt { get; set; } = DateTime.Now;
        public DateTime? CompletedAt { get; set; }
    }

    /// <summary>Проект организации — группа задач со своим цветом и прогрессом.</summary>
    public class OrgProject
    {
        public int Id { get; set; }
        public int OrganizationId { get; set; }
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Color { get; set; } = "#338ced";
        public int CreatedById { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>Отдел организации. ParentId — вышестоящий отдел (иерархия), HeadId — руководитель.</summary>
    public class OrgDepartment
    {
        public int Id { get; set; }
        public int OrganizationId { get; set; }
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Color { get; set; } = "#338ced";
        public int? ParentId { get; set; }
        public int? HeadId { get; set; }
        public int SortOrder { get; set; }
        public int CreatedById { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>Встреча в календаре организации. StartsAt — время, как его выбрал человек (без перевода поясов, как и сроки задач).</summary>
    public class OrgMeeting
    {
        public int Id { get; set; }
        public int OrganizationId { get; set; }
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public DateTime StartsAt { get; set; }
        public int DurationMinutes { get; set; } = 60;
        /// <summary>Место или ссылка на звонок.</summary>
        public string Place { get; set; } = "";
        /// <summary>Отдел-участник; null — вся команда.</summary>
        public int? DepartmentId { get; set; }
        public string Color { get; set; } = "#338ced";
        public int CreatedById { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>Общий файл организации (раздел «Документы»). Содержимое — в базе: диск бесплатного хостинга не сохраняется.</summary>
    public class OrgDocument
    {
        public int Id { get; set; }
        public int OrganizationId { get; set; }
        public string Folder { get; set; } = "";
        public string Name { get; set; } = "";
        public long Size { get; set; }
        public byte[] Data { get; set; } = Array.Empty<byte>();
        public int UploadedById { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>Месячный лимит расходов организации по категории (раздел «Бюджет компании»).</summary>
    public class OrgBudget
    {
        public int Id { get; set; }
        public int OrganizationId { get; set; }
        public string Category { get; set; } = "";
        public decimal Limit { get; set; }
        public string Currency { get; set; } = "USD";
    }

    public class AppDbContext : DbContext, IDataProtectionKeyContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public DbSet<EmailChallenge> EmailChallenges { get; set; }
        public DbSet<User> Users { get; set; }
        public DbSet<Transaction> Transactions { get; set; }
        public DbSet<Organization> Organizations { get; set; }
        public DbSet<OrgMember> OrgMembers { get; set; }
        public DbSet<OrgRole> OrgRoles { get; set; }
        public DbSet<Channel> Channels { get; set; }
        public DbSet<ChatMessage> ChatMessages { get; set; }
        public DbSet<FormType> FormTypes { get; set; }
        public DbSet<Form> Forms { get; set; }
        public DbSet<FormResponse> FormResponses { get; set; }
        public DbSet<Log> Logs { get; set; }
        public DbSet<StoredFile> StoredFiles { get; set; }
        public DbSet<OrgTransaction> OrgTransactions { get; set; }
        public DbSet<OrgJoinRequest> OrgJoinRequests { get; set; }
        public DbSet<OrgAccessToken> OrgAccessTokens { get; set; }
        public DbSet<PlatformNotice> PlatformNotices { get; set; }
        public DbSet<OrgSubscription> OrgSubscriptions { get; set; }
        public DbSet<Payment> Payments { get; set; }
        public DbSet<UserNote> UserNotes { get; set; }
        public DbSet<OrgTask> OrgTasks { get; set; }
        public DbSet<OrgProject> OrgProjects { get; set; }
        public DbSet<OrgDepartment> OrgDepartments { get; set; }
        public DbSet<SupportTicket> SupportTickets { get; set; }
        public DbSet<SupportMessage> SupportMessages { get; set; }
        public DbSet<OrgMeeting> OrgMeetings { get; set; }
        public DbSet<OrgImage> OrgImages { get; set; }
        public DbSet<OrgDocument> OrgDocuments { get; set; }
        public DbSet<OrgBudget> OrgBudgets { get; set; }
        public DbSet<OrgSheet> OrgSheets { get; set; }
        public DbSet<OrgSheetCell> OrgSheetCells { get; set; }
        public DbSet<ChannelRead> ChannelReads { get; set; }
        public DbSet<MessageReaction> MessageReactions { get; set; }
        public DbSet<Notification> Notifications { get; set; }
        /// <summary>Ключи шифрования cookie входа: хранятся в базе, чтобы после перезапуска сервера не разлогинивало всех.</summary>
        public DbSet<DataProtectionKey> DataProtectionKeys { get; set; }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            StampLogsAsync(default).GetAwaiter().GetResult();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            await StampLogsAsync(cancellationToken);
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        /// <summary>Личные финансы, удаление собственной организации и действия администрации платформы в журнал организации не попадают.</summary>
        private static bool OutsideOrgs(string action) =>
            action is "ADD_TX" or "DELETE_TX" or "FIN_SETTINGS" or "ORG_DELETE_BY_OWNER" || action.StartsWith("PLATFORM_", StringComparison.Ordinal);

        /// <summary>
        /// Запись журнала относится к организации, которая открыта у автора. Человек может состоять в нескольких,
        /// и администратор одной не должен видеть, что он делал в другой. Вступление и выход ставят организацию сами.
        /// </summary>
        private async Task StampLogsAsync(CancellationToken cancellationToken)
        {
            var logs = ChangeTracker.Entries<Log>()
                .Where(e => e.State == EntityState.Added && e.Entity.OrganizationId == null && e.Entity.UserId != null && !OutsideOrgs(e.Entity.Action))
                .Select(e => e.Entity).ToList();
            if (logs.Count == 0) return;
            var authors = logs.Select(l => l.UserId!.Value).Distinct().ToList();
            var open = await Users.AsNoTracking().Where(u => authors.Contains(u.Id))
                .Join(Organizations, u => u.OrgCode, o => o.InviteCode, (u, o) => new { UserId = u.Id, OrgId = o.Id })
                .ToDictionaryAsync(x => x.UserId, x => x.OrgId, cancellationToken);
            foreach (var log in logs)
                if (open.TryGetValue(log.UserId!.Value, out var orgId)) log.OrganizationId = orgId;
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Тестовых аккаунтов и организаций больше нет: база создаётся пустой,
            // первый пользователь регистрируется сам и создаёт свою организацию.
            modelBuilder.Entity<User>().HasIndex(u => u.Login).IsUnique();
            modelBuilder.Entity<User>().HasIndex(u => u.EmailKey).IsUnique();
            modelBuilder.Entity<User>().HasIndex(u => u.LoginKey).IsUnique();
            modelBuilder.Entity<EmailChallenge>().HasIndex(c => c.Ticket).IsUnique();
            modelBuilder.Entity<User>().HasIndex(u => u.OrgCode);
            modelBuilder.Entity<Organization>().HasIndex(o => o.InviteCode).IsUnique();
            modelBuilder.Entity<ChatMessage>().HasIndex(m => new { m.ChannelId, m.CreatedAt });
            modelBuilder.Entity<Channel>().HasIndex(c => new { c.OrganizationId, c.DmKey });
            modelBuilder.Entity<Log>().HasIndex(l => l.CreatedAt);
            modelBuilder.Entity<Log>().HasIndex(l => new { l.OrganizationId, l.CreatedAt });
            modelBuilder.Entity<OrgMember>().HasIndex(m => new { m.UserId, m.OrganizationId }).IsUnique();
            modelBuilder.Entity<OrgMember>().HasIndex(m => m.OrganizationId);
            modelBuilder.Entity<OrgTransaction>().HasIndex(t => new { t.OrganizationId, t.CreatedAt });
            modelBuilder.Entity<OrgJoinRequest>().HasIndex(r => new { r.OrganizationId, r.Status });
            modelBuilder.Entity<OrgJoinRequest>().HasIndex(r => r.UserId);
            modelBuilder.Entity<OrgAccessToken>().HasIndex(t => t.Code).IsUnique();
            modelBuilder.Entity<OrgSubscription>().HasIndex(s => new { s.OrganizationId, s.Status });
            modelBuilder.Entity<Payment>().HasIndex(p => new { p.OrganizationId, p.CreatedAt });
            modelBuilder.Entity<Payment>().Property(p => p.Amount).HasPrecision(18, 2);
            modelBuilder.Entity<Payment>().HasIndex(p => p.UserId);
            modelBuilder.Entity<UserNote>().HasIndex(n => n.UserId);
            modelBuilder.Entity<OrgMeeting>().HasIndex(m => new { m.OrganizationId, m.StartsAt });
            modelBuilder.Entity<OrgDocument>().HasIndex(d => d.OrganizationId);
            modelBuilder.Entity<OrgBudget>().HasIndex(b => b.OrganizationId);
            modelBuilder.Entity<OrgSheet>().HasIndex(s => s.OrganizationId);
            modelBuilder.Entity<OrgSheetCell>().HasKey(c => new { c.SheetId, c.RowId, c.ColId });
            modelBuilder.Entity<OrgImage>().HasIndex(i => new { i.OrganizationId, i.Name }).IsUnique();
            modelBuilder.Entity<OrgImage>().HasIndex(i => new { i.OrganizationId, i.Slot }).IsUnique();
            modelBuilder.Entity<ChannelRead>().HasIndex(r => new { r.UserId, r.ChannelId }).IsUnique();
            modelBuilder.Entity<ChatMessage>().HasIndex(m => m.ParentId);
            modelBuilder.Entity<MessageReaction>().HasIndex(r => new { r.MessageId, r.UserId, r.Emoji }).IsUnique();
            modelBuilder.Entity<Notification>().HasIndex(n => new { n.UserId, n.IsRead });
            modelBuilder.Entity<Notification>().HasIndex(n => n.MessageId);
            modelBuilder.Entity<Notification>().HasIndex(n => n.OnceKey).IsUnique();
            modelBuilder.Entity<OrgBudget>().Property(b => b.Limit).HasPrecision(18, 2);
        }
    }
}
