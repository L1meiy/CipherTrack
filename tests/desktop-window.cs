// Помощник tests/desktop.cjs: запускает программу на отдельном скрытом рабочем столе Windows, чтобы её окна не мешали человеку,
// и выполняет команды оттуда: одна строка stdin — одна строка JSON в ответ. Запуск: dotnet run --file tests/desktop-window.cs <программа> [аргументы].
#:property PublishAot=false
#:property AllowUnsafeBlocks=true
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

Console.OutputEncoding = Encoding.UTF8;
var desktopName = "CipherTrackTest" + Environment.ProcessId;
var desktop = Win.CreateDesktopW(desktopName, 0, 0, 0, 0x10000000, 0);
if (desktop == 0) { Console.WriteLine("\"нет стола\""); return 1; }
var started = new List<int>();

string? line;
while ((line = Console.ReadLine()) != null)
{
    var c = line.Split(' ', 3);
    // Оконные вызовы работают только из потока этого стола, а у потока консоли уже есть свой.
    var answer = "\"нет ответа\"";
    var thread = new Thread(() =>
    {
        try { answer = Win.SetThreadDesktop(desktop) ? Do(c) : "\"стол не подключён\""; }
        catch (Exception e) { answer = Text(e.Message); }
    }) { IsBackground = true };
    thread.Start();
    thread.Join(20000);
    Console.WriteLine(answer);
}
foreach (var pid in started) try { Process.GetProcessById(pid).Kill(true); } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
return 0;

