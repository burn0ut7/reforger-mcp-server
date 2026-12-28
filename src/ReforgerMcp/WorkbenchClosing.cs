using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

// When an editor was last used. A call that is still running counts as use until it returns.
internal sealed class WorkbenchUse
{
    private readonly object gate = new();
    private DateTime last = DateTime.UtcNow, keptUntil;
    private int running;
    internal string? Kept { get; set; } // Why an unused editor is still open.

    internal void Touch() { lock (gate) { last = DateTime.UtcNow; Kept = null; } }
    internal void Begin() { lock (gate) { running++; last = DateTime.UtcNow; Kept = null; } }
    internal void End() { lock (gate) { running--; last = DateTime.UtcNow; } }
    internal void Seen(DateTime use) { lock (gate) if (use > last) { last = use; Kept = null; } }
    internal DateTime Keep(TimeSpan time) { lock (gate) return keptUntil = DateTime.UtcNow + time; }
    internal (DateTime Last, DateTime KeptUntil) Read() { lock (gate) return (running > 0 ? DateTime.UtcNow : last, keptUntil); }

    // Log lines show a test that runs on its own. Alone they count for three hours, because a forgotten server logs forever.
    private static readonly TimeSpan LogsCount = TimeSpan.FromHours(3);
    internal static TimeSpan Idle(DateTime now, DateTime lastUse, DateTime keptUntil, DateTime files, DateTime logs)
    {
        if (keptUntil > now) return TimeSpan.Zero;
        var used = files > lastUse ? files : lastUse;
        if (logs > used && now - used < LogsCount) used = logs;
        return now > used ? now - used : TimeSpan.Zero;
    }
}

