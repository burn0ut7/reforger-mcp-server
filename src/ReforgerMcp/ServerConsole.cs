using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ReforgerMcp;

// Hides the console window of a dedicated server that Workbench started without the CREATE_NO_WINDOW hook of
// NativeWorkbench.Focus.cs, such as an editor the user opened. The server writes the same text to its console.log.
// With Windows Terminal the window belongs to the terminal, so it is known only by its title, the server's path.
// A server that the user started by hand keeps its window. All calls come from the thread of GameWindows.
internal sealed class ServerConsole
{
    private const string Server = "ArmaReforgerServerDiag";
    private const int ShowWithoutFocus = 8;
    private const uint CloseMessage = 0x10;
    private static readonly TimeSpan TitleWait = TimeSpan.FromSeconds(2), Recent = TimeSpan.FromSeconds(5);
    private readonly HashSet<nint> hidden = [], other = [];
    private readonly Dictionary<nint, long> waiting = [];

    // Terminals that are open when this starts are the user's unless they show a server.
    internal void Existing(nint window)
    {
        if (!IsConsole(window)) return;
        Changed(window, false);
        if (!hidden.Contains(window)) other.Add(window);
    }

    internal void Changed(nint window, bool shown)
    {
        if (other.Contains(window) || !IsConsole(window)) return;
        var named = IsServerTitle(Text(window, CaptureNative.GetWindowText));
        if (waiting.ContainsKey(window))
        {
            if (!named) return;
            waiting.Remove(window);
            hidden.Add(window);
        }
        else if (!CaptureNative.IsWindowVisible(window)) return;
        else if (hidden.Contains(window) || named && StartedByWorkbench(null))
        {
            GameWindows.Hide(window);
            hidden.Add(window);
        }
        else if (shown && !named && StartedByWorkbench(Recent)) // The title comes a moment later.
        {
            GameWindows.Hide(window);
            waiting[window] = Stopwatch.GetTimestamp();
        }
    }

    internal void Tick()
    {
        foreach (var (window, since) in waiting.ToArray())
            if (Stopwatch.GetElapsedTime(since) > TitleWait)
            {
                waiting.Remove(window); // Some other program's terminal.
                other.Add(window);
                ShowWindow(window, ShowWithoutFocus);
            }
        hidden.RemoveWhere(w => !IsWindow(w));
        other.RemoveWhere(w => !IsWindow(w));
        // Windows Terminal keeps the window of a program that was ended from outside.
        if (hidden.Count > 0 && Process.GetProcessesByName(Server) is { Length: 0 })
            foreach (var window in hidden) PostMessage(window, CloseMessage, 0, 0);
    }

    internal static bool IsServerTitle(string title) => title.TrimEnd('"', ' ').EndsWith(Server + ".exe", StringComparison.OrdinalIgnoreCase);

    private static bool StartedByWorkbench(TimeSpan? within)
    {
        // Called from a native callback, which an exception must not leave.
        try { return GameProcesses.Observe().Any(g => g.Name.Equals(Server, StringComparison.OrdinalIgnoreCase) && (within is null || DateTime.UtcNow - g.StartedUtc < within) && GameProcesses.FromWorkbench(g) is not null); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static bool IsConsole(nint window) => Text(window, GetClassName) is "CASCADIA_HOSTING_WINDOW_CLASS" or "ConsoleWindowClass";
    private static string Text(nint window, Func<nint, StringBuilder, int, int> read)
    {
        var text = new StringBuilder(512);
        read(window, text, text.Capacity);
        return text.ToString();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int maximum);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint message, nint w, nint l);
}
