using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ReforgerMcp;

// A named editor launched with its own profile, settings file, logs and NET API port.
public sealed record ManagedInstance(string Name, int ProcessId, DateTimeOffset ProcessStartedUtc, int Port,
    string ProjectPath, string[] Addons, string Directory, DateTimeOffset LaunchedAt, int GamePort = 0)
{
    [JsonInclude] public string? Title { get; internal set; }
    [JsonIgnore] public string Caption => Title ?? WorkbenchTitles.FromName(Name);
    [JsonIgnore] public string LogSource => WorkbenchInstances.LogSourcePrefix + Name;
    // Workbench appends "profile" and "logs" to the directory given to -profile.
    [JsonIgnore] public string LogDirectory => Path.Combine(Directory, "logs");
    [JsonIgnore] public string ProfileDirectory => Path.Combine(Directory, "profile");
    [JsonIgnore] public string SettingsFile => Path.Combine(Directory, "settings.ini");
}

// Everything that acts on one exact editor process. State is never shared between processes,
// so a busy, blocked or exited editor cannot affect clients working in another one.
internal sealed class WorkbenchContext
{
    public int ProcessId { get; }
    public long Started { get; }
    public ManagedInstance? Managed { get; }
    public Configuration Configuration { get; }
    public WorkbenchWindows Windows { get; }
    public WorkbenchSession Session { get; }
    public WorkbenchUse Use { get; } = new();

    public WorkbenchContext(int processId, long started, ManagedInstance? managed, Configuration configuration)
    {
        (ProcessId, Started, Managed, Configuration) = (processId, started, managed, configuration);
        Windows = new(configuration);
        Session = new(configuration, Windows, new ConsoleLogs(configuration)) { Managed = managed };
    }
}

// Owns the process -> context mapping and the durable records of managed launches.
public sealed partial class WorkbenchInstances
{
    internal const string LogSourcePrefix = "instance-", Folder = "workbench-instances";
    internal const string OptionalProcess = "Workbench processId; required when several editors run.";
    private const int PortCount = 100;
    private const int ExitedCapacity = 16;
    private readonly Configuration configuration;
    private readonly object gate = new();
    private readonly List<WorkbenchContext> contexts = [];
    private readonly Dictionary<int, string> closed = [];
    private readonly Dictionary<string, ManagedInstance> managed = new(StringComparer.Ordinal);

    public WorkbenchInstances(Configuration configuration)
    {
        this.configuration = configuration;
        if (configuration.Workbench is null || !Directory.Exists(Root)) return;
        foreach (var directory in Directory.GetDirectories(Root))
        {
            var file = Path.Combine(directory, "instance.json");
            if (!File.Exists(file)) continue;
            try
            {
                var record = JsonSerializer.Deserialize<ManagedInstance>(File.ReadAllText(file), Configuration.Json);
                if (record is not null && record.LogSource == Path.GetFileName(directory))
                    managed[record.Name] = record with { Directory = directory };
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            { Console.Error.WriteLine($"Ignoring unreadable Workbench instance record {file}: {ex.Message}"); }
        }
    }

    private string Root => Path.Combine(configuration.DataDirectory, Folder);

    // IDs name their process so that follow-up calls carrying only an ID reach the right editor.
    internal static string NewId(int processId) => $"p{processId}-{Guid.NewGuid():N}";
    [GeneratedRegex("^p([0-9]{1,10})-[0-9a-f]{32}$")] private static partial Regex IdPattern();

    internal static string ValidateName(string name) => NamePattern().IsMatch(name) ? name
        : throw new ArgumentException("instance must be 1-32 lowercase letters, digits or hyphens, starting with a letter or digit.");
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,31}\\z")] private static partial Regex NamePattern();

