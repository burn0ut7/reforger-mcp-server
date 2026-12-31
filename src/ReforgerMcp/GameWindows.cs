using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ReforgerMcp;

// Keeps test games away from the person at the PC. Woken by window events. A game is prepared before it has a window,
// so new process IDs are listed about 60 times a second, which takes 0.04 ms each.
// Error dialogs: a diagnostic build stops behind a modal dialog on every script error, so clients time out and a test
// never ends. EarlyNoThrow turns them off in every server and client; one that opens all the same is closed. In Workbench
// they cannot be turned off beforehand, so the first one of a Play stays hidden and is answered with "Ignore All", which
// lasts until Play stops. The engine has already written the error to console.log when the dialog opens.
// Mouse: a client confines the cursor to its window while it believes it is active, which can be wrong. GameMouse
// keeps new clients behind other windows only until their first manual selection.
internal sealed class GameWindows(Configuration configuration, WorkbenchInstances instances, ILogger<GameWindows> logger) : BackgroundService
{
    internal const string NoThrow = "-nothrow";
    // What the base game's own automated tests pass; without -forceupdate an inactive client stands still.
    internal const string Background = "-window -nofocus -forceupdate";
    private const string ClientClass = "Arma Reforger";
    private const uint ObjectCreated = 0x8000, ObjectShown = 0x8002, ObjectNamed = 0x800C, OutOfContext = 0, SkipOwnProcess = 2, Quit = 0x12, Click = 0xF5, MouseDown = 0x201, MouseUp = 0x202, KeepSizePlaceAndFocus = 0x13;
    private const uint ProcessCheckMilliseconds = 15;

    // Owned by the window listener. Window recreation, a pause menu or a late
    // process preparation pass must never put a handed-off client back into startup.
    internal sealed class ClientLaunch
    {
        internal nint Window { get; set; }
        internal bool Manual { get; private set; }
        private bool seenBehind;
        internal bool Selected(bool foreground, bool clicked)
        {
            if (!foreground) seenBehind = true;
            return !Manual && foreground && (seenBehind || clicked);
        }
        internal void Complete() => Manual = true;
    }

