using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CipherTrack.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        // CipherTrack.exe --server https://адрес — открыть другой сервер без сохранения настроек.
        var argIndex = Array.IndexOf(args, "--server");
        var serverUrl = argIndex >= 0 && argIndex + 1 < args.Length
            ? args[argIndex + 1].TrimEnd('/')
            : AppSettings.LoadServerUrl() ?? AskServerUrl(null);
        if (serverUrl == null)
            return;

        Application.Run(new MainForm(serverUrl));
    }

    /// <summary>Окно «Адрес сервера». null — пользователь отменил.</summary>
    public static string? AskServerUrl(string? current)
    {
        using var form = new Form
        {
            Text = "CipherTrack — сервер",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ClientSize = new Size(460, 150),
            Icon = AppSettings.LoadIcon()
        };
        var label = new Label { Text = "Адрес сервера CipherTrack (его даёт владелец организации):", Left = 16, Top = 16, Width = 430 };
        var input = new TextBox { Left = 16, Top = 44, Width = 428, Text = current ?? "https://" };
        var ok = new Button { Text = "Подключиться", Left = 238, Top = 96, Width = 110, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Отмена", Left = 354, Top = 96, Width = 90, DialogResult = DialogResult.Cancel };
        form.Controls.AddRange(new Control[] { label, input, ok, cancel });
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        while (form.ShowDialog() == DialogResult.OK)
        {
            var url = input.Text.Trim().TrimEnd('/');
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            {
                AppSettings.SaveServerUrl(url);
                return url;
            }
            MessageBox.Show(form, "Введи адрес вида https://ciphertrack.onrender.com", "CipherTrack", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        return null;
    }
}

/// <summary>Настройки хранятся в %APPDATA%\CipherTrack\settings.json.</summary>
internal static class AppSettings
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CipherTrack");
    private static readonly string FilePath = Path.Combine(Folder, "settings.json");

    public static string WebViewDataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CipherTrack", "WebView2");

    private sealed class Data
    {
        public string? ServerUrl { get; set; }
        /// <summary>Локальный сервер, который приложение запускает само, если адрес — localhost и сервер выключен.</summary>
        public string? LocalServerExe { get; set; }
        /// <summary>Файл базы для локального сервера.</summary>
        public string? LocalDbPath { get; set; }
    }

    private static Data? ReadData()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Путь к локальному серверу и его базе. По умолчанию — %LOCALAPPDATA%\CipherTrack\Server.</summary>
    public static (string Exe, string? DbPath) LoadLocalServer()
    {
        var data = ReadData();
        var exe = !string.IsNullOrWhiteSpace(data?.LocalServerExe)
            ? data!.LocalServerExe!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CipherTrack", "Server", "CipherTrack.exe");
        return (exe, string.IsNullOrWhiteSpace(data?.LocalDbPath) ? null : data!.LocalDbPath);
    }

    public static string? LoadServerUrl()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var saved = JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath))?.ServerUrl;
                if (!string.IsNullOrWhiteSpace(saved))
                    return saved;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Повреждённый файл настроек — просто спросим адрес заново.
        }

        var builtIn = ReadResource("server-url.txt")?.Trim();
        return string.IsNullOrWhiteSpace(builtIn) || builtIn.StartsWith('#') ? null : builtIn.TrimEnd('/');
    }

    public static void SaveServerUrl(string url)
    {
        Directory.CreateDirectory(Folder);
        var data = ReadData() ?? new Data();
        data.ServerUrl = url;
        File.WriteAllText(FilePath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static Icon? LoadIcon()
    {
        using var stream = typeof(AppSettings).Assembly.GetManifestResourceStream("CipherTrack.Desktop.app.ico");
        return stream == null ? null : new Icon(stream);
    }

    private static string? ReadResource(string name)
    {
        using var stream = typeof(AppSettings).Assembly.GetManifestResourceStream("CipherTrack.Desktop." + name);
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

internal sealed class MainForm : Form
{
    private static WebView2 CreateWebView() => new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(11, 12, 16) };
    private WebView2 _web = CreateWebView();
    private bool _recovering;
    private long _lastRecovery;
    private int _openVersion;
    private string _serverUrl;
    private CoreWebView2Environment? _env;
    private Form? _callForm;

    public MainForm(string serverUrl)
    {
        _serverUrl = serverUrl;
        Text = "CipherTrack";
        Icon = AppSettings.LoadIcon();
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1400, 860);
        MinimumSize = new Size(960, 600);
        BackColor = Color.FromArgb(11, 12, 16);
        KeyPreview = true;
        Controls.Add(_web);

        KeyDown += OnKeyDown;
        Activated += async (_, _) => await ResumeAsync();
        var minimized = false;
        Resize += async (_, _) =>
        {
            var restored = minimized && WindowState != FormWindowState.Minimized;
            minimized = WindowState == FormWindowState.Minimized;
            if (restored) await ResumeAsync();
        };
        Load += async (_, _) => await InitAsync();
    }

    private long _resumeAt;
    private async Task ResumeAsync()
    {
        var core = _web.CoreWebView2;
        if (core == null || IsDisposed || Disposing || !IsOwnServer(core.Source)) return;
        if (Environment.TickCount64 - _resumeAt < 900) return;
        _resumeAt = Environment.TickCount64;
        try { await core.ExecuteScriptAsync("window.onAppResume?.()"); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    private async Task InitAsync()
    {
        try
        {
            await InitializeWebViewAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (IsDisposed || Disposing) return;
            MessageBox.Show(this, "Не удалось открыть WebView2. Перезапусти приложение.\n" + ex.Message,
                "CipherTrack", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            // Движок WebView2 бывает ещё занят предыдущим окном, которое закрывается (ошибка 0x800700AA) — ждём и пробуем снова.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var env = await CoreWebView2Environment.CreateAsync(null, AppSettings.WebViewDataFolder);
                    if (IsDisposed || Disposing) return;
                    await _web.EnsureCoreWebView2Async(env);
                    if (IsDisposed || Disposing) return;
                    _env = env;
                    break;
                }
                catch (System.Runtime.InteropServices.COMException ex) when ((uint)ex.HResult == 0x800700AA && attempt < 6)
                {
                    await Task.Delay(1500);
                }
            }
        }
        catch (System.Runtime.InteropServices.COMException ex) when ((uint)ex.HResult == 0x800700AA)
        {
            MessageBox.Show(this, "CipherTrack ещё закрывается после прошлого запуска. Подожди несколько секунд и открой приложение снова.",
                "CipherTrack", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
            return;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(this, "Для работы нужен Microsoft Edge WebView2 Runtime.\nОн откроется в браузере — установи его и запусти CipherTrack снова.",
                "CipherTrack", MessageBoxButtons.OK, MessageBoxIcon.Information);
            OpenExternal("https://developer.microsoft.com/microsoft-edge/webview2/");
            Close();
            return;
        }

        var web = _web;
        var core = web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.DocumentTitleChanged += (_, _) => Text = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "CipherTrack" : core.DocumentTitle;

        // Уведомления о новых сообщениях — разрешаем только своему серверу.
        core.PermissionRequested += OnPermissionRequested;

        // Ссылки на другие сайты открываются в обычном браузере, а не внутри приложения.
        // Звонок (/Calls/Room/…) — в отдельном окне, чтобы во время разговора можно было пользоваться приложением.
        core.NewWindowRequested += (_, e) =>
        {
            if (IsOwnServer(e.Uri) && IsCallUrl(e.Uri)) { OpenCallWindow(e); return; }
            e.Handled = true;
            if (IsOwnServer(e.Uri)) core.Navigate(e.Uri);
            else OpenExternal(e.Uri);
        };
        ulong currentNavigation = 0;
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.RenderProcessExited
                or CoreWebView2ProcessFailedKind.BrowserProcessExited)) return;
            if (IsDisposed || Disposing || _recovering || _web != web) return;
            _recovering = true;
            ++_openVersion;
            // Пересоздание контролов и переходы выполняем вне обработчика WebView2.
            var browserExited = e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited;
            BeginInvoke(new Action(async () => await RecoverWebViewAsync(browserExited)));
        };
        core.NavigationStarting += (_, e) =>
        {
            if (!IsOwnServer(e.Uri) && !e.Uri.StartsWith("data:", StringComparison.Ordinal))
            {
                e.Cancel = true;
                OpenExternal(e.Uri);
                return;
            }
            currentNavigation = e.NavigationId;
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (IsDisposed || Disposing || e.NavigationId != currentNavigation || e.IsSuccess || _recovering ||
                e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            // Ошибка старого перехода не должна закрыть уже открывающийся раздел.
            var id = e.NavigationId;
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed || Disposing || _recovering || id != currentNavigation || _web != web) return;
                try { ShowOffline(); }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    // Если процесс уже завершился, восстановлением займётся ProcessFailed.
                    System.Diagnostics.Debug.WriteLine(ex);
                }
            }));
        };

        await OpenServerAsync();
    }

    private async Task RecoverWebViewAsync(bool browserExited)
    {
        try
        {
            if (IsDisposed || Disposing) return;
            var now = Environment.TickCount64;
            if (_lastRecovery != 0 && now - _lastRecovery < 15000)
            {
                MessageBox.Show(this, "Сбой WebView2 повторился. Перезапусти приложение.",
                    "CipherTrack", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _lastRecovery = now;
            if (browserExited)
            {
                _callForm?.Close();
                _web.Dispose();
                _web = CreateWebView();
                Controls.Add(_web);
                await InitAsync();
            }
            else
            {
                // Возвращаемся к разделу без повторной отправки формы.
                var uri = _web.Source;
                var target = uri != null && IsOwnServer(uri.AbsoluteUri) &&
                    uri.AbsolutePath.EndsWith("/Index", StringComparison.OrdinalIgnoreCase)
                    ? uri.AbsoluteUri : _serverUrl + "/Chats/Index";
                _web.CoreWebView2.Navigate(target);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (!IsDisposed) MessageBox.Show(this, "Не удалось восстановить окно. Перезапусти приложение.",
                "CipherTrack", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _recovering = false; }
    }

    private System.Diagnostics.Process? _localServer;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    private bool IsLocalAddress =>
        Uri.TryCreate(_serverUrl, UriKind.Absolute, out var u) && (u.IsLoopback || u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));

    private async Task<bool> IsServerUpAsync()
    {
        try
        {
            using var resp = await Http.GetAsync(_serverUrl + "/health");
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Открывает сервер. Если адрес локальный и сервер выключен — запускает его сам (в фоне, без окна)
    /// и ждёт до 40 секунд, показывая экран загрузки.
    /// </summary>
    private async Task OpenServerAsync()
    {
        var version = ++_openVersion;
        bool Stale() => IsDisposed || Disposing || version != _openVersion;
        var core = _web.CoreWebView2;
        if (core == null) return;

        if (IsLocalAddress && !await IsServerUpAsync())
        {
            if (Stale()) return;
            ShowMessage("Запускаю сервер…", "Локальный сервер CipherTrack был выключен — включаю его. Это займёт несколько секунд.", true);
            if (!StartLocalServer())
            {
                ShowMessage("Сервер не найден", "Локальный сервер CipherTrack не установлен. Нажми Ctrl+Shift+S, чтобы указать адрес сервера, или F5, чтобы проверить снова.", false);
                return;
            }

            for (var i = 0; i < 80 && !await IsServerUpAsync(); i++)
            {
                if (Stale()) return;
                if (_localServer is { HasExited: true }) break;
                await Task.Delay(500);
            }

            if (!await IsServerUpAsync())
            {
                if (Stale()) return;
                ShowMessage("Сервер не запустился", "Не получилось включить локальный сервер. Нажми F5, чтобы попробовать снова.", false);
                return;
            }
        }

        if (!Stale()) core.Navigate(_serverUrl + "/Chats/Index");
    }

    private bool StartLocalServer()
    {
        if (_localServer is { HasExited: false }) return true;
        var (exe, db) = AppSettings.LoadLocalServer();
        if (!File.Exists(exe)) return false;

        var psi = new System.Diagnostics.ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
        };
        psi.ArgumentList.Add("--urls");
        psi.ArgumentList.Add(_serverUrl);
        psi.ArgumentList.Add("--contentRoot");
        psi.ArgumentList.Add(Path.GetDirectoryName(exe)!);
        if (db != null) psi.Environment["CIPHERTRACK_DB_PATH"] = db;
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";

        try
        {
            _localServer = System.Diagnostics.Process.Start(psi);
            return _localServer != null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // Сервер, который запустило приложение, выключаем вместе с окном.
        try
        {
            if (_localServer is { HasExited: false }) _localServer.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        base.OnFormClosed(e);
    }

    /// <summary>Уведомления, микрофон (голосовые и звонки) и камера (звонки) — только для своего сервера.</summary>
    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        if ((e.PermissionKind == CoreWebView2PermissionKind.Notifications
             || e.PermissionKind == CoreWebView2PermissionKind.Microphone
             || e.PermissionKind == CoreWebView2PermissionKind.Camera)
            && IsOwnServer(e.Uri))
            e.State = CoreWebView2PermissionState.Allow;
    }

    private static bool IsCallUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.AbsolutePath.StartsWith("/Calls/Room/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Окно звонка. Одно на приложение: новый звонок открывается в том же окне.</summary>
    private async void OpenCallWindow(CoreWebView2NewWindowRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            if (_callForm is { IsDisposed: false, Controls.Count: > 0 } open && open.Controls[0] is WebView2 { CoreWebView2: { } existing })
            {
                e.Handled = true;
                if (!Uri.TryCreate(existing.Source, UriKind.Absolute, out var cur) || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var want)
                    || !string.Equals(cur.AbsolutePath, want.AbsolutePath, StringComparison.OrdinalIgnoreCase))
                    existing.Navigate(e.Uri);
                if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
                open.Activate();
                return;
            }
            if (_env == null) { e.Handled = true; return; }

            var web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(7, 8, 11) };
            var form = new Form
            {
                Text = "CipherTrack — звонок",
                Icon = AppSettings.LoadIcon(),
                StartPosition = FormStartPosition.CenterScreen,
                Size = new Size(1180, 760),
                MinimumSize = new Size(420, 520),
                BackColor = Color.FromArgb(7, 8, 11)
            };
            form.Controls.Add(web);
            _callForm = form;
            form.Show();
            await web.EnsureCoreWebView2Async(_env);

            var core = web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.PermissionRequested += OnPermissionRequested;
            core.DocumentTitleChanged += (_, _) => form.Text = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "CipherTrack — звонок" : core.DocumentTitle;
            core.WindowCloseRequested += (_, _) => form.Close();
            core.NewWindowRequested += (_, ne) =>
            {
                ne.Handled = true;
                if (IsOwnServer(ne.Uri)) { _web.CoreWebView2?.Navigate(ne.Uri); Activate(); }
                else OpenExternal(ne.Uri);
            };
            core.NavigationStarting += (_, ne) =>
            {
                if (!IsOwnServer(ne.Uri)) { ne.Cancel = true; OpenExternal(ne.Uri); return; }
                // Из окна звонка «в чат» — показываем чат в главном окне, а окно звонка закрываем.
                if (!IsCallUrl(ne.Uri))
                {
                    ne.Cancel = true;
                    var target = ne.Uri;
                    // Закрывать WebView2 из его же обработчика навигации небезопасно.
                    BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed || Disposing || _recovering || form.IsDisposed || !IsOwnServer(target)) return;
                        _web.CoreWebView2?.Navigate(target);
                        Activate();
                        form.Close();
                    }));
                }
            };
            e.NewWindow = core;
            e.Handled = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            e.Handled = true;
            _web.CoreWebView2?.Navigate(e.Uri);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private bool IsOwnServer(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var target) &&
        Uri.TryCreate(_serverUrl, UriKind.Absolute, out var server) &&
        string.Equals(target.Host, server.Host, StringComparison.OrdinalIgnoreCase) && target.Port == server.Port;

    private void ShowOffline() => ShowMessage("Сервер не отвечает",
        IsLocalAddress
            ? "Локальный сервер не отвечает. Нажми F5 — приложение попробует включить его снова."
            : "Бесплатный сервер «засыпает», если им долго не пользовались, и просыпается около минуты. Нажми F5, чтобы попробовать снова, или Ctrl+Shift+S, чтобы сменить адрес сервера.",
        false);

    /// <summary>Экран статуса внутри окна: спиннер (загрузка) или значок предупреждения.</summary>
    private void ShowMessage(string title, string text, bool loading)
    {
        static string Esc(string s) => System.Net.WebUtility.HtmlEncode(s);
        var icon = loading
            ? "<div class='sp'></div>"
            : "<svg width='44' height='44' viewBox='0 0 24 24' fill='none' stroke='#60a5fa' stroke-width='2' stroke-linecap='round' stroke-linejoin='round'><path d='M12 20h.01'/><path d='M8.5 16.43a5 5 0 0 1 7 0'/><path d='M5 12.86a10 10 0 0 1 5.17-2.69'/><path d='M19 12.86a10 10 0 0 0-2-1.3'/><path d='M2 8.82a15 15 0 0 1 4.18-2.65'/><path d='M22 8.82a15 15 0 0 0-11.29-3.76'/><path d='m2 2 20 20'/></svg>";
        var html = "<html><head><title>CipherTrack</title><style>"
            + "body{margin:0;height:100vh;display:grid;place-content:center;text-align:center;background:#0b0c10;color:#e7e9ee;font-family:'Segoe UI',sans-serif;user-select:none}"
            + "h2{font-weight:600;margin:18px 0 8px}p{color:#8a90a0;max-width:440px;line-height:1.6;margin:0 auto}"
            + ".sp{width:40px;height:40px;margin:0 auto;border-radius:50%;border:3px solid rgba(96,165,250,.2);border-top-color:#60a5fa;animation:r .8s linear infinite}"
            + "@keyframes r{to{transform:rotate(360deg)}}</style></head><body>"
            + icon + "<h2>" + Esc(title) + "</h2><p>" + Esc(text) + "</p></body></html>";
        _web.CoreWebView2?.NavigateToString(html);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F5)
        {
            _ = OpenServerAsync();
            e.Handled = true;
        }
        else if (e.Control && e.Shift && e.KeyCode == Keys.S)
        {
            var url = Program.AskServerUrl(_serverUrl);
            if (url != null)
            {
                ++_openVersion;
                _serverUrl = url;
                _web.CoreWebView2?.Navigate(_serverUrl + "/Chats/Index");
            }
            e.Handled = true;
        }
    }

    private static void OpenExternal(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }
}