    // Runs the launch and records it before any other thread can bind the new process to a context.
    internal ManagedInstance Launch(string name, string projectPath, string[] addons, Func<ManagedInstance, Process> start, string? title = null)
    {
        var workbench = configuration.Workbench ?? throw new InvalidOperationException("Workbench is not configured.");
        if (workbench.ProcessId is not null)
            throw new InvalidOperationException("workbench.processId pins this server to one editor. Remove the pin to launch named instances.");
        ValidateName(name);
        lock (gate)
        {
            var live = managed.Values.Where(IsRunning).ToArray();
            if (live.FirstOrDefault(i => i.Name == name) is { } same)
                throw new InvalidOperationException($"Instance '{name}' is already running (PID {same.ProcessId}, project {same.ProjectPath}). Use that processId only if this chat opened it; otherwise choose another name.");
            if (live.FirstOrDefault(i => i.ProjectPath.Equals(projectPath, StringComparison.OrdinalIgnoreCase)) is { } open)
                throw new InvalidOperationException($"Instance '{open.Name}' (PID {open.ProcessId}) already has this project open. Two editors on one addon overwrite each other's files, so another name does not help.");
            if (configuration.LogDirectories.Keys.Contains(LogSourcePrefix + name, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException($"logDirectories already uses the label '{LogSourcePrefix + name}'. Choose another instance name.");

            var reserved = live.Select(i => i.Port).ToHashSet();
            if (workbench.RuntimePort is { } shared) reserved.Add(shared);
            if (configuration.LocalHttp is { } http) reserved.Add(http.Port);
            foreach (var listener in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()) reserved.Add(listener.Port);
            var port = SelectPort(workbench.InstancePortStart, reserved, "NET API");
            var games = live.Select(i => i.GamePort).Append(GameProcesses.DefaultPort).ToHashSet();
            foreach (var listener in IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners()) games.Add(listener.Port);
            var gamePort = SelectPort(workbench.GamePortStart, games, "game server");

            var directory = Path.Combine(Root, LogSourcePrefix + name);
            var record = new ManagedInstance(name, 0, default, port, projectPath, addons, directory, DateTimeOffset.UtcNow, gamePort) { Title = title };
            using var process = start(record);
            record = record with { ProcessId = process.Id, ProcessStartedUtc = new(process.StartTime.ToUniversalTime()) };
            managed[name] = record;
            try { WriteAtomically(Path.Combine(directory, "instance.json"), JsonSerializer.Serialize(record, Configuration.Json)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The editor is running and usable now; only recognition after a server restart is lost.
                Console.Error.WriteLine($"Workbench instance '{name}' (PID {record.ProcessId}) started but its record was not saved: {ex.Message}");
            }
            return record;
        }
    }

    internal object Retitle(int processId, string title)
    {
        title = WorkbenchTitles.Validate(title);
        var instance = Resolve(processId).Managed ?? throw new InvalidOperationException("Only named Workbenches have task titles.");
        lock (gate)
        {
            if (!IsRunning(instance) || !ReferenceEquals(managed[instance.Name], instance))
                throw new InvalidOperationException("The named editor changed. Check workbench_status.");
            WriteAtomically(Path.Combine(instance.Directory, "instance.json"), JsonSerializer.Serialize(instance with { Title = title }, Configuration.Json));
            instance.Title = title;
        }
        return WorkbenchTitles.Apply(instance);
    }

    internal static int SelectPort(int first, IReadOnlySet<int> reserved, string purpose)
    {
        for (var port = first; port < first + PortCount; port++) if (!reserved.Contains(port)) return port;
        throw new InvalidOperationException($"No free {purpose} port in {first}-{first + PortCount - 1}.");
    }

    internal static void WriteAtomically(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, text); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private bool IsRunning(ManagedInstance instance)
    {
        try
        {
            using var process = Process.GetProcessById(instance.ProcessId);
            // An old editor PID can now belong to an unrelated process that denies start-time queries.
            if (!string.Equals(process.ProcessName, Path.GetFileNameWithoutExtension(configuration.Workbench!.Executable),
                    StringComparison.OrdinalIgnoreCase)) return false;
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == instance.ProcessStartedUtc.UtcTicks;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    internal ManagedInstance? Managed(int processId, long started)
    {
        lock (gate) return managed.Values.FirstOrDefault(i => i.ProcessId == processId && i.ProcessStartedUtc.UtcTicks == started);
    }

    // Exited instances remain listed so their logs, and those of their servers and clients, stay readable.
    internal Dictionary<string, string> LogSources()
    {
        ManagedInstance[] all;
        lock (gate) all = managed.Values.ToArray();
        return all.SelectMany(i => Directory.Exists(i.Directory)
            ? Directory.GetDirectories(i.Directory).Where(d => GameProfile().IsMatch(Path.GetFileName(d)) && Directory.Exists(Path.Combine(d, "logs")))
                .Select(d => (Label: i.LogSource + "/" + Path.GetFileName(d), Path: Path.Combine(d, "logs"))).Prepend((Label: i.LogSource, Path: i.LogDirectory))
            : [(Label: i.LogSource, Path: i.LogDirectory)]).ToDictionary(p => p.Label, p => p.Path);
    }
    [GeneratedRegex("^(?:server|client[0-9]+|peer[0-9]+)\\z")] private static partial Regex GameProfile();

    // Every running editor using the configured executable, or only the pinned one.
    internal WorkbenchContext[] Live()
    {
        var workbench = configuration.Workbench ?? throw new InvalidOperationException("Workbench is not configured.");
        var result = new List<WorkbenchContext>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(workbench.Executable)))
            using (process)
            {
                try
                {
                    if (process.HasExited || ScriptWorker.Owns(process) || !string.Equals(process.MainModule?.FileName, workbench.Executable, StringComparison.OrdinalIgnoreCase)) continue;
                    var started = process.StartTime.ToUniversalTime().Ticks;
                    if (workbench.ProcessId is { } pinned && (process.Id != pinned || started != workbench.ProcessStartedUtc?.UtcTicks)) continue;
                    result.Add(Context(process.Id, started));
                }
                // Exited or unreadable processes cannot be controlled; workbench_status reports them separately.
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        return result.OrderBy(c => c.ProcessId).ToArray();
    }

    private WorkbenchContext Context(int processId, long started)
    {
        lock (gate)
        {
            if (contexts.FirstOrDefault(c => c.ProcessId == processId && c.Started == started) is { } existing) return existing;
            var instance = Managed(processId, started);
            var workbench = configuration.Workbench!;
            var scoped = configuration with
            {
                Workbench = workbench with
                {
                    ProcessId = processId, ProcessStartedUtc = new DateTimeOffset(started, TimeSpan.Zero),
                    RuntimePort = instance?.Port ?? workbench.RuntimePort
                },
                LogDirectories = instance is null ? configuration.LogDirectories : new() { [instance.LogSource] = instance.LogDirectory }
            };
            var context = new WorkbenchContext(processId, started, instance, scoped);
            contexts.Add(context);
            // Results of exited editors stay pollable for a while; running ones are never evicted.
            var exited = contexts.Where(c => c != context && !IsRunning(c)).ToArray();
            foreach (var old in exited.Take(Math.Max(0, exited.Length - ExitedCapacity))) contexts.Remove(old);
            return context;
        }
    }

    private bool IsRunning(WorkbenchContext context) =>
        IsRunning(new ManagedInstance("", context.ProcessId, new(context.Started, TimeSpan.Zero), 0, "", [], "", default));

    // A missing processId is accepted only while it is unambiguous.
    internal WorkbenchContext Resolve(int? processId)
    {
        var context = Select(processId);
        context.Use.Touch();
        return context;
    }

    internal void Closed(WorkbenchContext context, string? reason)
    {
        lock (gate) if (reason is null) closed.Remove(context.ProcessId); else closed[context.ProcessId] = $"Instance '{context.Managed!.Name}' {reason}. To go on, open {context.Managed.ProjectPath} again with the same instance name, which restores its settings. ";
    }

    // Marks the editors that a call names as in use until it returns. A call names its editor by processId or by an ID made for it.
    internal IDisposable Using(IEnumerable<KeyValuePair<string, JsonElement>>? arguments)
    {
        var uses = new List<WorkbenchUse>();
        foreach (var (key, value) in arguments ?? [])
        {
            var id = value.ValueKind == JsonValueKind.Number && key is "processId" or "workbenchProcessId" && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number
                : value.ValueKind == JsonValueKind.String && IdPattern().Match(value.GetString()!) is { Success: true } match && int.TryParse(match.Groups[1].Value, out var named) ? named : 0;
            if (id == 0) continue;
            bool known; lock (gate) known = contexts.Any(c => c.ProcessId == id);
            if (!known && configuration.Workbench is not null) Live(); // The first call for a new editor counts too.
            lock (gate) if (contexts.LastOrDefault(c => c.ProcessId == id) is { } context) uses.Add(context.Use);
        }
        foreach (var use in uses) use.Begin();
        return new Release(() => { foreach (var use in uses) use.End(); });
    }

    private sealed class Release(Action action) : IDisposable { public void Dispose() => action(); }

    // Minutes since the last call, and why an unused editor is still open.
    internal (int Minutes, string? Kept) Idle(int processId)
    {
        lock (gate) return contexts.LastOrDefault(c => c.ProcessId == processId)?.Use is { } use ? ((int)(DateTime.UtcNow - use.Read().Last).TotalMinutes, use.Kept) : (0, null);
    }

    private string WhyClosed(int? processId) { lock (gate) return processId is { } id && closed.TryGetValue(id, out var reason) ? reason : ""; }

    private WorkbenchContext Select(int? processId)
    {
        var live = Live();
        if (processId is null)
            return live.Length switch
            {
                1 => live[0],
                0 => throw new InvalidOperationException("Configured Workbench is not running."),
                _ => throw new InvalidOperationException("Several Workbench editors are running. Pass the processId of yours: " +
                    string.Join("; ", live.Select(Describe)) + ".")
            };
        return live.FirstOrDefault(c => c.ProcessId == processId) ?? throw new InvalidOperationException(
            WhyClosed(processId) + $"No controllable Workbench has processId {processId}. Running: " +
            (live.Length == 0 ? "none" : string.Join("; ", live.Select(Describe))) + ".");
    }

    private static string Describe(WorkbenchContext c) => c.Managed is { } m
        ? $"{c.ProcessId} (instance '{m.Name}', {m.ProjectPath})" : $"{c.ProcessId} (not launched as a named instance)";

    internal WorkbenchSession Session(int processId) => Resolve(processId).Session;

    // Follow-ups route by ID alone, including after the editor exits.
    internal WorkbenchContext ForId(string id)
    {
        var match = IdPattern().Match(id ?? "");
        if (match.Success && int.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var processId))
            lock (gate)
                if (contexts.LastOrDefault(c => c.ProcessId == processId) is { } context) { context.Use.Touch(); return context; }
        throw new ArgumentException("Unknown or expired ID. Inspect the intended Workbench again; never replay an uncertain action.");
    }
}
