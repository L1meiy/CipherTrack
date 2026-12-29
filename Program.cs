using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using CipherTrack.Hubs;
using CipherTrack.Models;
using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;

// Postgres: даты хранятся как "timestamp without time zone", как и в SQLite (в коде везде DateTime.Now).
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var builder = WebApplication.CreateBuilder(args);

// Хостинг (Render и т. п.) передаёт порт через переменную PORT.
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(port))
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.Logging.ClearProviders();
builder.Logging.AddConsole();

// Every unsafe request (POST and so on) must carry an antiforgery token: forms render it,
// fetch() calls get it as the RequestVerificationToken header from /js/ui.js.
builder.Services.AddControllersWithViews(o =>
{
    o.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute());
    o.Filters.Add<CipherTrack.Hubs.StaleOrgFilter>(); // действие со страницы другой организации не выполняется
    o.Filters.Add<CipherTrack.Hubs.LiveChangeFilter>(); // живое обновление общих разделов у коллег
});
// Служебные сообщения звонков (описание соединения WebRTC) бывают больше стандартных 32 КБ.
builder.Services.AddSignalR(o => o.MaximumReceiveMessageSize = 128 * 1024);
builder.Services.AddHostedService<CipherTrack.Services.PresenceSweeper>();
builder.Services.AddHostedService<CipherTrack.Services.TaskReminders>();
builder.Services.AddScoped<CipherTrack.Services.ChatService>();
builder.Services.AddSingleton<CipherTrack.Services.TwoFactor>();
builder.Services.AddHttpClient("ollama");
builder.Services.AddHttpClient("turn");
builder.Services.AddHttpClient("registration", client =>
{
    client.BaseAddress = new Uri("https://api.resend.com/");
    // Только локальный имитатор в режиме разработки может заменить Resend.
    if (builder.Environment.IsDevelopment() &&
        Uri.TryCreate(builder.Configuration["RESEND_API_URL"], UriKind.Absolute, out var mock) &&
        mock.IsLoopback && mock.Scheme is "http" or "https")
        client.BaseAddress = mock;
    client.Timeout = TimeSpan.FromSeconds(12);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<CipherTrack.Services.EmailVerification>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    // Вошедшим — личный лимит (иначе коллеги из одного офиса делили бы его), остальным — по IP.
    options.AddPolicy("registration", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value is string uid
            ? "user:" + uid
            : "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "local"),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 15, Window = TimeSpan.FromMinutes(10) }));
});
builder.Services.AddSingleton<CipherTrack.Services.CallService>();
builder.Services.AddSingleton<CipherTrack.Services.SheetRooms>();
builder.Services.AddSingleton<CipherTrack.Services.IceService>();
builder.Services.AddSingleton<CipherTrack.Services.AiService>();

// На сервере задаётся DATABASE_URL (Postgres), локально используется файл ciphertrack.db (SQLite).
var postgresConnection = StartupDbTools.ResolvePostgresConnectionString(builder.Configuration);
builder.Services.AddDbContext<AppDbContext>(options =>
{
    if (postgresConnection != null)
        options.UseNpgsql(postgresConnection);
    else
        options.UseSqlite($"Data Source={StartupDbTools.ResolveDatabasePath(builder.Environment.ContentRootPath)}");
});

builder.Services.AddDataProtection()
    .SetApplicationName("CipherTrack")
    .PersistKeysToDbContext<AppDbContext>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Auth/Login";
        options.LogoutPath = "/Auth/Logout";
        options.AccessDeniedPath = "/Dashboard/Index";
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.Cookie.Name = "CipherTrack.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Events = new CookieAuthenticationEvents
        {
            // Права и блокировку берём из базы: удалённый или заблокированный пользователь
            // теряет доступ сразу, даже если у него осталась действующая cookie.
            OnValidatePrincipal = StartupDbTools.ValidateSessionAsync
        };
    });

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // За прокси хостинга запрос приходит по http, а пользователь открыл https.
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddHttpContextAccessor();

var app = builder.Build();
CipherTrack.Services.UserTime.Configure(app.Services.GetRequiredService<IHttpContextAccessor>());

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Home/Error");

app.UseResponseCompression();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        // asp-append-version создаёт SHA-256 в формате Base64Url.
        var version = ctx.Context.Request.Query["v"].ToString();
        var request = ctx.Context.Request;
        var hashed = version.Length == 43 && request.HttpContext.RequestServices
            .GetRequiredService<Microsoft.AspNetCore.Mvc.ViewFeatures.IFileVersionProvider>()
            .AddFileVersionToPath(request.PathBase, request.Path.Value!) == request.Path.Value + "?v=" + version;
        ctx.Context.Response.Headers.CacheControl = hashed
            ? "public,max-age=31536000,immutable"
            : "public,no-cache,must-revalidate";
    }
});
// HTML, API, пользовательские файлы и ответы авторизации не должны оставаться в HTTP-кэше.
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        // Явное правило действия сохраняем: фото и файлы чатов (/Files/{id}) неизменны и проверяют доступ,
        // их можно держать в личном кэше браузера.
        if (context.Request.Path.StartsWithSegments("/Files") && !string.IsNullOrEmpty(context.Response.Headers.CacheControl))
            return Task.CompletedTask;
        context.Response.Headers.CacheControl = "private,no-store,max-age=0";
        context.Response.Headers.Pragma = "no-cache";
        return Task.CompletedTask;
    });
    await next();
});
app.UseRouting();
app.UseAuthentication();
// После входа: лимит для вошедших считается по пользователю, а не по общему IP офиса.
app.UseRateLimiter();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok("ok"));
app.MapHub<ChatHub>("/hubs/chat");

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Auth}/{action=Login}/{id?}");

// Старые ссылки /Weazel/... ведут в раздел «Чаты». Маршрут стоит после основного,
// чтобы новые ссылки генерировались как /Chats/...
app.MapControllerRoute(
    name: "legacy-weazel",
    pattern: "Weazel/{action=Index}/{id?}",
    defaults: new { controller = "Chats" });

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    StartupDbTools.PrepareDatabase(db, app.Logger);
    StartupDbTools.EnsurePlatformAdmin(db, app.Configuration, app.Environment, app.Logger);
    CipherTrack.Services.BillingService.ExpireDueAsync(db).GetAwaiter().GetResult();
    CipherTrack.Services.BillingService.ExpirePersonalAsync(db).GetAwaiter().GetResult();
    CipherTrack.Services.BillingService.SyncAiFlagsAsync(db).GetAwaiter().GetResult();
}

app.Run();

