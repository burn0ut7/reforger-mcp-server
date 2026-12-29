using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace ReforgerMcp;

// Qt owns the project and world names. Only change the Windows caption when Qt shows
// the window or rewrites it. The role travels with the HWND, including across MCP restarts.
internal static class WorkbenchTitles
{
    private const string RoleKey = "ReforgerMcp.WorkbenchRole";
    private const int Main = 1, World = 2;

    internal static string Validate(string title)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Any(c => char.IsControl(c) || c == '*' ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            throw new ArgumentException("Use a short task title without control characters or *.");
        var words = title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        title = string.Join(' ', words);
        if (words.Length > 4 || title.Length > 40)
            throw new ArgumentException("Use at most four words and 40 characters for the task title.");
        return title;
    }

    internal static string FromName(string name) => string.Join(' ', name.Split('-', StringSplitOptions.RemoveEmptyEntries)
        .Take(4).Select(word => char.ToUpperInvariant(word[0]) + word[1..]));

    private static int NativeRole(string title) =>
        title == "Enfusion Workbench" || title.StartsWith("Enfusion Workbench - ", StringComparison.Ordinal) ? Main :
        title == "World Editor" || title.StartsWith("World Editor - ", StringComparison.Ordinal) ? World : 0;

    private static int Role(nint window, string title)
    {
        var role = (int)GetProp(window, RoleKey);
        return role == 0 ? NativeRole(title) : role;
    }

    internal static bool IsWorld(nint window, string title) => Role(window, title) == World;
    internal static bool IsMain(nint window, string title) => Role(window, title) == Main;

    internal static string Caption(string task, bool world, string previous) =>
        task + (world ? " · World" : "") + (previous.TrimEnd().EndsWith('*') ? " *" : "");

    private static string Read(nint window, int limit = 4096)
    {
        var text = new StringBuilder(limit);
        CaptureNative.GetWindowText(window, text, text.Capacity);
        return text.ToString();
    }

    // Never wait for an editor on the shared window-event thread.
    internal static void Changed(nint window, Configuration configuration, WorkbenchInstances instances, ILogger logger)
    {
        if (configuration.Workbench is not { } config || window == 0 || GetAncestor(window, 2) != window ||
            !CaptureNative.IsWindowVisible(window) || Role(window, Read(window, 64)) == 0) return;
        CaptureNative.GetWindowThreadProcessId(window, out var pid);
        _ = Task.Run(() =>
        {
            try
            {
                using var process = Process.GetProcessById((int)pid);
                var instance = instances.Managed(process.Id, process.StartTime.ToUniversalTime().Ticks);
                if (instance is null || !string.Equals(process.MainModule?.FileName, config.Executable, StringComparison.OrdinalIgnoreCase)) return;
                if (Update(window, instance) == false)
                    logger.LogWarning("Could not verify Workbench caption for {Instance}.", instance.Name);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
            { logger.LogDebug(ex, "Workbench closed or became unavailable during a title change."); }
        });
    }

    internal static object Apply(ManagedInstance instance)
    {
        var captions = new List<string>();
        var failed = false;
        CaptureNative.EnumWindowsCallback visit = (window, _) =>
        {
            CaptureNative.GetWindowThreadProcessId(window, out var pid);
            if (pid != instance.ProcessId) return true;
            var changed = Update(window, instance);
            if (changed == true) captions.Add(Read(window));
            if (changed == false) failed = true;
            return true;
        };
        if (!CaptureNative.EnumWindows(visit, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return new { instance.ProcessId, title = instance.Caption, captions,
            state = failed ? "unverified" : captions.Count == 0 ? "no_visible_editor" : "applied" };
    }

    // A timed WM_SETTEXT changes the taskbar and frame without editing the .gproj, Qt's
    // document path, or the editor's dirty state. Never send it to dialogs or child controls.
    private static bool? Update(nint window, ManagedInstance instance)
    {
        lock (instance)
        {
            CaptureNative.GetWindowThreadProcessId(window, out var pid);
            if (pid != instance.ProcessId || !CaptureNative.IsWindowVisible(window) || GetAncestor(window, 2) != window) return null;
            var cls = new StringBuilder(128);
            GetClassName(window, cls, cls.Capacity);
            if (!cls.ToString().StartsWith("Qt", StringComparison.Ordinal)) return null;
            var current = Read(window);
            var role = Role(window, current);
            if (role is not (Main or World)) return null;
            var next = Caption(instance.Caption, role == World, current);
            if (GetProp(window, RoleKey) == 0 && !SetProp(window, RoleKey, role)) return false;
            if (current == next) return true;
            const uint setText = 0x000C, abortIfHung = 2, errorOnExit = 32;
            return SendMessageTimeout(window, setText, 0, next, abortIfHung | errorOnExit, 500, out _) != 0 && Read(window) == next;
        }
    }

    [DllImport("user32")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int size);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint window, string key);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint window, string key, nint value);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint SendMessageTimeout(nint window, uint message, nint w, string text, uint flags, uint timeout, out nint result);
}
