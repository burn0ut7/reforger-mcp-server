using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

// Runs an addon in a dedicated server with a visible console. The server compiles its scripts once at
// start, so the same addon can be edited and reloaded in Workbench while a long test runs.
public sealed class TestServer(Configuration configuration, WorkbenchInstances instances)
{
    internal const string Marker = "test", DefaultWorld = "worlds/MP/MpTest/MpTest.ent";
    private const int FirstPort = 2301, Limit = 8;
    private const ulong MinimumFreeMemory = 1_500_000_000; // A server needs about 0.7 GB; the rest keeps the editor and the PC usable.
    private const string Online = "Entered online game state";
    private static readonly TimeSpan StartWait = TimeSpan.FromSeconds(45); // Below the usual 60-second client limit.
    private readonly SemaphoreSlim gate = new(1);
    // Without the MCP server nothing would read the result or end the game, so its servers end with it.
    private readonly Microsoft.Win32.SafeHandles.SafeFileHandle family = ProcessFamily.Create();
    private readonly Dictionary<int, (Process Process, int Port)> running = [];

    internal static string Executable(WorkbenchConfiguration config)
    {
        // Steam installs the tools, the game and the server as neighbors.
        var path = config.ServerExecutable ?? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(config.Executable)!, "..", "..", "Arma Reforger Server", "ArmaReforgerServerDiag.exe"));
        return File.Exists(path) ? path : throw new InvalidOperationException("Diagnostic server not found: " + path + ". Install Arma Reforger Server from Steam or set workbench.serverExecutable.");
    }

    internal static ProcessStartInfo StartInfo(WorkbenchConfiguration config, string projectPath, string world, string[] parameters, int port, string profile)
    {
        foreach (var parameter in parameters) VisibleServer.CheckArguments(parameter);
        var executable = Executable(config);
        var folder = Path.GetDirectoryName(executable)!;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = folder };
        // The server's own game data comes first: the client's can be another version.
        foreach (var argument in (string[])["-gproj", projectPath, "-addonsDir", string.Join(",", [Path.Combine(folder, "addons"), .. Workbench.AddonSearch(config, projectPath)]),
            "-server", world, "-maxFPS", "60", .. parameters, GameWindows.NoThrow, "-" + GameIsolation.Marker, Marker, "-profile", profile, "-addr", "127.0.0.1:" + port])
            start.ArgumentList.Add(argument);
        return start;
    }

    internal async Task<object> Start(string projectPath, string world, string[] parameters, int maxMinutes, string? test, int? workbench, CancellationToken ct)
    {
        var config = configuration.Workbench ?? throw new InvalidOperationException("Workbench is not configured.");
        projectPath = Path.GetFullPath(projectPath);
        if (!projectPath.EndsWith(".gproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(projectPath)) throw new ArgumentException("projectPath must be an existing .gproj file.");
        if (!world.EndsWith(".ent", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("world must be a .ent resource.");
        if (maxMinutes is < 1 or > 240) throw new ArgumentException("maxMinutes must be 1-240.");
        if (parameters.Length > 32 || parameters.Any(p => p.Length is 0 or > 500 || p.Any(char.IsControl))) throw new ArgumentException("parameters: at most 32 non-empty arguments.");
        if (test is not null)
        {
            if (!Regex.IsMatch(test, "^[A-Za-z][A-Za-z0-9_]{2,40}$")) throw new ArgumentException("test must be 3-41 letters, digits or underscores.");
            parameters = [.. parameters, "-" + test];
        }
        Process process; int port; string profile;
        await gate.WaitAsync(ct);
        try
        {
            foreach (var (id, entry) in running.ToArray()) if (entry.Process.HasExited) { entry.Process.Dispose(); running.Remove(id); }
            if (running.Count >= Limit) throw new InvalidOperationException($"{Limit} test servers are running. Go on with the next change and test both together when one ends.");
            if (FreeMemory() is { } free && free < MinimumFreeMemory) throw new InvalidOperationException($"Only {free / 1e9:0.0} GB of memory is free. Go on with the next change and test both together when a running test ends.");
            var used = GameProcesses.UdpPorts().Values.SelectMany(p => p).Concat(running.Values.Select(r => r.Port)).ToHashSet();
            port = Enumerable.Range(FirstPort, 200).First(p => !used.Contains(p));
            profile = Path.Combine(configuration.DataDirectory, "test-servers", port.ToString());
            Directory.CreateDirectory(profile);
            process = VisibleServer.Start(StartInfo(config, projectPath, world, parameters, port, profile));
            try { EarlyNoThrow.Set(process); } catch (System.ComponentModel.Win32Exception) { /* GameWindows tries again. */ }
            try { ProcessFamily.Assign(family, process); }
            catch (System.ComponentModel.Win32Exception) { Kill(process); throw; }
            running.Add(process.Id, (process, port));
            TestReports.Clear(configuration, process.Id);
        }
        finally { gate.Release(); }
        var events = new List<LogEvent>();
        LogFollower? follower = null;
        var watch = Stopwatch.StartNew();
        var state = "starting";
        while (state == "starting" && watch.Elapsed < StartWait)
        {
            await Task.Delay(100, ct);
            var exited = process.HasExited; // Before the last read, so its final lines are included.
            if (follower is null && MultiplayerProcess.Sessions(Path.Combine(profile, "logs"), process.StartTime.ToUniversalTime()).FirstOrDefault() is { } session &&
                Path.Combine(profile, "logs", Path.GetFileName(session), "console.log") is var path && File.Exists(path))
            {
                follower = new(path, 1);
                GameProcesses.Logs[process.Id] = (Path.Combine(profile, "logs"), Path.GetFileName(session));
            }
            if (follower is not null) events.AddRange(follower.Drain());
            state = ConsoleLogs.FailedCompilation(events) is not null ? "compile_failed" : events.Any(e => e.Text.Contains(Online, StringComparison.Ordinal)) ? "running" : exited ? "exited" : state;
        }
        var result = new JsonObject { ["state"] = state, ["processId"] = process.Id, ["port"] = port, ["waitedMs"] = watch.ElapsedMilliseconds, ["nextLine"] = follower?.NextLine ?? 1 };
        var errors = ConsoleLogs.FailedCompilation(events) is { } failed ? new JsonArray([.. failed.Select(e => (JsonNode?)e)]) : LogEvent.ScriptErrors(events.Where(e => e.ScriptError));
        if (errors.Count > 0) result["scriptErrors"] = errors;
        if (state is "compile_failed") Kill(process);
        else
        {
            _ = Follow(process, profile, follower, events, test, workbench, TimeSpan.FromMinutes(maxMinutes) - watch.Elapsed);
            result["wake"] = WaitCommand(process.Id);
        }
        if (state is "exited") result["log"] = new JsonArray([.. events.TakeLast(8).Select(e => (JsonNode?)e.ToString())]);
        return result;
    }

    // Reads the log until the test has its verdict, the process ends or the time is up, then stops the server and files the report.
    private async Task Follow(Process process, string profile, LogFollower? follower, List<LogEvent> started, string? test, int? workbench, TimeSpan left)
    {
        var watch = Stopwatch.StartNew();
        var lines = new List<string>();
        var errors = new List<LogEvent>();
        string? verdict = null;
        var end = "exited";
        void Take(IEnumerable<LogEvent> events)
        {
            foreach (var entry in events)
            {
                if (entry.ScriptError && errors.Count < 2000) errors.Add(entry);
                if (test is null || TestReports.Line(test, entry) is not { } line) continue;
                if (lines.Count < 1000 || TestReports.Verdict(test, entry) is not null) lines.Add(line);
                verdict ??= TestReports.Verdict(test, entry);
            }
        }
        try
        {
            Take(started);
            while (true)
            {
                var exited = process.HasExited;
                if (follower is null && MultiplayerProcess.Sessions(Path.Combine(profile, "logs"), process.StartTime.ToUniversalTime()).FirstOrDefault() is { } session)
                    follower = new(Path.Combine(profile, "logs", Path.GetFileName(session), "console.log"), 1);
                if (follower is not null) Take(follower.Drain());
                if (verdict is not null || exited) break;
                if (watch.Elapsed >= left) { end = "time_limit"; break; }
                await Task.Delay(100);
            }
            if (verdict is not null && !process.HasExited)
            {
                await Task.Delay(300); // Errors written right behind the verdict still count.
                Take(follower!.Drain());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { end = "log_unreadable: " + ex.Message; }
        Kill(process);
        try { TestReports.Write(configuration, TestReports.Create(process.Id, test, verdict, end, watch.Elapsed.TotalSeconds, lines, errors), workbench); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("Test report not written: " + ex.Message); }
    }

    // Returns as soon as one of the tests has a result.
    internal async Task<object> Wait(int[] processIds, TimeSpan timeout, CancellationToken ct)
    {
        if (processIds.Length is 0 or > 20) throw new ArgumentException("processIds: 1-20 test servers.");
        var watch = Stopwatch.StartNew();
        var ended = Stopwatch.StartNew(); // The report is written shortly after its server has ended.
        while (true)
        {
            var before = processIds.Where(TestReports.Alive).ToArray();
            if (before.Length > 0) ended.Restart();
            // A result that was already announced does not end the wait for the others.
            var unreadOnly = before.Length > 0 && watch.Elapsed < timeout;
            var finished = new JsonArray([.. processIds.Select(id => (JsonNode?)TestReports.Read(configuration, id, unreadOnly)).Where(r => r is not null)]);
            var known = finished.Select(r => r!["processId"]!.GetValue<int>()).ToHashSet();
            var pending = before.Where(id => !known.Contains(id)).ToArray();
            if (finished.Count > 0 || pending.Length == 0 && ended.Elapsed > TimeSpan.FromSeconds(3) || watch.Elapsed >= timeout)
            {
                var result = new JsonObject { ["state"] = finished.Count > 0 ? "finished" : pending.Length > 0 ? "running" : "no_report" };
                if (finished.Count > 0) result["finishedTests"] = finished;
                if (pending.Length > 0) result["running"] = new JsonArray([.. pending.Select(p => (JsonNode?)p)]);
                return result;
            }
            await Task.Delay(100, ct);
        }
    }

    private static string WaitCommand(int processId)
    {
        static string Quote(string path) => path.Replace('\\', '/') is var p && p.Contains(' ') ? $"\"{p}\"" : p;
        var arguments = Environment.GetCommandLineArgs();
        var at = Array.IndexOf(arguments, "--config");
        return $"{Quote(Environment.ProcessPath!)} --config {Quote(Path.GetFullPath(at > 0 && at + 1 < arguments.Length ? arguments[at + 1] : "configuration.json"))} --wait-test {processId}";
    }

    internal object Stop(int processId)
    {
        Process process;
        try { process = Process.GetProcessById(processId); }
        catch (ArgumentException) { return new { state = "already_stopped", processId }; }
        using (process)
        {
            if (!GameProcesses.Rows(instances).Any(r => r.ProcessId == processId && r.Role == "server" && r.Instance == Marker))
                throw new ArgumentException("Not a test server started by test_server.");
            Kill(process);
            return new { state = "stopped", processId };
        }
    }

    private static void Kill(Process process)
    {
        try { process.Kill(); process.WaitForExit(5000); }
        catch (InvalidOperationException) { } // Already ended.
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Length, Load; public ulong TotalPhysical, FreePhysical, TotalPage, FreePage, TotalVirtual, FreeVirtual, FreeExtended; }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    private static ulong? FreeMemory() => AvailableMemory()?.Physical;
    internal static (ulong Physical, ulong Commit)? AvailableMemory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? (status.FreePhysical, status.FreePage) : null;
    }
}

[McpServerToolType]
public sealed class TestServerTools(TestServer servers)
{
    [McpServerTool(Name = "test_server", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("action=start runs an addon in a dedicated server with its own visible console and returns when it is online, with startup script errors. It keeps the scripts it started with, so editing and reloading the addon in Workbench does not disturb it. No editor, dialogs or player; a client can join its port. With test, a script line \"<test> PASS\" or \"<test> FAIL <reason>\" ends it, and the report (result, all lines starting with <test>, script errors) comes back by itself: attached to your next call with workbenchProcessId, by running the returned wake command in the background, or with action=wait. action=stop ends servers early.")]
    public async Task<object> Run(string action, [Description("Absolute .gproj path (start)")] string? projectPath = null,
        [Description("World resource; the default is small and has a game mode, factions and spawn points")] string world = TestServer.DefaultWorld,
        [Description("Extra launch arguments, such as [\"-myTest\"] read in script with System.IsCLIParam(\"myTest\")")] string[]? parameters = null,
        int maxMinutes = 15, [Description("Unique word; also passed to the game as launch argument -<test>")] string? test = null,
        [Description("Your own editor (start): results are attached to its next call")] int? workbenchProcessId = null,
        [Description("Servers to wait for or stop; wait returns when the first one has a result")] int[]? processIds = null,
        [Description("1-50, for wait")] int timeoutSeconds = 45, CancellationToken cancellationToken = default)
    {
        try
        {
            return action switch
            {
                "start" => await servers.Start(projectPath ?? throw new ArgumentException("projectPath is required."), world, parameters ?? [], maxMinutes, test, workbenchProcessId, cancellationToken),
                "wait" => await servers.Wait(processIds ?? throw new ArgumentException("processIds is required."), TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 50)), cancellationToken),
                "stop" => new { servers = (processIds ?? throw new ArgumentException("processIds is required.")).Select(servers.Stop).ToArray() },
                _ => throw new ArgumentException("action must be start, wait or stop.")
            };
        }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException)) { throw new McpException(ex.Message); }
    }
}
