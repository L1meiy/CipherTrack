using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CipherTrack.Desktop;

/// <summary>
/// Страховка от зависаний. WebView2 — это несколько отдельных процессов, и если один из них замирает (например, видеокарту и память
/// заняла игра), страница перестаёт отвечать, а закрытие окна ждёт этот процесс вечно. Сторож работает в своём потоке, поэтому не
/// замирает вместе с окном: снимает зависший процесс (окно после этого восстанавливается само) и не даёт программе остаться в памяти.
/// </summary>
internal sealed class HangGuard
{
    /// <summary>Сколько проверок подряд процесс браузера может молчать. Одна занимает до 3 секунд.</summary>
    private const int BrowserMisses = 5;
    /// <summary>Сколько проверок подряд может молчать само окно: сначала снимаем браузер, которого оно, скорее всего, ждёт, потом перезапускаемся.</summary>
    private const int WindowMisses = 15, WindowGone = 40;
    private const int CloseSeconds = 6;

    private readonly Form _form;
    private readonly IntPtr _window;
    private volatile int _browser;
    private volatile bool _closing;
    private int _asked;

    /// <summary>Создаётся в потоке окна, когда у окна уже есть handle.</summary>
    public HangGuard(Form form)
    {
        _form = form;
        _window = form.Handle;
        new Thread(Loop) { IsBackground = true, Name = "HangGuard" }.Start();
    }

    /// <summary>За каким процессом браузера следить. 0 — пока ни за каким.</summary>
    public void Watch(uint browserPid) => _browser = (int)browserPid;

    /// <summary>Окно закрывают: если за несколько секунд программа не завершится сама, сторож завершит её.</summary>
    public void Closing() => _closing = true;

    private void Loop()
    {
        int browser = 0, window = 0, closing = 0;
        while (true)
        {
            Thread.Sleep(1000);
            if (_closing)
            {
                if (++closing < CloseSeconds) continue;
                AppLog.Write("Закрытие зависло — завершаю программу");
                WebViewProcesses.Kill(_browser);
                Process.GetCurrentProcess().Kill();
            }

            window = WindowAnswers() ? 0 : window + 1;
            browser = BrowserAnswers() ? 0 : browser + 1;
            if (browser == BrowserMisses || window == WindowMisses)
            {
                AppLog.Write(browser == BrowserMisses ? "Процесс браузера не отвечает — перезапускаю его" : "Окно не отвечает — перезапускаю браузер");
                WebViewProcesses.Kill(_browser);
                browser = 0;
            }
            if (window == WindowGone)
            {
                AppLog.Write("Окно так и не ответило — перезапускаю программу");
                Restart();
            }
        }
    }

    /// <summary>Поток окна выполнил прошлую просьбу? Окна с вопросами и выбором адреса ему не мешают: просьбы выполняются и при них.</summary>
    private bool WindowAnswers()
    {
        if (Interlocked.CompareExchange(ref _asked, 1, 0) != 0) return false;
        try { _form.BeginInvoke(() => Volatile.Write(ref _asked, 0)); }
        catch (InvalidOperationException) { _asked = 0; } // окно уже закрыто
        return true;
    }

    private bool BrowserAnswers()
    {
        var pid = _browser;
        if (pid == 0) return true;
        var child = IntPtr.Zero;
        Native.EnumChildWindows(_window, (h, _) =>
        {
            Native.GetWindowThreadProcessId(h, out var owner);
            if (owner == pid) child = h;
            return child == IntPtr.Zero;
        }, IntPtr.Zero);
        return child == IntPtr.Zero || Native.SendMessageTimeoutW(child, 0, IntPtr.Zero, IntPtr.Zero, 0, 2000, out _) != IntPtr.Zero || !Native.IsWindow(child);
    }

    private static void Restart()
    {
        var again = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        foreach (var arg in Environment.GetCommandLineArgs().Skip(1)) again.ArgumentList.Add(arg);
        try { Process.Start(again); }
        catch (Win32Exception ex) { AppLog.Write("Не удалось запустить заново: " + ex.Message); }
        Process.GetCurrentProcess().Kill();
    }
}

/// <summary>Процессы WebView2 этой программы.</summary>
internal static class WebViewProcesses
{
    /// <summary>Снимает процесс вместе с дочерними. Номер мог достаться чужой программе, поэтому сначала сверяем имя.</summary>
    public static void Kill(int pid)
    {
        if (pid == 0) return;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.ProcessName.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase)) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or AggregateException)
        {
            // Процесс уже завершился.
        }
    }

    /// <summary>
    /// Главные процессы браузера с нашей папкой данных, запущенные раньше этой программы. Если один из них завис, новое окно
    /// подключается к нему же и остаётся пустым.
    /// </summary>
    public static List<int> Older(string dataFolder)
    {
        using var me = Process.GetCurrentProcess();
        var found = new List<int>();
        foreach (var process in Process.GetProcessesByName("msedgewebview2"))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != me.SessionId || process.StartTime >= me.StartTime) continue;
                    var command = CommandLine(process);
                    if (!command.Contains("--type=", StringComparison.Ordinal) && command.Contains(dataFolder + "\\", StringComparison.OrdinalIgnoreCase)) found.Add(process.Id);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // Завершился, пока смотрели, или принадлежит другому пользователю.
                }
            }
        }
        return found;
    }

    private static string CommandLine(Process process)
    {
        const int commandLineInformation = 60;
        var size = 0;
        _ = Native.NtQueryInformationProcess(process.Handle, commandLineInformation, IntPtr.Zero, 0, out size);
        if (size <= 0) return "";
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (Native.NtQueryInformationProcess(process.Handle, commandLineInformation, buffer, size, out _) != 0) return "";
            // UNICODE_STRING: длина в байтах, затем адрес текста.
            return Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, IntPtr.Size), (ushort)Marshal.ReadInt16(buffer) / 2) ?? "";
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}

/// <summary>Короткий журнал сбоев рядом с данными программы: app.log. Адресов страниц, имён и сообщений в нём нет.</summary>
internal static class AppLog
{
    private static readonly object Gate = new();
    private static readonly string FilePath = Path.Combine(Path.GetDirectoryName(AppSettings.WebViewDataFolder)!, "app.log");

    public static void Write(string text)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                if (new FileInfo(FilePath) is { Exists: true, Length: > 200_000 }) File.Move(FilePath, FilePath + ".old", true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}", Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Журнал не должен мешать работе.
            }
        }
    }
}

internal static class Native
{
    public delegate bool EnumProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr data);
    [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool EnableWindow(IntPtr window, bool enable);
    [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public int Size; public uint Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);

    /// <summary>Сколько времени никто не трогал мышь и клавиатуру — во всех программах сразу.</summary>
    public static uint IdleMilliseconds()
    {
        var info = new LastInput { Size = Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? (uint)Environment.TickCount - info.Time : 0;
    }

    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);

    /// <summary>На экране блокировка или запрос прав администратора: это отдельный рабочий стол Windows, обычным программам он недоступен.</summary>
    public static bool ScreenLocked()
    {
        const uint switchDesktop = 0x0100;
        var desktop = OpenInputDesktop(0, false, switchDesktop);
        if (desktop == IntPtr.Zero) return true;
        CloseDesktop(desktop);
        return false;
    }

    [DllImport("ntdll.dll")] public static extern int NtQueryInformationProcess(IntPtr process, int kind, IntPtr data, int size, out int needed);
}