string Do(string[] c)
{
    var pid = c.Length > 1 ? int.Parse(c[1]) : 0;
    switch (c[0])
    {
        case "start":
        {
            var info = new Win.StartupInfo { desktop = @"WinSta0\" + desktopName };
            info.size = Marshal.SizeOf<Win.StartupInfo>();
            var command = new StringBuilder(string.Join(' ', args.Select(a => '"' + a + '"')));
            if (!Win.CreateProcessW(null, command, 0, 0, false, 0, 0, null, ref info, out var made)) return "0";
            started.Add(made.pid);
            return made.pid.ToString();
        }
        case "windows": return "[" + string.Join(',', Windows().Select(h =>
        {
            Win.GetWindowThreadProcessId(h, out var owner);
            var answers = Win.SendMessageTimeoutW(h, 0, 0, 0, 0, 2000, out _) != 0;
            return $"{{\"window\":{h},\"pid\":{owner},\"form\":{(Form(h) ? "true" : "false")},\"title\":{Text(Title(h))},\"enabled\":{(Win.IsWindowEnabled(h) ? "true" : "false")},\"answers\":{(answers ? "true" : "false")}}}";
        })) + "]";
        // Крестик: то же сообщение, что присылает заголовок окна.
        case "close": return Win.PostMessageW(c.Length > 2 ? nint.Parse(c[2]) : Main(pid), 0x112, 0xF060, 0) ? "true" : "false";
        case "activate": return Input(Main(pid), 0, () => { Win.SetActiveWindow(Main(pid)); });
        case "key":
        {
            // Настоящий путь клавиши: через окно браузера, где стоит курсор. Пример: key 123 ctrl+shift+53
            var form = Main(pid);
            nint page = 0;
            Win.EnumChildWindows(form, (h, _) => { if (Class(h) == "Chrome_WidgetWin_1") page = h; return true; }, 0);
            return Input(form, page, () =>
            {
                Win.SetActiveWindow(form); Win.SetFocus(page); Thread.Sleep(100);
                var keys = c[2].Split('+');
                var state = new byte[256];
                if (keys.Contains("ctrl")) state[0x11] = state[0xA2] = 0x80;
                if (keys.Contains("shift")) state[0x10] = state[0xA0] = 0x80;
                Win.SetKeyboardState(state);
                var key = Convert.ToInt32(keys[^1], 16);
                var code = Win.MapVirtualKeyW((uint)key, 0) << 16; // по скан-коду страница узнаёт, какая это клавиша
                Win.PostMessageW(page, 0x100, key, (nint)(code | 1)); Thread.Sleep(300);
                Win.SetKeyboardState(new byte[256]);
                Win.PostMessageW(page, 0x101, key, unchecked((nint)(int)(0xC0000001 | code)));
            });
        }
        // Замерший процесс: жив, но ничего не делает.
        case "hold": using (var p = Process.GetProcessById(pid)) return Win.NtSuspendProcess(p.Handle) == 0 ? "true" : "false";
        case "holdwindow":
        {
            var thread = Win.OpenThread(2, false, Win.GetWindowThreadProcessId(Main(pid), out _));
            return Win.SuspendThread(thread) >= 0 ? "true" : "false";
        }
        case "alive": try { using var p = Process.GetProcessById(pid); return p.HasExited ? "false" : "true"; } catch (ArgumentException) { return "false"; }
        case "own": started.Add(pid); return "true";
        default: return "\"неизвестная команда\"";
    }
}

string Input(nint form, nint page, Action act)
{
    int me = Win.GetCurrentThreadId(), a = Win.GetWindowThreadProcessId(form, out _), b = page == 0 ? a : Win.GetWindowThreadProcessId(page, out _);
    Win.AttachThreadInput(me, a, true); if (b != a) Win.AttachThreadInput(me, b, true);
    try { act(); }
    finally { if (b != a) Win.AttachThreadInput(me, b, false); Win.AttachThreadInput(me, a, false); }
    return "true";
}
List<nint> Windows() { var all = new List<nint>(); Win.EnumDesktopWindows(desktop, (h, _) => { if (Win.IsWindowVisible(h) && !Class(h).StartsWith("UAC") && !Class(h).StartsWith("Shell_")) all.Add(h); return true; }, 0); return all; }
/// Главное окно программы: первое, у которого внутри страница, но это не звонок.
nint Main(int pid) => Windows().FirstOrDefault(h => { Win.GetWindowThreadProcessId(h, out var owner); return owner == pid && Form(h) && !Title(h).Contains("вонок"); });
bool Form(nint h) => Class(h).StartsWith("WindowsForms");
string Class(nint h) { var s = new StringBuilder(200); Win.GetClassNameW(h, s, 200); return s.ToString(); }
string Title(nint h) { var s = new StringBuilder(300); Win.InternalGetWindowText(h, s, 300); return s.ToString(); }
string Text(string s) => '"' + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace('\n', ' ') + '"';

static class Win
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct StartupInfo { public int size; public string? reserved, desktop, title; public int x, y, w, h, cols, rows, fill, flags; public short show, reserved2; public nint reserved3, input, output, error; }
    [StructLayout(LayoutKind.Sequential)] public struct ProcessInfo { public nint process, thread; public int pid, tid; }
    public delegate bool Each(nint window, nint data);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern nint CreateDesktopW(string name, nint device, nint mode, int flags, uint access, nint security);
    [DllImport("user32")] public static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32")] public static extern bool EnumDesktopWindows(nint desktop, Each each, nint data);
    [DllImport("user32")] public static extern bool EnumChildWindows(nint window, Each each, nint data);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(nint window, StringBuilder text, int size);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int InternalGetWindowText(nint window, StringBuilder text, int size);
    [DllImport("user32")] public static extern int GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] public static extern bool IsWindowEnabled(nint window);
    [DllImport("user32")] public static extern nint SendMessageTimeoutW(nint window, uint message, nint w, nint l, uint flags, uint timeout, out nint result);
    [DllImport("user32")] public static extern bool PostMessageW(nint window, uint message, nint w, nint l);
    [DllImport("user32")] public static extern bool AttachThreadInput(int from, int to, bool attach);
    [DllImport("user32")] public static extern nint SetActiveWindow(nint window);
    [DllImport("user32")] public static extern nint SetFocus(nint window);
    [DllImport("user32")] public static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32")] public static extern uint MapVirtualKeyW(uint key, uint kind);
    [DllImport("kernel32")] public static extern int GetCurrentThreadId();
    [DllImport("kernel32")] public static extern nint OpenThread(int access, bool inherit, int tid);
    [DllImport("kernel32")] public static extern int SuspendThread(nint thread);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateProcessW(string? app, StringBuilder command, nint a, nint b, bool inherit, uint flags, nint env, string? dir, ref StartupInfo start, out ProcessInfo made);
    [DllImport("ntdll")] public static extern int NtSuspendProcess(nint process);
}