// Closes named editors, which chats opened. An editor without a name is the user's and is never closed.
// It is closed as by its own X button, so Workbench itself decides whether something is unsaved.
public sealed class WorkbenchClosing(Configuration configuration, WorkbenchInstances instances, ILogger<WorkbenchClosing> logger) : BackgroundService
{
    private const uint CloseMessage = 0x10;
    private static readonly TimeSpan Check = TimeSpan.FromSeconds(60), ExitWait = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim gate = new(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (configuration.Workbench is not { IdleCloseMinutes: > 0 } workbench) return;
        var limit = TimeSpan.FromMinutes(workbench.IdleCloseMinutes);
        while (true)
        {
            await Task.Delay(Check, stoppingToken);
            try
            {
                foreach (var context in instances.Live().Where(c => c.Managed is not null))
                {
                    if (UserIsIn(context.ProcessId)) context.Use.Touch();
                    if (Idle(context, limit) < limit) continue;
                    var minutes = (int)Idle(context, limit).TotalMinutes;
                    var state = await Close(context, false, $"was closed after {minutes} minutes without use", stoppingToken);
                    logger.LogInformation("Workbench instance {Name} unused for {Minutes} minutes: {State}", context.Managed!.Name, minutes, state);
                    if (state == "closed") continue;
                    context.Use.Touch(); // Tried again after another full period.
                    context.Use.Kept = state;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Unused Workbench check failed: {Reason}", ex.Message); }
        }
    }

    // Folders and logs are read only for an editor whose calls alone are old enough.
    private TimeSpan Idle(WorkbenchContext context, TimeSpan limit)
    {
        var (last, kept) = context.Use.Read();
        var now = DateTime.UtcNow;
        var idle = WorkbenchUse.Idle(now, last, kept, default, default);
        if (idle < limit) return idle;
        var files = NewestFile(WorkFolders(configuration.Workbench!, context.Managed!.ProjectPath), now - limit);
        context.Use.Seen(files); // Saves reading the folders again until another period has passed.
        return WorkbenchUse.Idle(now, last, kept, files, NewestLog(context.Managed));
    }

    // The project, the copies beside it, and the addons it depends on: a chat that writes there comes back to test.
    internal static string[] WorkFolders(WorkbenchConfiguration workbench, string projectPath)
    {
        var project = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        var search = Workbench.AddonSearch(workbench, projectPath);
        var folders = new List<string> { project };
        if (search.Length > workbench.AddonDirectories.Length) folders.Add(Path.GetDirectoryName(project)!);
        try
        {
            var needed = ProjectFile.Read(projectPath).Dependencies.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in workbench.AddonDirectories.Where(Directory.Exists).SelectMany(Directory.GetDirectories).SelectMany(d => Directory.GetFiles(d, "*.gproj")))
                try { if (needed.Contains(ProjectFile.Read(file).Guid)) folders.Add(Path.GetDirectoryName(file)!); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException) { }
        return [.. folders.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    // The first file newer than since is enough.
    internal static DateTime NewestFile(string[] folders, DateTime since)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var folder in folders.Where(Directory.Exists))
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", options))
                if (file.LastWriteTimeUtc > since && file.LastWriteTimeUtc <= DateTime.UtcNow) return file.LastWriteTimeUtc;
        return default;
    }

    private static DateTime NewestLog(ManagedInstance instance) => !Directory.Exists(instance.Directory) ? default :
        Directory.GetDirectories(instance.Directory).Prepend(instance.Directory).Select(d => Path.Combine(d, "logs")).Where(Directory.Exists)
            .SelectMany(d => new DirectoryInfo(d).EnumerateFiles("console.log", SearchOption.AllDirectories)).Select(f => f.LastWriteTimeUtc).DefaultIfEmpty().Max();

    private static bool UserIsIn(int processId)
    {
        CaptureNative.GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        var input = new LastInput { Size = 8 };
        return id == processId && GetLastInputInfo(ref input) && unchecked((uint)Environment.TickCount - input.Time) < 60_000;
    }

    // closed, unsaved, blocked (another dialog is open) or closing (still running after the wait).
    internal async Task<string> Close(WorkbenchContext context, bool discard, string reason, CancellationToken ct)
    {
        var instance = context.Managed ?? throw new InvalidOperationException("This editor was not opened by a chat. Only the user closes it.");
        await gate.WaitAsync(ct);
        try
        {
            using var process = WorkbenchSession.SelectProcess(context.Configuration);
            var windows = Windows(process.Id);
            // Workbench marks unsaved work with * in the title.
            if (!discard && windows.Any(w => w.Title.EndsWith('*'))) return "unsaved";
            if (windows.FirstOrDefault(w => w.Title.StartsWith("Enfusion Workbench", StringComparison.Ordinal)) is not { Handle: not 0 } main) return "blocked";
            if (!IsWindowEnabled(main.Handle)) return "blocked";
            instances.Closed(context, reason);
            PostMessage(main.Handle, CloseMessage, 0, 0);
            var state = "closing";
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < ExitWait)
            {
                using var wait = new CancellationTokenSource(250);
                try { await process.WaitForExitAsync(wait.Token); } catch (OperationCanceledException) { }
                if (process.HasExited) { state = "closed"; break; }
                if (state == "closing" && await Task.Run(() => AnswerSaveDialog(process.Id, discard ? "None" : null, discard ? "No" : "Cancel"), ct) && !discard)
                {
                    instances.Closed(context, null);
                    return "unsaved";
                }
            }
            if (state != "closed")
            {
                instances.Closed(context, null);
                return IsWindowEnabled(main.Handle) ? "closing" : "blocked";
            }
            foreach (var game in GameProcesses.Observe().Where(g => g.Instance == instance.Name && g.StartedUtc > new DateTime(context.Started, DateTimeKind.Utc)))
                try { using var started = Process.GetProcessById(game.ProcessId); if (started.StartTime.ToUniversalTime() == game.StartedUtc) started.Kill(); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
            return state;
        }
        finally { gate.Release(); }
    }

    private static bool AnswerSaveDialog(int processId, string? first, string answer)
    {
        try
        {
            var dialog = WorkbenchSession.Windows(processId).FirstOrDefault(w => w.Current.AutomationId.EndsWith("SaveChangesDialog", StringComparison.Ordinal));
            if (dialog is null) return false;
            return (first is null || WorkbenchSession.Press(dialog, first)) && WorkbenchSession.Press(dialog, answer);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException) { return false; } // Closed or still opening.
    }

    private static (nint Handle, string Title)[] Windows(int processId)
    {
        var result = new List<(nint, string)>();
        CaptureNative.EnumWindowsCallback callback = (window, _) =>
        {
            CaptureNative.GetWindowThreadProcessId(window, out var id);
            if (id != processId || !CaptureNative.IsWindowVisible(window)) return true;
            var title = new System.Text.StringBuilder(1024);
            CaptureNative.GetWindowText(window, title, title.Capacity);
            result.Add((window, title.ToString()));
            return true;
        };
        CaptureNative.EnumWindows(callback, 0);
        return [.. result];
    }

    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32")] private static extern bool PostMessage(nint window, uint message, nint w, nint l);
}

[McpServerToolType]
public sealed class WorkbenchClosingTools(WorkbenchInstances instances, WorkbenchClosing closing)
{
    [McpServerTool(Name = "workbench_close", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("End the use of your own named editor. close: when no more tests are planned, closes it with the servers and clients it started; returns unsaved, and stays open, if something is not saved. discard: the same but drops unsaved changes. keep: stays open for hours although nothing uses it. Between tests call nothing: an editor stays open while its chat makes calls or changes files of its addon.")]
    public async Task<object> Close(int processId, string action = "close", [Description("For keep: 1-24.")] int hours = 4, CancellationToken cancellationToken = default)
    {
        try
        {
            if (action is not ("close" or "discard" or "keep")) throw new ArgumentException("action must be close, discard or keep.");
            var context = instances.Resolve(processId);
            if (context.Managed is not { } instance) throw new InvalidOperationException("This editor was not opened by a chat. Only the user closes it.");
            if (action == "keep")
            {
                if (hours is < 1 or > 24) throw new ArgumentException("hours must be 1-24.");
                return new { state = "kept_open", processId, until = context.Use.Keep(TimeSpan.FromHours(hours)).ToString("u") };
            }
            var state = await closing.Close(context, action == "discard", "was closed by workbench_close", cancellationToken);
            return new { state, processId, instance = instance.Name, next = state switch
            {
                "closed" => null,
                "unsaved" => "Still open. Save with workbench_save_world or workbench_save_prefab_definition and close again, or use discard if the changes are not needed.",
                "blocked" => "Still open: a dialog or loading blocks it. See workbench_windows.",
                _ => "Still closing. Check workbench_status before anything else."
            } };
        }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException)) { throw new McpException(ex.Message); }
    }
}