    private readonly Dictionary<int, ClientLaunch> clients = [];
    private const int ClipInset = 10; // The engine confines the cursor to its client area less this margin.
    private const nint Bottom = 1;
    private const int Style = -16, Caption = 0xC00000, Child = 0x40000000, ShowWithoutFocus = 8;
    private const uint HideAtOnce = 0x497; // Hide without size, place, order, activation and without asking the window.
    private const string ScriptException = "Virtual machine exception";
    private static readonly string[] Titles = [ScriptException, "We have Error() Check stated Line!"], StartTitles = ["Missing Addon", "Engine error"];

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var ended = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try { Listen(stoppingToken); }
            catch (Exception ex) { logger.LogWarning(ex, "Game windows are not watched; error dialogs need an answer by hand."); }
            finally { ended.SetResult(); }
        }) { IsBackground = true, Name = "Game windows" };
        thread.Start();
        return ended.Task;
    }

    // A server can show its first dialog 50 ms after it started, too soon to read the program then.
    private void Locate()
    {
        try
        {
            string[] programs = [.. configuration.CaptureExecutables.Values, .. configuration.Workbench is { } workbench ? [TestServer.Executable(workbench)] : Array.Empty<string>()];
            foreach (var program in programs.Where(p => EarlyNoThrow.IsGame(Path.GetFileNameWithoutExtension(p)) && File.Exists(p)))
                if (EarlyNoThrow.Locate(program) is null) logger.LogWarning("{Program} can still open a dialog when it starts: its -nothrow switch was not found.", Path.GetFileName(program));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { logger.LogWarning("Games can still open a dialog when they start: {Reason}", ex.Message); }
    }

    private void Listen(CancellationToken ct)
    {
        Locate();
        WinEvent handler = (_, type, window, objectId, _, _, _) =>
        {
            if (objectId != 0) return;
            if (type is ObjectShown or ObjectNamed) WorkbenchTitles.Changed(window, configuration, instances, logger);
            if (type == ObjectShown) HideLoading(window);
            // In an editor that a chat opened this dialog is never shown, only created and named.
            if (IsEditorException(window)) { if (type == ObjectShown) Hide(window); _ = IgnoreAll(window, ct); return; }
            if (type == ObjectCreated) FreeMouse(window);
            else if (type != ObjectShown) return;
            else if (IsErrorDialog(window)) _ = Answer(window, ct);
            else ClientShown(window, existing: false);
        };
        var hook = SetWinEventHook(ObjectCreated, ObjectShown, 0, handler, 0, 0, OutOfContext | SkipOwnProcess);
        var names = SetWinEventHook(ObjectNamed, ObjectNamed, 0, handler, 0, 0, OutOfContext | SkipOwnProcess);
        if (hook == 0 || names == 0) throw new InvalidOperationException("Window events unavailable.");
        EnumWindows((window, unused) =>
        {
            if (IsEditorException(window)) { if (IsWindowVisible(window)) Hide(window); _ = IgnoreAll(window, ct); }
            else if (IsWindowVisible(window))
            {
                WorkbenchTitles.Changed(window, configuration, instances, logger);
                HideLoading(window);
                if (IsErrorDialog(window)) _ = Answer(window, ct); else ClientShown(window, existing: true);
            }
            return true;
        }, 0);
        // Keep both snapshots on the listener thread instead of allocating a PID array and set every 15 ms.
        var ids = new int[8192];
        var known = new HashSet<int>();
        var current = new HashSet<int>();
        var starting = new Dictionary<int, int>();
        var quiet = new HashSet<int>();
        var checking = false;
        TimerCallback prepare = (_, _, _, _) =>
        {
            if (checking) return; // A nested message loop must not reuse a snapshot in progress.
            checking = true;
            try
            {
                if (!EnumProcesses(ids, ids.Length * sizeof(int), out var bytes)) return; // Keep the last good snapshot.
                current.Clear();
                foreach (var id in ids.AsSpan(0, bytes / sizeof(int)))
                    if (current.Add(id) && !known.Contains(id) && IsGame(id)) starting[id] = 0;
                (known, current) = (current, known);
                if (clients.Count > 0)
                {
                    var foreground = NativeWorkbench.N.GetForegroundWindow();
                    foreach (var (id, launch) in clients)
                    {
                        if (!known.Contains(id)) { clients.Remove(id); continue; }
                        if (launch.Manual) continue;
                        var active = foreground == launch.Window;
                        if (launch.Selected(active, active && MouseDownNow())) HandOff(id, launch);
                    }
                }
                foreach (var (id, attempts) in starting.ToArray())
                    if (!known.Contains(id) || attempts > 300 || Prepare(id, quiet)) { starting.Remove(id); quiet.Remove(id); }
                    else starting[id] = attempts + 1;
            }
            finally { checking = false; }
        };
        var timer = SetTimer(0, 0, ProcessCheckMilliseconds, prepare);
        var thread = GetCurrentThreadId();
        using var stop = ct.Register(() => PostThreadMessage(thread, Quit, 0, 0));
        while (!ct.IsCancellationRequested && GetMessage(out var message, 0, 0, 0) > 0) DispatchMessage(ref message);
        KillTimer(0, timer);
        UnhookWinEvent(hook);
        UnhookWinEvent(names);
        GC.KeepAlive(handler);
        GC.KeepAlive(prepare);
    }

    private static bool IsGame(int id)
    {
        try { using var process = Process.GetProcessById(id); return EarlyNoThrow.IsGame(process.ProcessName); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
    }

    // False while Windows is still loading the client; then it is tried again.
    private bool Prepare(int id, HashSet<int> quiet)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            var arguments = MultiplayerProcess.Arguments(process.Handle).Item1;
            if (arguments.Length == 0) return false;
            // First and on its own: it works before Windows has loaded the program's libraries.
            if (!quiet.Contains(id) && EarlyNoThrow.Set(process)) quiet.Add(id);
            return quiet.Contains(id) && (!GameMouse.Applies(process.ProcessName, arguments) ||
                clients.ContainsKey(id) || GameMouse.Update(process, handoff: false) is not null);
        }
        catch (ArgumentException) { return true; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; } // Reported when its window opens.
    }

    private void FreeMouse(nint window)
    {
        try
        {
            using var process = BackgroundClient(window);
            // Release stale confinement once when attaching to an already running client.
            if (process is not null && !clients.ContainsKey(process.Id) && GameMouse.Update(process, handoff: false) > 0 && GetClipCursor(out var clip) && ConfinedTo(clip, window)) ClipCursor(0);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { logger.LogWarning(ex, "A test client can still take the mouse."); }
    }

    // At once, also while the program is busy: ShowWindowAsync and style changes wait until it answers.
    internal static void Hide(nint window) => Task.Run(() => SetWindowPos(window, Bottom, 0, 0, 0, 0, HideAtOnce));

    // Splash, progress and notice windows of an editor without the hook of NativeWorkbench.Focus.cs, such as one that an
    // earlier server version opened. In an editor of the user only the splash screen.
    private static void HideLoading(nint window)
    {
        var type = Text(window, GetClassName);
        var tool = type.Contains("QWindowToolSave", StringComparison.Ordinal);
        if (!type.StartsWith("Qt", StringComparison.Ordinal) || !tool && !type.Contains("QWindowIcon", StringComparison.Ordinal)) return;
        var title = Text(window, CaptureNative.GetWindowText);
        if (title is not ("Arma Reforger Workbench" or "Form")) return;
        var style = GetWindowLong(window, Style);
        if ((style & Child) != 0) return;
        var caption = (style & Caption) == Caption;
        if (caption && !tool && title != "Form") return; // A message box, or the companion of the progress form, which is outside the screen.
        CaptureNative.GetWindowThreadProcessId(window, out var id);
        try
        {
            using var process = Process.GetProcessById((int)id);
            if (process.ProcessName != "ArmaReforgerWorkbenchSteamDiag") return;
            if (!NativeWorkbench.IsNamedInstance(process) && (caption || HasMainWindow(id))) return;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return; }
        Hide(window);
    }

    // Once it is open, windows without a caption are menus and tips.
    private static bool HasMainWindow(uint id)
    {
        var found = false;
        EnumWindows((window, unused) =>
        {
            CaptureNative.GetWindowThreadProcessId(window, out var owner);
            return !(found = owner == id && IsWindowVisible(window) && WorkbenchTitles.IsMain(window, Text(window, CaptureNative.GetWindowText)));
        }, 0);
        return found;
    }

    // Workbench draws this one itself, with buttons that only accessibility can press.
    private static bool IsEditorException(nint window)
    {
        if (!Text(window, GetClassName).StartsWith("Qt", StringComparison.Ordinal) || Text(window, CaptureNative.GetWindowText) != ScriptException) return false;
        CaptureNative.GetWindowThreadProcessId(window, out var id);
        try { using var process = Process.GetProcessById((int)id); return process.ProcessName == "ArmaReforgerWorkbenchSteamDiag"; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, bool> answering = new();

    private async Task IgnoreAll(nint window, CancellationToken ct)
    {
        if (!answering.TryAdd(window, true)) return;
        try
        {
            var pressed = false;
            for (var attempt = 0; attempt < 100; attempt++)
            {
                await Task.Delay(attempt == 0 ? 1 : attempt < 20 ? 10 : 100, ct); // The buttons can come after the window.
                if (!IsWindow(window)) return;
                try { if (ClickButton(window, "Ignore All")) { pressed = true; await Task.Delay(100, ct); } }
                catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException) { }
            }
            ShowWindowAsync(window, ShowWithoutFocus); // Someone has to answer it.
            logger.LogWarning("A script exception dialog of Workbench did not close{Pressed}.", pressed ? " although its button was pressed" : "");
        }
        catch (OperationCanceledException) { }
        finally { answering.TryRemove(window, out _); }
    }

    // By messages to the window: the mouse stays where it is, and accessibility needs 2 seconds for the same click.
    private static bool ClickButton(nint window, string name)
    {
        var button = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button), new PropertyCondition(AutomationElement.NameProperty, name)));
        if (button is null || button.Current.BoundingRectangle is { IsEmpty: true } or { Width: < 1 }) return false;
        var area = button.Current.BoundingRectangle;
        var point = new Point { X = (int)(area.X + area.Width / 2), Y = (int)(area.Y + area.Height / 2) };
        ScreenToClient(window, ref point);
        var place = point.Y << 16 | point.X & 0xffff;
        PostMessage(window, MouseDown, 1, place);
        PostMessage(window, MouseUp, 0, place);
        return true;
    }

    private void ClientShown(nint window, bool existing)
    {
        try
        {
            using var process = BackgroundClient(window);
            if (process is null) return;
            var first = !clients.TryGetValue(process.Id, out var state);
            var launch = clients[process.Id] = state ?? new ClientLaunch();
            if (launch.Manual) return;
            launch.Window = window;

            // An MCP restart is not a new client launch. Never push already open windows
            // behind other applications or reapply capture suppression to them.
            var foreground = NativeWorkbench.N.GetForegroundWindow() == window;
            if (existing || launch.Selected(foreground, foreground && MouseDownNow()))
                HandOff(process.Id, launch);
            else if (first)
            {
                GameMouse.Update(process, handoff: false);
                SetWindowPos(window, Bottom, 0, 0, 0, 0, KeepSizePlaceAndFocus);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { logger.LogWarning(ex, "Could not restore the diagnostic client's native mouse handling."); }
    }

    private static bool MouseDownNow() => GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0;

    private void HandOff(int id, ClientLaunch launch)
    {
        try
        {
            using var process = BackgroundClient(launch.Window);
            if (process?.Id == id && GameMouse.Update(process, handoff: true) is not null) launch.Complete();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Could not restore native mouse control in client {ProcessId}.", id);
            launch.Window = 0; // Retry on the next show, not every timer tick.
        }
    }

    private static bool ConfinedTo(Rectangle clip, nint window)
    {
        if (!GetClientRect(window, out var area)) return false;
        var corner = default(Point);
        ClientToScreen(window, ref corner);
        // The corners are rounded when Windows scales the display.
        bool Near(int a, int b) => Math.Abs(a - b) <= ClipInset + 2;
        return Near(clip.Left, corner.X) && Near(clip.Top, corner.Y) && Near(clip.Right, corner.X + area.Right) && Near(clip.Bottom, corner.Y + area.Bottom);
    }

    private static bool IsErrorDialog(nint window)
    {
        if (Text(window, GetClassName) != "#32770") return false;
        var title = Text(window, CaptureNative.GetWindowText);
        var start = StartTitles.Contains(title, StringComparer.OrdinalIgnoreCase);
        if (!start && !Titles.Contains(title, StringComparer.OrdinalIgnoreCase)) return false;
        CaptureNative.GetWindowThreadProcessId(window, out var id);
        try { using var process = Process.GetProcessById((int)id); return EarlyNoThrow.IsGame(process.ProcessName) || process.ProcessName.Equals("ArmaReforgerWorkbenchSteamDiag", StringComparison.OrdinalIgnoreCase) && (!start || NativeWorkbench.IsNamedInstance(process)); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static Process? BackgroundClient(nint window)
    {
        if (Text(window, GetClassName) != ClientClass) return null;
        CaptureNative.GetWindowThreadProcessId(window, out var id);
        Process? process = null;
        try
        {
            process = Process.GetProcessById((int)id);
            // The name first: the normal game must not even be opened.
            if (process.ProcessName.Equals(GameMouse.Executable, StringComparison.OrdinalIgnoreCase) && GameMouse.Applies(process.ProcessName, MultiplayerProcess.Arguments(process.Handle).Item1)) return process;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process?.Dispose();
        return null;
    }

    private async Task Answer(nint window, CancellationToken ct)
    {
        try
        {
            Hide(window);
            CaptureNative.GetWindowThreadProcessId(window, out var id);
            try { using var process = Process.GetProcessById((int)id); if (EarlyNoThrow.IsGame(process.ProcessName)) EarlyNoThrow.Set(process); } // The last one.
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            // The dialog can be shown before its message loop accepts input.
            for (var attempt = 0; attempt < 20; attempt++)
            {
                if (!IsErrorDialog(window)) return;
                var button = CloseButton(window);
                if (button != 0) PostMessage(button, Click, 0, 0);
                await Task.Delay(100, ct);
            }
            logger.LogWarning("A game error dialog did not close.");
        }
        catch (OperationCanceledException) { }
    }

    private static nint CloseButton(nint window)
    {
        foreach (var name in (string[])["Ignore", "OK"])
            for (nint child = 0; (child = FindWindowEx(window, child, "Button", null)) != 0;)
                if (Text(child, CaptureNative.GetWindowText).Replace("&", "") == name) return child;
        return 0;
    }

    private static string Text(nint window, Func<nint, StringBuilder, int, int> read)
    {
        var text = new StringBuilder(128);
        read(window, text, text.Capacity);
        return text.ToString();
    }

    private delegate void WinEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential)] private struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; }
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEvent handler, uint process, uint thread, uint flags);
    private delegate void TimerCallback(nint window, uint message, nuint id, uint time);
    [DllImport("user32.dll")] private static extern nint SetTimer(nint window, nint id, uint milliseconds, TimerCallback callback);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint window, nint id);
    [DllImport("kernel32.dll", EntryPoint = "K32EnumProcesses")] private static extern bool EnumProcesses(int[] ids, int size, out int needed);
    private delegate bool WindowCallback(nint window, nint value);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rectangle { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool ClipCursor(nint area);
    [DllImport("user32.dll")] private static extern bool GetClipCursor(out Rectangle area);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rectangle area);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint window, ref Point point);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, nint window, uint first, uint last);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref Message message);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint id, nint w, nint l);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint id, nint w, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string type, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int maximum);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
