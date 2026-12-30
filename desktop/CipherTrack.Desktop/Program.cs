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
            : AppSettings.LoadServerUrl() ?? AskServerUrl(null, null);
        if (serverUrl == null)
            return;

        Application.Run(new MainForm(serverUrl));
    }

    /// <summary>Окно «Адрес сервера». null — пользователь отменил.</summary>
    public static string? AskServerUrl(string? current, IWin32Window? owner)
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

        while (form.ShowDialog(owner) == DialogResult.OK)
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

    /// <summary>Папка данных WebView2. Переменную WEBVIEW2_USER_DATA_FOLDER учитывает и сам WebView2 — с ней работают проверки.</summary>
    public static string WebViewDataFolder { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER") is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CipherTrack", "WebView2"));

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
    private HangGuard? _guard;
    /// <summary>Страница того окна программы, которое сейчас активно.</summary>
    private WebView2? _activeWeb;
    private readonly System.Windows.Forms.Timer _pulse = new() { Interval = 5000 };
    /// <summary>Пока WebView2 запускается, показать страницу ещё негде.</summary>
    private readonly Label _starting = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = "Открываю CipherTrack…",
        BackColor = Color.FromArgb(11, 12, 16), ForeColor = Color.FromArgb(138, 144, 160), Font = new Font("Segoe UI", 12f)
    };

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
        Controls.Add(_starting);
        _starting.BringToFront();

        KeyDown += OnKeyDown;
        Activated += async (_, _) => { Use(_web); await ResumeAsync(); };
        Deactivate += (_, _) => _activeWeb = null;
        // Выключение Windows можно отменить, и тогда программа продолжит работать, а зависшие при выключении закрывает сама Windows.
        FormClosing += (_, e) => { if (!e.Cancel && e.CloseReason != CloseReason.WindowsShutDown) _guard?.Closing(); };
        _pulse.Tick += async (_, _) => { await CheckFramesAsync(); await RetryAsync(); };
        var minimized = false;
        Resize += async (_, _) =>
        {
            var restored = minimized && WindowState != FormWindowState.Minimized;
            minimized = WindowState == FormWindowState.Minimized;
            if (restored) await ResumeAsync();
        };
        Load += async (_, _) => { _guard = new HangGuard(this); _pulse.Start(); await InitAsync(); };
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
                    var ready = _web.EnsureCoreWebView2Async(env);
                    if (await Task.WhenAny(ready, Task.Delay(EngineTimeout)) != ready)
                    {
                        if (IsDisposed || Disposing) return;
                        // Браузер прошлого запуска завис, и новое окно ждало бы его вечно. Если его нет, это просто медленный компьютер.
                        var older = WebViewProcesses.Older(AppSettings.WebViewDataFolder);
                        if (older.Count > 0)
                        {
                            AppLog.Write("Браузер прошлого запуска не отвечает — перезапускаю его");
                            _ = ready.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                            older.ForEach(WebViewProcesses.Kill);
                            ReplaceWebView();
                            continue;
                        }
                    }
                    await ready;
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
        _guard?.Watch(core.BrowserProcessId);
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.DocumentTitleChanged += (_, _) => Text = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "CipherTrack" : core.DocumentTitle;

        // Уведомления о новых сообщениях — разрешаем только своему серверу.
        core.PermissionRequested += OnPermissionRequested;

        // Пока курсор в странице, клавиши получает она, а не окно программы.
        core.WebMessageReceived += OnWebMessage;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(KeysScript);
        if (IsDisposed || Disposing) return;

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
            AppLog.Write($"Сбой WebView2: {e.ProcessFailedKind}, {e.Reason}, код {e.ExitCode}");
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive && _web == web) OnPageStuck(core);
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
            _screen = e.Uri.StartsWith("data:", StringComparison.Ordinal) ? _screen : Screen.None;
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
                _guard?.Watch(0);
                _callForm?.Close();
                // Окно выбора файла отключает главное окно, и включить его обратно было некому.
                Native.EnableWindow(Handle, true);
                ReplaceWebView();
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

    private static readonly TimeSpan EngineTimeout = TimeSpan.FromSeconds(15);

    private void ReplaceWebView()
    {
        var active = _activeWeb == _web;
        _web.Dispose();
        _web = CreateWebView();
        if (active) _activeWeb = _web;
        Controls.Add(_web);
        _starting.Visible = true;
        _starting.BringToFront();
    }

    // ---------- Зависания, которые изнутри страницы видны, а снаружи — нет (остальное — HangGuard) ----------

    /// <summary>Просит страницу нарисовать кадр и отвечает, сколько проверок подряд она его ждёт. 0 — рисовать нечего: страница скрыта или загружается.</summary>
    private const string FrameScript = """
        (() => {
          let p = window.__ctFrame;
          if (!p) { p = window.__ctFrame = { wait: 0 }; document.addEventListener('visibilitychange', () => { p.wait = 0; }); }
          if (document.hidden || document.readyState !== 'complete') return p.wait = 0;
          if (!p.wait) requestAnimationFrame(() => { p.wait = 0; });
          return ++p.wait;
        })()
        """;
    private bool _checking;
    private long _usedAt, _framesRestart;

    private void Use(WebView2 web) { _activeWeb = web; _usedAt = Environment.TickCount64; }

    /// <summary>За компьютером кто-то есть? Экран мог погаснуть или заблокироваться — тогда кадров нет, но это не сбой.</summary>
    private bool SomeoneHere => !Native.ScreenLocked() && (Environment.TickCount64 - _usedAt < 60000 || Native.IdleMilliseconds() < 60000);

    /// <summary>
    /// Страница отвечает, но кадры не появляются — замер процесс, который рисует. Он один на всю программу, и без него страница
    /// цела: перезапускаем только его, введённый текст остаётся. Не помогло — перезапускаем весь браузер.
    /// </summary>
    private async Task CheckFramesAsync()
    {
        var core = _activeWeb?.CoreWebView2;
        if (_checking || core == null || _env == null || _recovering || WindowState == FormWindowState.Minimized || !SomeoneHere) return;
        _checking = true; // при открытом вопросе страницы (confirm) ответ придёт, только когда его закроют
        try
        {
            if (!int.TryParse(await core.ExecuteScriptAsync(FrameScript), out var waits) || waits is not (3 or 6)) return;
            if (waits == 6)
            {
                // Перезапуск браузера открывает страницу заново, поэтому не чаще раза в пять минут.
                if (_framesRestart != 0 && Environment.TickCount64 - _framesRestart < 300000) return;
                _framesRestart = Environment.TickCount64;
            }
            AppLog.Write(waits == 3 ? "Кадры не рисуются — перезапускаю процесс графики" : "Кадры так и не рисуются — перезапускаю браузер");
            if (waits == 6) WebViewProcesses.Kill((int)core.BrowserProcessId);
            else foreach (var info in _env.GetProcessInfos())
                if (info.Kind == CoreWebView2ProcessKind.Gpu) WebViewProcesses.Kill(info.ProcessId);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        finally { _checking = false; }
    }

    private bool _stuck;

    /// <summary>Страница давно не принимает нажатия: её держит собственный скрипт. Даём ещё несколько секунд и открываем её заново.</summary>
    private async void OnPageStuck(CoreWebView2 core)
    {
        if (_stuck || _env == null) return;
        _stuck = true;
        try
        {
            // По документации событие повторяется, пока страница не отвечает, но на деле бывает и одно — поэтому проверяем сами.
            var answer = core.ExecuteScriptAsync("1");
            _ = answer.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            if (await Task.WhenAny(answer, Task.Delay(8000)) == answer || IsDisposed || Disposing || _recovering) return;
            var frame = core.FrameId;
            foreach (var process in await _env.GetProcessExtendedInfosAsync())
                if (process.AssociatedFrameInfos.Any(f => f.FrameId == frame))
                {
                    AppLog.Write("Страница не отвечает — открываю её заново");
                    WebViewProcesses.Kill(process.ProcessInfo.ProcessId); // дальше — обычное восстановление после RenderProcessExited
                    return;
                }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        finally { _stuck = false; }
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
            await ShowAsync(Screen.Loading, "Запускаю сервер…", "Локальный сервер CipherTrack был выключен — включаю его. Это займёт несколько секунд.");
            if (!StartLocalServer())
            {
                await ShowAsync(Screen.Failed, "Сервер не найден", "Локальный сервер CipherTrack не установлен. Укажи адрес другого сервера или проверь ещё раз.");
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
                await ShowAsync(Screen.Failed, "Сервер не запустился", "Не получилось включить локальный сервер.");
                return;
            }
        }

        if (Stale()) return;
        // Уснувший сервер отвечает около минуты. Всё это время должно быть видно, что программа работает, а не зависла.
        if (!IsOwnServer(core.Source))
            await ShowAsync(Screen.Loading, "Подключаюсь к серверу…", "Если сервером долго не пользовались, он просыпается около минуты.");
        if (!Stale() && _web.CoreWebView2 == core) core.Navigate(_serverUrl + "/Chats/Index");
    }

    private bool _retrying;

    /// <summary>На экране «Сервер не отвечает» сами проверяем, не появился ли он.</summary>
    private async Task RetryAsync()
    {
        if (_retrying || _recovering || _screen != Screen.Offline || IsLocalAddress) return;
        _retrying = true;
        var version = _openVersion;
        try
        {
            if (await IsServerUpAsync() && _screen == Screen.Offline && version == _openVersion && !IsDisposed) await OpenServerAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        finally { _retrying = false; }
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
        _pulse.Stop();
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
            form.Activated += (_, _) => Use(web);
            form.Deactivate += (_, _) => _activeWeb = null;
            _callForm = form;
            form.Show();
            await web.EnsureCoreWebView2Async(_env);

            var core = web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.PermissionRequested += OnPermissionRequested;
            core.DocumentTitleChanged += (_, _) => form.Text = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "CipherTrack — звонок" : core.DocumentTitle;
            // Закрывать WebView2 из его же обработчика небезопасно.
            core.WindowCloseRequested += (_, _) => BeginInvoke(form.Close);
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

    /// <summary>Что показывает программа вместо страницы сервера.</summary>
    private enum Screen { None, Loading, Offline, Failed }
    private Screen _screen;

    private void ShowOffline() => _ = ShowAsync(Screen.Offline, "Сервер не отвечает",
        IsLocalAddress
            ? "Локальный сервер не отвечает. Нажми «Повторить» — приложение попробует включить его снова."
            : "Проверь интернет. Бесплатный сервер «засыпает», если им долго не пользовались, и просыпается около минуты. Как только он ответит, приложение откроется само.");

    /// <summary>Экран статуса внутри окна: спиннер (загрузка) или значок предупреждения с кнопками. Возвращается, когда он показан.</summary>
    private async Task ShowAsync(Screen screen, string title, string text)
    {
        static string Esc(string s) => System.Net.WebUtility.HtmlEncode(s);
        var core = _web.CoreWebView2;
        if (core == null) return;
        var icon = screen == Screen.Loading
            ? "<div class='sp'></div>"
            : "<svg width='44' height='44' viewBox='0 0 24 24' fill='none' stroke='#60a5fa' stroke-width='2' stroke-linecap='round' stroke-linejoin='round'><path d='M12 20h.01'/><path d='M8.5 16.43a5 5 0 0 1 7 0'/><path d='M5 12.86a10 10 0 0 1 5.17-2.69'/><path d='M19 12.86a10 10 0 0 0-2-1.3'/><path d='M2 8.82a15 15 0 0 1 4.18-2.65'/><path d='M22 8.82a15 15 0 0 0-11.29-3.76'/><path d='m2 2 20 20'/></svg>";
        var buttons = screen == Screen.Loading ? "" : "<div class='bt'><button data-send='" + RetryMessage + "'>Повторить</button><button class='g' data-send='" + ServerMessage + "'>Сменить адрес сервера</button></div>";
        // Экран загрузки проявляется не сразу: если сервер отвечает быстро, он не должен мелькать.
        var html = "<html><head><title>CipherTrack</title><style>"
            + "body{margin:0;height:100vh;display:grid;place-content:center;text-align:center;background:#0b0c10;color:#e7e9ee;font-family:'Segoe UI',sans-serif;user-select:none" + (screen == Screen.Loading ? ";animation:i .3s .8s both" : "") + "}"
            + "h2{font-weight:600;margin:18px 0 8px}p{color:#8a90a0;max-width:440px;line-height:1.6;margin:0 auto}"
            + ".bt{display:flex;gap:10px;justify-content:center;margin-top:22px}button{font:600 14px 'Segoe UI',sans-serif;color:#fff;background:#2563eb;border:0;border-radius:10px;padding:10px 18px;cursor:pointer}button:hover{background:#3b82f6}.g{background:#1b1e27;color:#c8ccd6}.g:hover{background:#262a35}"
            + ".sp{width:40px;height:40px;margin:0 auto;border-radius:50%;border:3px solid rgba(96,165,250,.2);border-top-color:#60a5fa;animation:r .8s linear infinite}"
            + "@keyframes r{to{transform:rotate(360deg)}}@keyframes i{from{opacity:0}}</style></head><body><div>"
            + icon + "<h2>" + Esc(title) + "</h2><p>" + Esc(text) + "</p>" + buttons + "</div></body></html>";

        var shown = new TaskCompletionSource();
        void Done(object? sender, CoreWebView2NavigationCompletedEventArgs e) => shown.TrySetResult();
        _screen = screen;
        core.NavigationCompleted += Done;
        try
        {
            core.NavigateToString(html);
            await Task.WhenAny(shown.Task, Task.Delay(2000));
            _starting.Visible = false;
        }
        finally
        {
            if (!IsDisposed && !Disposing && _web.CoreWebView2 == core) core.NavigationCompleted -= Done;
        }
    }

    // ---------- Клавиши и кнопки ----------
    private const string RetryMessage = "ct:retry", ServerMessage = "ct:server";

    /// <summary>F5 на экранах программы и Ctrl+Shift+S везде. На страницах сервера F5 работает сама.</summary>
    private const string KeysScript = $$"""
        if (window === top && window.chrome && chrome.webview) {
          const send = text => chrome.webview.postMessage(text);
          addEventListener('keydown', e => {
            if (e.key === 'F5' && location.protocol === 'about:') { e.preventDefault(); send('{{RetryMessage}}'); }
            if (e.code === 'KeyS' && e.ctrlKey && e.shiftKey && !e.altKey) { e.preventDefault(); send('{{ServerMessage}}'); }
          }, true);
          if (location.protocol === 'about:') addEventListener('click', e => { const b = e.target.closest('[data-send]'); if (b) send(b.dataset.send); });
        }
        """;

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Окно с вопросом нельзя открывать прямо из обработчика WebView2: браузер ждал бы, пока его закроют.
        string text;
        try { text = e.TryGetWebMessageAsString(); }
        catch (ArgumentException) { return; } // страница прислала не текст — это не нам
        if (text == ServerMessage) BeginInvoke(ChangeServer);
        else if (text == RetryMessage && _screen != Screen.None) BeginInvoke(() => { _ = OpenServerAsync(); });
    }

    private bool _choosing;
    private void ChangeServer()
    {
        if (_choosing || IsDisposed || Disposing) return;
        _choosing = true;
        try
        {
            var url = Program.AskServerUrl(_serverUrl, this);
            if (url == null) return;
            _serverUrl = url;
            _ = OpenServerAsync();
        }
        finally { _choosing = false; }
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
            BeginInvoke(ChangeServer);
            e.Handled = true;
        }
    }

    private static void OpenExternal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;
        // Браузер по умолчанию может открываться долго, а этот метод вызывают обработчики WebView2: окно не должно его ждать.
        _ = Task.Run(() =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { AppLog.Write("Ссылка не открылась: " + ex.Message); }
        });
    }
}