internal static class StartupDbTools
{
    /// <summary>
    /// Строка подключения к Postgres из DATABASE_URL (формат postgres://user:pass@host:port/db)
    /// или ConnectionStrings:Postgres. null — значит работаем на локальном SQLite.
    /// </summary>
    public static string? ResolvePostgresConnectionString(IConfiguration configuration)
    {
        var configured = configuration.GetConnectionString("Postgres");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        var url = Environment.GetEnvironmentVariable("DATABASE_URL");
        if (string.IsNullOrWhiteSpace(url))
            return null;

        // Из консоли Neon часто копируют команду целиком: psql 'postgresql://...' — убираем лишнее.
        url = url.Trim();
        if (url.StartsWith("DATABASE_URL=", StringComparison.OrdinalIgnoreCase)) url = url["DATABASE_URL=".Length..].Trim();
        if (url.StartsWith("psql ", StringComparison.OrdinalIgnoreCase)) url = url[5..].Trim();
        url = url.Trim('\'', '"', '`', ' ');

        if (!url.StartsWith("postgres", StringComparison.OrdinalIgnoreCase))
        {
            try { _ = new NpgsqlConnectionStringBuilder(url); }
            catch (ArgumentException)
            {
                throw new InvalidOperationException(
                    "DATABASE_URL задан неверно: ожидается строка вида postgresql://user:password@host/db?sslmode=require " +
                    "(в консоли Neon: Connect → вкладка Connection string, без 'psql' и кавычек).");
            }
            return url;
        }

        var uri = new Uri(url);
        var userInfo = uri.UserInfo.Split(':', 2);
        var csb = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = uri.AbsolutePath.TrimStart('/'),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "",
            SslMode = SslMode.Require,
            MaxPoolSize = 20
        };
        return csb.ConnectionString;
    }

    public static string ResolveDatabasePath(string contentRootPath)
    {
        var configured = Environment.GetEnvironmentVariable("CIPHERTRACK_DB_PATH");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        foreach (var startPath in new[] { contentRootPath, AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var projectDirectory = FindProjectDirectory(startPath);
            if (!string.IsNullOrWhiteSpace(projectDirectory))
                return Path.Combine(projectDirectory, "ciphertrack.db");
        }

        return Path.Combine(contentRootPath, "ciphertrack.db");
    }

    public static void PrepareDatabase(AppDbContext db, ILogger logger)
    {
        PrepareSchema(db, logger);
        CipherTrack.Services.Memberships.Backfill(db);
    }

    private static void PrepareSchema(AppDbContext db, ILogger logger)
    {
        // Новая база (в том числе Postgres на сервере) создаётся целиком по модели.
        db.Database.EnsureCreated();

        if (!db.Database.IsSqlite())
        {
            // Уже существующая база Postgres (на сервере) не пересоздаётся: досоздаём новые колонки и таблицы.
            // Все команды идемпотентны (IF NOT EXISTS), на свежей базе ничего не меняют.
            PreparePostgres(db);
            return;
        }

        EnsureColumn(db, logger, "Users", "EmailKey", "ALTER TABLE Users ADD COLUMN EmailKey TEXT NULL");
        EnsureColumn(db, logger, "Users", "LoginKey", "ALTER TABLE Users ADD COLUMN LoginKey TEXT NULL");
        EnsureColumn(db, logger, "Users", "EmailConfirmedAt", "ALTER TABLE Users ADD COLUMN EmailConfirmedAt TEXT NULL");
        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Users_EmailKey ON Users (EmailKey);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Users_LoginKey ON Users (LoginKey);
            CREATE TABLE IF NOT EXISTS EmailChallenges (
                Email TEXT PRIMARY KEY NOT NULL, Ticket TEXT NOT NULL, Payload TEXT NOT NULL,
                Attempts INTEGER NOT NULL, SentAt TEXT NOT NULL, ExpiresAt TEXT NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_EmailChallenges_Ticket ON EmailChallenges (Ticket);
            """);
        // Старые локальные базы SQLite: досоздаём то, что появилось в новых версиях.
        EnsureColumn(db, logger, "OrgRoles", "SortOrder", "ALTER TABLE OrgRoles ADD COLUMN SortOrder INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, logger, "Channels", "SortOrder", "ALTER TABLE Channels ADD COLUMN SortOrder INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, logger, "Channels", "DmKey", "ALTER TABLE Channels ADD COLUMN DmKey TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "ChatMessages", "IsPinned", "ALTER TABLE ChatMessages ADD COLUMN IsPinned INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, logger, "Users", "AvatarUrl", "ALTER TABLE Users ADD COLUMN AvatarUrl TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "Users", "StatusUntil", "ALTER TABLE Users ADD COLUMN StatusUntil TEXT NULL");
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS OrgImages (
                Id INTEGER PRIMARY KEY AUTOINCREMENT, OrganizationId INTEGER NOT NULL, Slot INTEGER NOT NULL,
                Name TEXT NOT NULL, Mime TEXT NOT NULL, Data BLOB NOT NULL,
                UNIQUE(OrganizationId, Name), UNIQUE(OrganizationId, Slot))
            """);
        EnsureColumn(db, logger, "Users", "BannerColor", "ALTER TABLE Users ADD COLUMN BannerColor TEXT NOT NULL DEFAULT 'linear-gradient(135deg,#0078d4,#00bcf2)'");
        EnsureColumn(db, logger, "Users", "Status", "ALTER TABLE Users ADD COLUMN Status TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "Users", "IsPlatformAdmin", "ALTER TABLE Users ADD COLUMN IsPlatformAdmin INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, logger, "Users", "IsBanned", "ALTER TABLE Users ADD COLUMN IsBanned INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, logger, "Users", "BanReason", "ALTER TABLE Users ADD COLUMN BanReason TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "Users", "PlatformHomeJson", "ALTER TABLE Users ADD COLUMN PlatformHomeJson TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "Users", "ProUntil", "ALTER TABLE Users ADD COLUMN ProUntil TEXT NULL");
        EnsureColumn(db, logger, "Users", "ProPeriod", "ALTER TABLE Users ADD COLUMN ProPeriod TEXT NOT NULL DEFAULT 'month'");
        EnsureColumn(db, logger, "Users", "ProAutoRenew", "ALTER TABLE Users ADD COLUMN ProAutoRenew INTEGER NOT NULL DEFAULT 1");
        EnsureColumn(db, logger, "Users", "NameStyle", "ALTER TABLE Users ADD COLUMN NameStyle TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "Users", "AccentColor", "ALTER TABLE Users ADD COLUMN AccentColor TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "Users", "PresenceMode", "ALTER TABLE Users ADD COLUMN PresenceMode TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "Users", "FinanceJson", "ALTER TABLE Users ADD COLUMN FinanceJson TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "Users", "TwoFactorEnabled", "ALTER TABLE Users ADD COLUMN TwoFactorEnabled INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, logger, "Users", "TotpSecret", "ALTER TABLE Users ADD COLUMN TotpSecret TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "Users", "TotpLastStep", "ALTER TABLE Users ADD COLUMN TotpLastStep INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, logger, "Users", "RecoveryCodesJson", "ALTER TABLE Users ADD COLUMN RecoveryCodesJson TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "ChatMessages", "ImageId", "ALTER TABLE ChatMessages ADD COLUMN ImageId INTEGER NULL");
        EnsureColumn(db, logger, "ChatMessages", "FileId", "ALTER TABLE ChatMessages ADD COLUMN FileId INTEGER NULL");
        EnsureColumn(db, logger, "ChatMessages", "FileKind", "ALTER TABLE ChatMessages ADD COLUMN FileKind TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "ChatMessages", "FileName", "ALTER TABLE ChatMessages ADD COLUMN FileName TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "ChatMessages", "FileSize", "ALTER TABLE ChatMessages ADD COLUMN FileSize INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, logger, "ChatMessages", "Duration", "ALTER TABLE ChatMessages ADD COLUMN Duration INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, logger, "Organizations", "Description", "ALTER TABLE Organizations ADD COLUMN Description TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "Organizations", "JoinMode", "ALTER TABLE Organizations ADD COLUMN JoinMode TEXT NOT NULL DEFAULT 'request'");
        EnsureColumn(db, logger, "Organizations", "IsOfficial", "ALTER TABLE Organizations ADD COLUMN IsOfficial INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, logger, "Organizations", "Plan", "ALTER TABLE Organizations ADD COLUMN Plan TEXT NOT NULL DEFAULT 'free'");
        EnsureColumn(db, logger, "Forms", "SettingsJson", "ALTER TABLE Forms ADD COLUMN SettingsJson TEXT NOT NULL DEFAULT '{{}}'");

        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS FormTypes (
                Id INTEGER NOT NULL CONSTRAINT PK_FormTypes PRIMARY KEY AUTOINCREMENT,
                TypeKey TEXT NOT NULL,
                Name TEXT NOT NULL,
                Icon TEXT NOT NULL,
                Color TEXT NOT NULL,
                SortOrder INTEGER NOT NULL DEFAULT 0,
                OrganizationId INTEGER NOT NULL,
                CONSTRAINT FK_FormTypes_Organizations_OrganizationId FOREIGN KEY (OrganizationId) REFERENCES Organizations (Id) ON DELETE CASCADE
            )");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS StoredFiles (
                Id INTEGER NOT NULL CONSTRAINT PK_StoredFiles PRIMARY KEY AUTOINCREMENT,
                ContentType TEXT NOT NULL,
                Data BLOB NOT NULL,
                UserId INTEGER NOT NULL,
                CreatedAt TEXT NOT NULL
            )");
        EnsureColumn(db, logger, "StoredFiles", "ChannelId", "ALTER TABLE StoredFiles ADD COLUMN ChannelId INTEGER NULL");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS DataProtectionKeys (
                Id INTEGER NOT NULL CONSTRAINT PK_DataProtectionKeys PRIMARY KEY AUTOINCREMENT,
                FriendlyName TEXT NULL,
                Xml TEXT NULL
            )");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS OrgTransactions (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgTransactions PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL,
                UserId INTEGER NOT NULL,
                Amount TEXT NOT NULL,
                Category TEXT NOT NULL DEFAULT 'другое',
                Comment TEXT NOT NULL DEFAULT '',
                Currency TEXT NOT NULL DEFAULT 'USD',
                IsVoided INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL,
                CONSTRAINT FK_OrgTransactions_Organizations_OrganizationId FOREIGN KEY (OrganizationId) REFERENCES Organizations (Id) ON DELETE CASCADE,
                CONSTRAINT FK_OrgTransactions_Users_UserId FOREIGN KEY (UserId) REFERENCES Users (Id) ON DELETE CASCADE
            )");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS OrgJoinRequests (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgJoinRequests PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL,
                UserId INTEGER NOT NULL,
                Message TEXT NOT NULL DEFAULT '',
                Status TEXT NOT NULL DEFAULT 'pending',
                CreatedAt TEXT NOT NULL,
                ReviewedById INTEGER NULL,
                ReviewedAt TEXT NULL,
                CONSTRAINT FK_OrgJoinRequests_Organizations_OrganizationId FOREIGN KEY (OrganizationId) REFERENCES Organizations (Id) ON DELETE CASCADE,
                CONSTRAINT FK_OrgJoinRequests_Users_UserId FOREIGN KEY (UserId) REFERENCES Users (Id) ON DELETE CASCADE
            )");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS OrgAccessTokens (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgAccessTokens PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL,
                Code TEXT NOT NULL,
                Note TEXT NOT NULL DEFAULT '',
                CreatedById INTEGER NOT NULL,
                CreatedAt TEXT NOT NULL,
                ExpiresAt TEXT NULL,
                UsedById INTEGER NULL,
                UsedAt TEXT NULL,
                CONSTRAINT FK_OrgAccessTokens_Organizations_OrganizationId FOREIGN KEY (OrganizationId) REFERENCES Organizations (Id) ON DELETE CASCADE
            )");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS PlatformNotices (
                Id INTEGER NOT NULL CONSTRAINT PK_PlatformNotices PRIMARY KEY AUTOINCREMENT,
                Text TEXT NOT NULL DEFAULT '',
                Kind TEXT NOT NULL DEFAULT 'info',
                IsActive INTEGER NOT NULL DEFAULT 1,
                CreatedAt TEXT NOT NULL
            )");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS OrgSubscriptions (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgSubscriptions PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL,
                Plan TEXT NOT NULL DEFAULT 'pro',
                Period TEXT NOT NULL DEFAULT 'month',
                Status TEXT NOT NULL DEFAULT 'active',
                StartedAt TEXT NOT NULL,
                CurrentPeriodEnd TEXT NOT NULL,
                CancelAtPeriodEnd INTEGER NOT NULL DEFAULT 0,
                GrantedOfficial INTEGER NOT NULL DEFAULT 0,
                CreatedById INTEGER NOT NULL DEFAULT 0,
                CONSTRAINT FK_OrgSubscriptions_Organizations_OrganizationId FOREIGN KEY (OrganizationId) REFERENCES Organizations (Id) ON DELETE CASCADE
            )");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS Payments (
                Id INTEGER NOT NULL CONSTRAINT PK_Payments PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL,
                UserId INTEGER NOT NULL,
                Plan TEXT NOT NULL DEFAULT '',
                Period TEXT NOT NULL DEFAULT 'month',
                Amount TEXT NOT NULL,
                Currency TEXT NOT NULL DEFAULT 'RUB',
                Status TEXT NOT NULL DEFAULT 'succeeded',
                Provider TEXT NOT NULL DEFAULT 'demo',
                CardBrand TEXT NOT NULL DEFAULT '',
                CardLast4 TEXT NOT NULL DEFAULT '',
                ReceiptNo TEXT NOT NULL DEFAULT '',
                Description TEXT NOT NULL DEFAULT '',
                CreatedAt TEXT NOT NULL
            )");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgSubscriptions_OrganizationId_Status ON OrgSubscriptions (OrganizationId, Status)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_Payments_OrganizationId_CreatedAt ON Payments (OrganizationId, CreatedAt)");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS UserNotes (
                Id INTEGER NOT NULL CONSTRAINT PK_UserNotes PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL,
                Title TEXT NOT NULL DEFAULT '',
                Body TEXT NOT NULL DEFAULT '',
                Color TEXT NOT NULL DEFAULT 'default',
                IsPinned INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            )");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_UserNotes_UserId ON UserNotes (UserId)");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS OrgTasks (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgTasks PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL,
                Title TEXT NOT NULL DEFAULT '',
                Description TEXT NOT NULL DEFAULT '',
                Status TEXT NOT NULL DEFAULT 'todo',
                Priority TEXT NOT NULL DEFAULT 'normal',
                AssigneeId INTEGER NULL,
                CreatedById INTEGER NOT NULL DEFAULT 0,
                DueAt TEXT NULL,
                ChecklistJson TEXT NOT NULL DEFAULT '[]',
                SortOrder REAL NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                CompletedAt TEXT NULL
            )");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgTasks_OrganizationId_Status ON OrgTasks (OrganizationId, Status)");
        EnsureColumn(db, logger, "OrgTasks", "ProjectId", "ALTER TABLE OrgTasks ADD COLUMN ProjectId INTEGER NULL");
        EnsureColumn(db, logger, "Organizations", "AiEnabled", "ALTER TABLE Organizations ADD COLUMN AiEnabled INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(db, logger, "Organizations", "DefaultRole", "ALTER TABLE Organizations ADD COLUMN DefaultRole TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "OrgRoles", "Description", "ALTER TABLE OrgRoles ADD COLUMN Description TEXT NOT NULL DEFAULT ''");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS OrgProjects (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgProjects PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL,
                Name TEXT NOT NULL DEFAULT '',
                Description TEXT NOT NULL DEFAULT '',
                Color TEXT NOT NULL DEFAULT '#338ced',
                CreatedById INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL
            )");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgProjects_OrganizationId ON OrgProjects (OrganizationId)");
        EnsureColumn(db, logger, "Users", "ExtraPermsJson", "ALTER TABLE Users ADD COLUMN ExtraPermsJson TEXT NOT NULL DEFAULT '[]'");
        EnsureColumn(db, logger, "Users", "DepartmentId", "ALTER TABLE Users ADD COLUMN DepartmentId INTEGER NULL");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS OrgDepartments (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgDepartments PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL,
                Name TEXT NOT NULL DEFAULT '',
                Description TEXT NOT NULL DEFAULT '',
                Color TEXT NOT NULL DEFAULT '#338ced',
                ParentId INTEGER NULL,
                HeadId INTEGER NULL,
                SortOrder INTEGER NOT NULL DEFAULT 0,
                CreatedById INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL
            )");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgDepartments_OrganizationId ON OrgDepartments (OrganizationId)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_ChatMessages_UserId_CreatedAt ON ChatMessages (UserId, CreatedAt)");
        EnsureColumn(db, logger, "PlatformNotices", "Title", "ALTER TABLE PlatformNotices ADD COLUMN Title TEXT NOT NULL DEFAULT ''");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS SupportTickets (
                Id INTEGER NOT NULL CONSTRAINT PK_SupportTickets PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL,
                Subject TEXT NOT NULL DEFAULT '',
                Status TEXT NOT NULL DEFAULT 'open',
                UserUnread INTEGER NOT NULL DEFAULT 0,
                StaffUnread INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            )");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS SupportMessages (
                Id INTEGER NOT NULL CONSTRAINT PK_SupportMessages PRIMARY KEY AUTOINCREMENT,
                TicketId INTEGER NOT NULL,
                UserId INTEGER NOT NULL,
                Text TEXT NOT NULL DEFAULT '',
                IsStaff INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL
            )");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_SupportTickets_UserId ON SupportTickets (UserId)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_SupportMessages_TicketId ON SupportMessages (TicketId)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_Payments_UserId ON Payments (UserId)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgTransactions_OrganizationId_CreatedAt ON OrgTransactions (OrganizationId, CreatedAt)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgTransactions_UserId ON OrgTransactions (UserId)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_Transactions_UserId_CreatedAt ON Transactions (UserId, CreatedAt)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgJoinRequests_OrganizationId_Status ON OrgJoinRequests (OrganizationId, Status)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgJoinRequests_UserId ON OrgJoinRequests (UserId)");
        db.Database.ExecuteSqlRaw("CREATE UNIQUE INDEX IF NOT EXISTS IX_OrgAccessTokens_Code ON OrgAccessTokens (Code)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgAccessTokens_OrganizationId ON OrgAccessTokens (OrganizationId)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_ChatMessages_ChannelId_CreatedAt ON ChatMessages (ChannelId, CreatedAt)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_Users_OrgCode ON Users (OrgCode)");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_StoredFiles_ChannelId ON StoredFiles (ChannelId)");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS OrgMeetings (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgMeetings PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL,
                Title TEXT NOT NULL DEFAULT '',
                Description TEXT NOT NULL DEFAULT '',
                StartsAt TEXT NOT NULL,
                DurationMinutes INTEGER NOT NULL DEFAULT 60,
                Place TEXT NOT NULL DEFAULT '',
                DepartmentId INTEGER NULL,
                Color TEXT NOT NULL DEFAULT '#338ced',
                CreatedById INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL
            )");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgMeetings_OrganizationId_StartsAt ON OrgMeetings (OrganizationId, StartsAt)");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS OrgDocuments (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgDocuments PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL,
                Folder TEXT NOT NULL DEFAULT '',
                Name TEXT NOT NULL DEFAULT '',
                Size INTEGER NOT NULL DEFAULT 0,
                Data BLOB NOT NULL,
                UploadedById INTEGER NOT NULL DEFAULT 0,
                CreatedAt TEXT NOT NULL
            )");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgDocuments_OrganizationId ON OrgDocuments (OrganizationId)");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS OrgBudgets (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgBudgets PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL,
                Category TEXT NOT NULL DEFAULT '',
                ""Limit"" TEXT NOT NULL DEFAULT '0',
                Currency TEXT NOT NULL DEFAULT 'USD'
            )");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_OrgBudgets_OrganizationId ON OrgBudgets (OrganizationId)");
        EnsureColumn(db, logger, "ChatMessages", "ParentId", "ALTER TABLE ChatMessages ADD COLUMN ParentId INTEGER NULL");
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_ChatMessages_ParentId ON ChatMessages (ParentId)");
        db.Database.ExecuteSqlRaw(@"
            CREATE TABLE IF NOT EXISTS ChannelReads (
                Id INTEGER NOT NULL CONSTRAINT PK_ChannelReads PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL,
                ChannelId INTEGER NOT NULL,
                LastReadId INTEGER NOT NULL DEFAULT 0,
                Muted INTEGER NOT NULL DEFAULT 0
            )");
        db.Database.ExecuteSqlRaw("CREATE UNIQUE INDEX IF NOT EXISTS IX_ChannelReads_UserId_ChannelId ON ChannelReads (UserId, ChannelId)");
        EnsureColumn(db, logger, "Users", "SessionStamp", "ALTER TABLE Users ADD COLUMN SessionStamp TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "Users", "TimeZone", "ALTER TABLE Users ADD COLUMN TimeZone TEXT NOT NULL DEFAULT ''");
        EnsureColumn(db, logger, "ChatMessages", "EditedAt", "ALTER TABLE ChatMessages ADD COLUMN EditedAt TEXT NULL");
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS MessageReactions (
                Id INTEGER NOT NULL CONSTRAINT PK_MessageReactions PRIMARY KEY AUTOINCREMENT,
                MessageId INTEGER NOT NULL, UserId INTEGER NOT NULL, Emoji TEXT NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MessageReactions_MessageId_UserId_Emoji ON MessageReactions (MessageId, UserId, Emoji);
            CREATE TABLE IF NOT EXISTS Notifications (
                Id INTEGER NOT NULL CONSTRAINT PK_Notifications PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL, OrganizationId INTEGER NOT NULL, Kind TEXT NOT NULL,
                Title TEXT NOT NULL, Text TEXT NOT NULL, Url TEXT NOT NULL,
                TaskId INTEGER NULL, ChannelId INTEGER NULL, MessageId INTEGER NULL, ThreadId INTEGER NULL,
                OnceKey TEXT NULL, IsRead INTEGER NOT NULL, CreatedAt TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_Notifications_UserId_IsRead ON Notifications (UserId, IsRead);
            CREATE INDEX IF NOT EXISTS IX_Notifications_MessageId ON Notifications (MessageId);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Notifications_OnceKey ON Notifications (OnceKey);
            CREATE TABLE IF NOT EXISTS OrgMembers (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgMembers PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL, OrganizationId INTEGER NOT NULL, IsAdmin INTEGER NOT NULL,
                Role TEXT NOT NULL, RolesJson TEXT NOT NULL, ExtraPermsJson TEXT NOT NULL, DepartmentId INTEGER NULL,
                JoinedAt TEXT NOT NULL, OpenedAt TEXT NOT NULL,
                CONSTRAINT FK_OrgMembers_Users_UserId FOREIGN KEY (UserId) REFERENCES Users (Id) ON DELETE CASCADE,
                CONSTRAINT FK_OrgMembers_Organizations_OrganizationId FOREIGN KEY (OrganizationId) REFERENCES Organizations (Id) ON DELETE CASCADE);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_OrgMembers_UserId_OrganizationId ON OrgMembers (UserId, OrganizationId);
            CREATE INDEX IF NOT EXISTS IX_OrgMembers_OrganizationId ON OrgMembers (OrganizationId);
            CREATE TABLE IF NOT EXISTS OrgSheets (
                Id INTEGER NOT NULL CONSTRAINT PK_OrgSheets PRIMARY KEY AUTOINCREMENT,
                OrganizationId INTEGER NOT NULL, Name TEXT NOT NULL, Access TEXT NOT NULL, LayoutJson TEXT NOT NULL,
                Rev INTEGER NOT NULL, Cells INTEGER NOT NULL, Size INTEGER NOT NULL, CreatedById INTEGER NOT NULL, UpdatedById INTEGER NOT NULL,
                CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_OrgSheets_OrganizationId ON OrgSheets (OrganizationId);
            CREATE TABLE IF NOT EXISTS OrgSheetCells (
                SheetId INTEGER NOT NULL, RowId INTEGER NOT NULL, ColId INTEGER NOT NULL,
                Value TEXT NOT NULL, Style TEXT NOT NULL,
                CONSTRAINT PK_OrgSheetCells PRIMARY KEY (SheetId, RowId, ColId));
            """);
        if (!ColumnExists(db, "Logs", "OrganizationId"))
        {
            const string addOrganization = $"""
                ALTER TABLE Logs ADD COLUMN OrganizationId INTEGER NULL;
                UPDATE Logs SET OrganizationId = (
                    SELECT o.Id FROM Users u JOIN Organizations o ON o.InviteCode = u.OrgCode WHERE u.Id = Logs.UserId AND u.PlatformHomeJson = '')
                WHERE {OrgLogActions};
                """;
            db.Database.ExecuteSqlRaw(addOrganization);
            logger.LogInformation("Applied schema patch for Logs.OrganizationId");
        }
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_Logs_OrganizationId_CreatedAt ON Logs (OrganizationId, CreatedAt)");
        db.Database.ExecuteSqlRaw("UPDATE OrgRoles SET SortOrder = Id WHERE SortOrder = 0");
        db.Database.ExecuteSqlRaw("UPDATE Channels SET SortOrder = Id WHERE SortOrder = 0");
    }

    /// <summary>
    /// Старые записи журнала, которые относятся к организации автора (см. AppDbContext.OutsideOrgs).
    /// Администраторов платформы, которые сейчас смотрят чужую организацию, пропускаем: их записи не о ней.
    /// </summary>
    private const string OrgLogActions = """
        "Action" NOT IN ('ADD_TX', 'DELETE_TX', 'FIN_SETTINGS', 'ORG_DELETE_BY_OWNER') AND "Action" NOT LIKE 'PLATFORM\_%' ESCAPE '\'
        """;

    /// <summary>Досоздаёт в существующей базе Postgres колонки и таблицы, появившиеся в новых версиях.</summary>
    private static void PreparePostgres(AppDbContext db)
    {
        var statements = new[]
        {
            """
            ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "EmailKey" text NULL;
            ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "LoginKey" text NULL;
            ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "EmailConfirmedAt" timestamp without time zone NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_Users_EmailKey" ON "Users" ("EmailKey");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_Users_LoginKey" ON "Users" ("LoginKey");
            CREATE TABLE IF NOT EXISTS "EmailChallenges" (
                "Email" text PRIMARY KEY, "Ticket" text NOT NULL, "Payload" text NOT NULL,
                "Attempts" integer NOT NULL, "SentAt" timestamp without time zone NOT NULL,
                "ExpiresAt" timestamp without time zone NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_EmailChallenges_Ticket" ON "EmailChallenges" ("Ticket");
            """,
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"IsPlatformAdmin\" boolean NOT NULL DEFAULT FALSE",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"IsBanned\" boolean NOT NULL DEFAULT FALSE",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"BanReason\" text NOT NULL DEFAULT ''",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"PlatformHomeJson\" text NOT NULL DEFAULT ''",
            "ALTER TABLE \"Organizations\" ADD COLUMN IF NOT EXISTS \"Description\" text NOT NULL DEFAULT ''",
            "ALTER TABLE \"Organizations\" ADD COLUMN IF NOT EXISTS \"JoinMode\" text NOT NULL DEFAULT 'request'",
            "ALTER TABLE \"Organizations\" ADD COLUMN IF NOT EXISTS \"IsOfficial\" boolean NOT NULL DEFAULT FALSE",
            "ALTER TABLE \"Organizations\" ADD COLUMN IF NOT EXISTS \"Plan\" text NOT NULL DEFAULT 'free'",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"ProUntil\" timestamp without time zone NULL",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"ProPeriod\" text NOT NULL DEFAULT 'month'",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"ProAutoRenew\" boolean NOT NULL DEFAULT TRUE",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"NameStyle\" text NOT NULL DEFAULT ''",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"AccentColor\" text NOT NULL DEFAULT ''",
            """
            ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "StatusUntil" timestamp without time zone NULL
            """,
            """
            CREATE TABLE IF NOT EXISTS "OrgImages" (
                "Id" serial PRIMARY KEY, "OrganizationId" integer NOT NULL, "Slot" integer NOT NULL,
                "Name" text NOT NULL, "Mime" text NOT NULL, "Data" bytea NOT NULL,
                UNIQUE("OrganizationId", "Name"), UNIQUE("OrganizationId", "Slot"))
            """,
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"PresenceMode\" text NOT NULL DEFAULT ''",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"FinanceJson\" text NOT NULL DEFAULT ''",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"TwoFactorEnabled\" boolean NOT NULL DEFAULT false",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"TotpSecret\" text NOT NULL DEFAULT ''",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"TotpLastStep\" bigint NOT NULL DEFAULT 0",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"RecoveryCodesJson\" text NOT NULL DEFAULT ''",
            "ALTER TABLE \"ChatMessages\" ADD COLUMN IF NOT EXISTS \"ImageId\" integer NULL",
            "ALTER TABLE \"StoredFiles\" ADD COLUMN IF NOT EXISTS \"ChannelId\" integer NULL",
            "ALTER TABLE \"ChatMessages\" ADD COLUMN IF NOT EXISTS \"FileId\" integer NULL",
            "ALTER TABLE \"ChatMessages\" ADD COLUMN IF NOT EXISTS \"FileKind\" text NOT NULL DEFAULT ''",
            "ALTER TABLE \"ChatMessages\" ADD COLUMN IF NOT EXISTS \"FileName\" text NOT NULL DEFAULT ''",
            "ALTER TABLE \"ChatMessages\" ADD COLUMN IF NOT EXISTS \"FileSize\" integer NOT NULL DEFAULT 0",
            "ALTER TABLE \"ChatMessages\" ADD COLUMN IF NOT EXISTS \"Duration\" integer NOT NULL DEFAULT 0",
            "CREATE INDEX IF NOT EXISTS \"IX_StoredFiles_ChannelId\" ON \"StoredFiles\" (\"ChannelId\")",
            @"CREATE TABLE IF NOT EXISTS ""UserNotes"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""UserId"" integer NOT NULL,
                ""Title"" text NOT NULL,
                ""Body"" text NOT NULL,
                ""Color"" text NOT NULL,
                ""IsPinned"" boolean NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                ""UpdatedAt"" timestamp without time zone NOT NULL,
                CONSTRAINT ""PK_UserNotes"" PRIMARY KEY (""Id"")
            )",
            "CREATE INDEX IF NOT EXISTS \"IX_UserNotes_UserId\" ON \"UserNotes\" (\"UserId\")",
            @"CREATE TABLE IF NOT EXISTS ""OrgTasks"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""OrganizationId"" integer NOT NULL,
                ""Title"" text NOT NULL,
                ""Description"" text NOT NULL,
                ""Status"" text NOT NULL,
                ""Priority"" text NOT NULL,
                ""AssigneeId"" integer NULL,
                ""CreatedById"" integer NOT NULL,
                ""DueAt"" timestamp without time zone NULL,
                ""ChecklistJson"" text NOT NULL,
                ""SortOrder"" double precision NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                ""UpdatedAt"" timestamp without time zone NOT NULL,
                ""CompletedAt"" timestamp without time zone NULL,
                CONSTRAINT ""PK_OrgTasks"" PRIMARY KEY (""Id"")
            )",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgTasks_OrganizationId_Status\" ON \"OrgTasks\" (\"OrganizationId\", \"Status\")",
            "ALTER TABLE \"OrgTasks\" ADD COLUMN IF NOT EXISTS \"ProjectId\" integer NULL",
            "ALTER TABLE \"Organizations\" ADD COLUMN IF NOT EXISTS \"AiEnabled\" boolean NOT NULL DEFAULT false",
            "ALTER TABLE \"Organizations\" ADD COLUMN IF NOT EXISTS \"DefaultRole\" text NOT NULL DEFAULT ''",
            "ALTER TABLE \"OrgRoles\" ADD COLUMN IF NOT EXISTS \"Description\" text NOT NULL DEFAULT ''",
            @"CREATE TABLE IF NOT EXISTS ""OrgProjects"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""OrganizationId"" integer NOT NULL,
                ""Name"" text NOT NULL,
                ""Description"" text NOT NULL,
                ""Color"" text NOT NULL,
                ""CreatedById"" integer NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                CONSTRAINT ""PK_OrgProjects"" PRIMARY KEY (""Id"")
            )",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgProjects_OrganizationId\" ON \"OrgProjects\" (\"OrganizationId\")",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"ExtraPermsJson\" text NOT NULL DEFAULT '[]'",
            "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"DepartmentId\" integer NULL",
            @"CREATE TABLE IF NOT EXISTS ""OrgDepartments"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""OrganizationId"" integer NOT NULL,
                ""Name"" text NOT NULL,
                ""Description"" text NOT NULL,
                ""Color"" text NOT NULL,
                ""ParentId"" integer NULL,
                ""HeadId"" integer NULL,
                ""SortOrder"" integer NOT NULL,
                ""CreatedById"" integer NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                CONSTRAINT ""PK_OrgDepartments"" PRIMARY KEY (""Id"")
            )",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgDepartments_OrganizationId\" ON \"OrgDepartments\" (\"OrganizationId\")",
            "CREATE INDEX IF NOT EXISTS \"IX_ChatMessages_UserId_CreatedAt\" ON \"ChatMessages\" (\"UserId\", \"CreatedAt\")",
            "CREATE INDEX IF NOT EXISTS \"IX_Payments_UserId\" ON \"Payments\" (\"UserId\")",
            @"CREATE TABLE IF NOT EXISTS ""OrgSubscriptions"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""OrganizationId"" integer NOT NULL,
                ""Plan"" text NOT NULL,
                ""Period"" text NOT NULL,
                ""Status"" text NOT NULL,
                ""StartedAt"" timestamp without time zone NOT NULL,
                ""CurrentPeriodEnd"" timestamp without time zone NOT NULL,
                ""CancelAtPeriodEnd"" boolean NOT NULL,
                ""GrantedOfficial"" boolean NOT NULL,
                ""CreatedById"" integer NOT NULL,
                CONSTRAINT ""PK_OrgSubscriptions"" PRIMARY KEY (""Id""),
                CONSTRAINT ""FK_OrgSubscriptions_Organizations_OrganizationId"" FOREIGN KEY (""OrganizationId"") REFERENCES ""Organizations"" (""Id"") ON DELETE CASCADE
            )",
            @"CREATE TABLE IF NOT EXISTS ""Payments"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""OrganizationId"" integer NOT NULL,
                ""UserId"" integer NOT NULL,
                ""Plan"" text NOT NULL,
                ""Period"" text NOT NULL,
                ""Amount"" numeric(18,2) NOT NULL,
                ""Currency"" text NOT NULL,
                ""Status"" text NOT NULL,
                ""Provider"" text NOT NULL,
                ""CardBrand"" text NOT NULL,
                ""CardLast4"" text NOT NULL,
                ""ReceiptNo"" text NOT NULL,
                ""Description"" text NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                CONSTRAINT ""PK_Payments"" PRIMARY KEY (""Id"")
            )",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgSubscriptions_OrganizationId_Status\" ON \"OrgSubscriptions\" (\"OrganizationId\", \"Status\")",
            "CREATE INDEX IF NOT EXISTS \"IX_Payments_OrganizationId_CreatedAt\" ON \"Payments\" (\"OrganizationId\", \"CreatedAt\")",
            @"CREATE TABLE IF NOT EXISTS ""OrgTransactions"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""OrganizationId"" integer NOT NULL,
                ""UserId"" integer NOT NULL,
                ""Amount"" numeric NOT NULL,
                ""Category"" text NOT NULL,
                ""Comment"" text NOT NULL,
                ""Currency"" text NOT NULL,
                ""IsVoided"" boolean NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                CONSTRAINT ""PK_OrgTransactions"" PRIMARY KEY (""Id""),
                CONSTRAINT ""FK_OrgTransactions_Organizations_OrganizationId"" FOREIGN KEY (""OrganizationId"") REFERENCES ""Organizations"" (""Id"") ON DELETE CASCADE,
                CONSTRAINT ""FK_OrgTransactions_Users_UserId"" FOREIGN KEY (""UserId"") REFERENCES ""Users"" (""Id"") ON DELETE CASCADE
            )",
            @"CREATE TABLE IF NOT EXISTS ""OrgJoinRequests"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""OrganizationId"" integer NOT NULL,
                ""UserId"" integer NOT NULL,
                ""Message"" text NOT NULL,
                ""Status"" text NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                ""ReviewedById"" integer NULL,
                ""ReviewedAt"" timestamp without time zone NULL,
                CONSTRAINT ""PK_OrgJoinRequests"" PRIMARY KEY (""Id""),
                CONSTRAINT ""FK_OrgJoinRequests_Organizations_OrganizationId"" FOREIGN KEY (""OrganizationId"") REFERENCES ""Organizations"" (""Id"") ON DELETE CASCADE,
                CONSTRAINT ""FK_OrgJoinRequests_Users_UserId"" FOREIGN KEY (""UserId"") REFERENCES ""Users"" (""Id"") ON DELETE CASCADE
            )",
            @"CREATE TABLE IF NOT EXISTS ""OrgAccessTokens"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""OrganizationId"" integer NOT NULL,
                ""Code"" text NOT NULL,
                ""Note"" text NOT NULL,
                ""CreatedById"" integer NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                ""ExpiresAt"" timestamp without time zone NULL,
                ""UsedById"" integer NULL,
                ""UsedAt"" timestamp without time zone NULL,
                CONSTRAINT ""PK_OrgAccessTokens"" PRIMARY KEY (""Id""),
                CONSTRAINT ""FK_OrgAccessTokens_Organizations_OrganizationId"" FOREIGN KEY (""OrganizationId"") REFERENCES ""Organizations"" (""Id"") ON DELETE CASCADE
            )",
            @"CREATE TABLE IF NOT EXISTS ""PlatformNotices"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""Text"" text NOT NULL,
                ""Kind"" text NOT NULL,
                ""IsActive"" boolean NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                CONSTRAINT ""PK_PlatformNotices"" PRIMARY KEY (""Id"")
            )",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgTransactions_OrganizationId_CreatedAt\" ON \"OrgTransactions\" (\"OrganizationId\", \"CreatedAt\")",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgTransactions_UserId\" ON \"OrgTransactions\" (\"UserId\")",
            "CREATE INDEX IF NOT EXISTS \"IX_Transactions_UserId_CreatedAt\" ON \"Transactions\" (\"UserId\", \"CreatedAt\")",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgJoinRequests_OrganizationId_Status\" ON \"OrgJoinRequests\" (\"OrganizationId\", \"Status\")",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgJoinRequests_UserId\" ON \"OrgJoinRequests\" (\"UserId\")",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_OrgAccessTokens_Code\" ON \"OrgAccessTokens\" (\"Code\")",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgAccessTokens_OrganizationId\" ON \"OrgAccessTokens\" (\"OrganizationId\")",
            "ALTER TABLE \"PlatformNotices\" ADD COLUMN IF NOT EXISTS \"Title\" text NOT NULL DEFAULT ''",
            @"CREATE TABLE IF NOT EXISTS ""SupportTickets"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""UserId"" integer NOT NULL,
                ""Subject"" text NOT NULL,
                ""Status"" text NOT NULL,
                ""UserUnread"" boolean NOT NULL,
                ""StaffUnread"" boolean NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                ""UpdatedAt"" timestamp without time zone NOT NULL,
                CONSTRAINT ""PK_SupportTickets"" PRIMARY KEY (""Id"")
            )",
            @"CREATE TABLE IF NOT EXISTS ""SupportMessages"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""TicketId"" integer NOT NULL,
                ""UserId"" integer NOT NULL,
                ""Text"" text NOT NULL,
                ""IsStaff"" boolean NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                CONSTRAINT ""PK_SupportMessages"" PRIMARY KEY (""Id"")
            )",
            "CREATE INDEX IF NOT EXISTS \"IX_SupportTickets_UserId\" ON \"SupportTickets\" (\"UserId\")",
            "CREATE INDEX IF NOT EXISTS \"IX_SupportMessages_TicketId\" ON \"SupportMessages\" (\"TicketId\")",
            @"CREATE TABLE IF NOT EXISTS ""OrgMeetings"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""OrganizationId"" integer NOT NULL,
                ""Title"" text NOT NULL,
                ""Description"" text NOT NULL,
                ""StartsAt"" timestamp without time zone NOT NULL,
                ""DurationMinutes"" integer NOT NULL,
                ""Place"" text NOT NULL,
                ""DepartmentId"" integer NULL,
                ""Color"" text NOT NULL,
                ""CreatedById"" integer NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                CONSTRAINT ""PK_OrgMeetings"" PRIMARY KEY (""Id"")
            )",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgMeetings_OrganizationId_StartsAt\" ON \"OrgMeetings\" (\"OrganizationId\", \"StartsAt\")",
            @"CREATE TABLE IF NOT EXISTS ""OrgDocuments"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""OrganizationId"" integer NOT NULL,
                ""Folder"" text NOT NULL,
                ""Name"" text NOT NULL,
                ""Size"" bigint NOT NULL,
                ""Data"" bytea NOT NULL,
                ""UploadedById"" integer NOT NULL,
                ""CreatedAt"" timestamp without time zone NOT NULL,
                CONSTRAINT ""PK_OrgDocuments"" PRIMARY KEY (""Id"")
            )",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgDocuments_OrganizationId\" ON \"OrgDocuments\" (\"OrganizationId\")",
            @"CREATE TABLE IF NOT EXISTS ""OrgBudgets"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""OrganizationId"" integer NOT NULL,
                ""Category"" text NOT NULL,
                ""Limit"" numeric(18,2) NOT NULL,
                ""Currency"" text NOT NULL,
                CONSTRAINT ""PK_OrgBudgets"" PRIMARY KEY (""Id"")
            )",
            "CREATE INDEX IF NOT EXISTS \"IX_OrgBudgets_OrganizationId\" ON \"OrgBudgets\" (\"OrganizationId\")",
            "ALTER TABLE \"ChatMessages\" ADD COLUMN IF NOT EXISTS \"ParentId\" integer NULL",
            "CREATE INDEX IF NOT EXISTS \"IX_ChatMessages_ParentId\" ON \"ChatMessages\" (\"ParentId\")",
            @"CREATE TABLE IF NOT EXISTS ""ChannelReads"" (
                ""Id"" integer GENERATED BY DEFAULT AS IDENTITY,
                ""UserId"" integer NOT NULL,
                ""ChannelId"" integer NOT NULL,
                ""LastReadId"" integer NOT NULL,
                ""Muted"" boolean NOT NULL DEFAULT FALSE,
                CONSTRAINT ""PK_ChannelReads"" PRIMARY KEY (""Id"")
            )",
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_ChannelReads_UserId_ChannelId\" ON \"ChannelReads\" (\"UserId\", \"ChannelId\")",
            """
            ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "SessionStamp" text NOT NULL DEFAULT '';
            ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "TimeZone" text NOT NULL DEFAULT '';
            ALTER TABLE "ChatMessages" ADD COLUMN IF NOT EXISTS "EditedAt" timestamp without time zone NULL;
            CREATE TABLE IF NOT EXISTS "MessageReactions" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY,
                "MessageId" integer NOT NULL, "UserId" integer NOT NULL, "Emoji" text NOT NULL,
                CONSTRAINT "PK_MessageReactions" PRIMARY KEY ("Id"));
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_MessageReactions_MessageId_UserId_Emoji" ON "MessageReactions" ("MessageId", "UserId", "Emoji");
            CREATE TABLE IF NOT EXISTS "Notifications" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY,
                "UserId" integer NOT NULL, "OrganizationId" integer NOT NULL, "Kind" text NOT NULL,
                "Title" text NOT NULL, "Text" text NOT NULL, "Url" text NOT NULL,
                "TaskId" integer NULL, "ChannelId" integer NULL, "MessageId" integer NULL, "ThreadId" integer NULL,
                "OnceKey" text NULL, "IsRead" boolean NOT NULL, "CreatedAt" timestamp without time zone NOT NULL,
                CONSTRAINT "PK_Notifications" PRIMARY KEY ("Id"));
            CREATE INDEX IF NOT EXISTS "IX_Notifications_UserId_IsRead" ON "Notifications" ("UserId", "IsRead");
            CREATE INDEX IF NOT EXISTS "IX_Notifications_MessageId" ON "Notifications" ("MessageId");
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_Notifications_OnceKey" ON "Notifications" ("OnceKey");
            """,
            """
            CREATE TABLE IF NOT EXISTS "OrgMembers" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY,
                "UserId" integer NOT NULL, "OrganizationId" integer NOT NULL, "IsAdmin" boolean NOT NULL,
                "Role" text NOT NULL, "RolesJson" text NOT NULL, "ExtraPermsJson" text NOT NULL, "DepartmentId" integer NULL,
                "JoinedAt" timestamp without time zone NOT NULL, "OpenedAt" timestamp without time zone NOT NULL,
                CONSTRAINT "PK_OrgMembers" PRIMARY KEY ("Id"),
                CONSTRAINT "FK_OrgMembers_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_OrgMembers_Organizations_OrganizationId" FOREIGN KEY ("OrganizationId") REFERENCES "Organizations" ("Id") ON DELETE CASCADE);
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_OrgMembers_UserId_OrganizationId" ON "OrgMembers" ("UserId", "OrganizationId");
            CREATE INDEX IF NOT EXISTS "IX_OrgMembers_OrganizationId" ON "OrgMembers" ("OrganizationId");
            CREATE TABLE IF NOT EXISTS "OrgSheets" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY,
                "OrganizationId" integer NOT NULL, "Name" text NOT NULL, "Access" text NOT NULL, "LayoutJson" text NOT NULL,
                "Rev" integer NOT NULL, "Cells" integer NOT NULL, "Size" integer NOT NULL, "CreatedById" integer NOT NULL, "UpdatedById" integer NOT NULL,
                "CreatedAt" timestamp without time zone NOT NULL, "UpdatedAt" timestamp without time zone NOT NULL,
                CONSTRAINT "PK_OrgSheets" PRIMARY KEY ("Id"));
            CREATE INDEX IF NOT EXISTS "IX_OrgSheets_OrganizationId" ON "OrgSheets" ("OrganizationId");
            CREATE TABLE IF NOT EXISTS "OrgSheetCells" (
                "SheetId" integer NOT NULL, "RowId" integer NOT NULL, "ColId" integer NOT NULL,
                "Value" text NOT NULL, "Style" text NOT NULL,
                CONSTRAINT "PK_OrgSheetCells" PRIMARY KEY ("SheetId", "RowId", "ColId"));
            """,
            $"""
            DO $$ BEGIN
                IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                               WHERE table_schema = current_schema() AND table_name = 'Logs' AND column_name = 'OrganizationId') THEN
                    ALTER TABLE "Logs" ADD COLUMN "OrganizationId" integer NULL;
                    UPDATE "Logs" SET "OrganizationId" = o."Id"
                    FROM "Users" u JOIN "Organizations" o ON o."InviteCode" = u."OrgCode"
                    WHERE u."Id" = "Logs"."UserId" AND u."PlatformHomeJson" = '' AND {OrgLogActions};
                END IF;
            END $$;
            CREATE INDEX IF NOT EXISTS "IX_Logs_OrganizationId_CreatedAt" ON "Logs" ("OrganizationId", "CreatedAt");
            """,
        };

        foreach (var sql in statements)
            db.Database.ExecuteSqlRaw(sql);
    }

    /// <summary>
    /// Аккаунт администратора платформы. Логин — PlatformAdmin:Login (по умолчанию "admin"),
    /// пароль — PlatformAdmin:Password (переменная окружения PlatformAdmin__Password).
    /// Без заданного пароля локально (Development или SQLite) используется "admin123";
    /// на сервере без пароля аккаунт не создаётся и не меняется.
    /// </summary>
    public static void EnsurePlatformAdmin(AppDbContext db, IConfiguration configuration, IWebHostEnvironment environment, ILogger logger)
    {
        var login = configuration["PlatformAdmin:Login"];
        if (string.IsNullOrWhiteSpace(login)) login = "admin";
        login = login.Trim();

        var password = configuration["PlatformAdmin:Password"];
        if (string.IsNullOrWhiteSpace(password))
        {
            if (environment.IsDevelopment() || db.Database.IsSqlite())
            {
                password = "admin123";
            }
            else
            {
                logger.LogWarning("PlatformAdmin__Password is not set: platform admin account was not created or updated");
                return;
            }
        }

        var user = db.Users.FirstOrDefault(u => u.Login == login);
        if (user == null)
        {
            user = new User
            {
                Name = "Администрация платформы",
                Login = login,
                Email = "",
                PasswordHash = CipherTrack.Services.Passwords.Hash(password),
                Role = "",
                RolesJson = "[]",
                OrgCode = "",
                IsAdmin = false,
                IsPlatformAdmin = true
            };
            db.Users.Add(user);
            db.SaveChanges();
            logger.LogInformation("Platform admin account \"{Login}\" created", login);
            return;
        }

        // Членство в организации не трогаем: админ платформы может быть «внутри» чужой организации (PlatformHomeJson).
        var changed = false;
        if (!user.IsPlatformAdmin) { user.IsPlatformAdmin = true; changed = true; }
        if (user.IsBanned) { user.IsBanned = false; user.BanReason = ""; changed = true; }

        bool passwordOk;
        try { passwordOk = BCrypt.Net.BCrypt.Verify(password, user.PasswordHash); }
        catch (BCrypt.Net.SaltParseException) { passwordOk = false; }
        if (!passwordOk) { CipherTrack.Services.AccountSecurity.SetPassword(user, password); changed = true; }

        if (changed)
        {
            db.SaveChanges();
            logger.LogInformation("Platform admin account \"{Login}\" updated", login);
        }
    }

    /// <summary>
    /// Проверка cookie на каждом запросе: удалённый или заблокированный пользователь сразу теряет доступ.
    /// </summary>
    public static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        var idValue = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(idValue, out var userId) || context.Principal == null)
        {
            await RejectAsync(context);
            return;
        }

        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        var state = await (
            from u in db.Users.AsNoTracking()
            where u.Id == userId
            join o in db.Organizations on u.OrgCode equals o.InviteCode into orgs
            from o in orgs.DefaultIfEmpty()
            join m in db.OrgMembers on new { UserId = u.Id, OrgId = o.Id } equals new { m.UserId, OrgId = m.OrganizationId } into members
            from m in members.DefaultIfEmpty()
            select new
            {
                u.IsBanned, u.Login, u.Name, u.Role, u.IsAdmin, u.OrgCode, u.IsPlatformAdmin, u.PresenceMode, u.SessionStamp, u.TimeZone,
                OrgId = (int?)o.Id,
                // Права открытой организации в профиле — копия членства: после чужих изменений её нужно обновить.
                Fresh = u.OrgCode == "" || u.PlatformHomeJson != "" || (m != null && m.IsAdmin == u.IsAdmin && m.Role == u.Role
                    && m.RolesJson == u.RolesJson && m.ExtraPermsJson == u.ExtraPermsJson && m.DepartmentId == u.DepartmentId)
            }).FirstOrDefaultAsync();
        if (state == null || state.IsBanned)
        {
            await RejectAsync(context);
            return;
        }

        // Пароль сменили на другом устройстве — эта сессия больше не действует. Cookie не удаляем: в браузере,
        // где меняли пароль, запоздалый ответ на старый запрос стёр бы уже новую.
        if (!CipherTrack.Services.AccountSecurity.IsCurrent(context.Principal, state.SessionStamp))
        {
            context.RejectPrincipal();
            return;
        }

        // Пояс нужен напоминаниям о сроках: они приходят, когда человека на сайте нет.
        var zone = context.HttpContext.Request.Cookies["ct-tz"];
        if (!string.IsNullOrEmpty(zone) && zone != state.TimeZone && CipherTrack.Services.UserTime.FindZone(zone) != null)
            await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.TimeZone, zone));

        var (role, isAdmin, orgCode, orgId) = (state.Role, state.IsAdmin, state.OrgCode, state.OrgId ?? 0);
        if (!state.Fresh)
        {
            // Выдали роль, исключили или удалили организацию, пока человек работал в другой.
            var user = await CipherTrack.Services.Memberships.RefreshAsync(db, userId);
            (role, isAdmin, orgCode) = (user?.Role ?? "", user?.IsAdmin ?? false, user?.OrgCode ?? "");
            orgId = await db.Organizations.Where(o => o.InviteCode == orgCode).Select(o => o.Id).FirstOrDefaultAsync();
        }
        context.HttpContext.Items[OrgSwitch.ItemKey] = orgId;

        // Человек зашёл на любую страницу — он «в сети». Если только что появился — сообщаем его организациям.
        CipherTrack.Services.PresenceTracker.Touch(userId, state.PresenceMode);
        if (CipherTrack.Services.PresenceTracker.MarkAnnounced(userId, CipherTrack.Services.PresenceTracker.StatusFor(userId)))
        {
            var hub = context.HttpContext.RequestServices.GetRequiredService<Microsoft.AspNetCore.SignalR.IHubContext<ChatHub>>();
            await CipherTrack.Controllers.PresenceController.BroadcastAsync(db, hub.Clients, userId);
        }

        // Права и организация в cookie могли устареть (например, человека приняли в организацию или выдали роль,
        // пока он был в сети). Тогда тихо перевыпускаем cookie с данными из базы — страницы сразу видят новые права.
        var fresh = new Dictionary<string, string>
        {
            ["ChatSession"] = context.Principal.FindFirst("ChatSession")?.Value ?? Guid.NewGuid().ToString("N"),
            [ClaimTypes.Name] = state.Login,
            ["FullName"] = state.Name,
            ["Role"] = role,
            ["IsAdmin"] = isAdmin.ToString(),
            ["OrgCode"] = orgCode,
            ["IsPlatformAdmin"] = state.IsPlatformAdmin.ToString(),
        };
        var stale = fresh.Any(p => context.Principal.FindFirst(p.Key)?.Value != p.Value);
        if (!stale) return;

        var claims = context.Principal.Claims.Where(c => !fresh.ContainsKey(c.Type)).ToList();
        claims.AddRange(fresh.Select(p => new Claim(p.Key, p.Value)));
        if (string.IsNullOrWhiteSpace(orgCode))
        {
            claims.RemoveAll(c => c.Type == "InspectingOrg");
            claims.Add(new Claim("InspectingOrg", ""));
        }
        context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
        context.ShouldRenew = true;
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    private static void EnsureColumn(AppDbContext db, ILogger logger, string tableName, string columnName, string alterSql)
    {
        if (ColumnExists(db, tableName, columnName)) return;

        db.Database.ExecuteSqlRaw(alterSql);
        logger.LogInformation("Applied schema patch for {Table}.{Column}", tableName, columnName);
    }

    private static bool ColumnExists(AppDbContext db, string tableName, string columnName)
    {
        var connection = db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) connection.Open();

        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info(\"{tableName}\")";

            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader["name"]?.ToString(), columnName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
        finally
        {
            if (shouldClose) connection.Close();
        }
    }

    private static string? FindProjectDirectory(string? startPath)
    {
        if (string.IsNullOrWhiteSpace(startPath)) return null;

        var current = new DirectoryInfo(startPath);
        while (current != null)
        {
            if (File.Exists(Path.Combine(current.FullName, "CipherTrack.csproj")))
                return current.FullName;
            current = current.Parent;
        }

        return null;
    }
}
