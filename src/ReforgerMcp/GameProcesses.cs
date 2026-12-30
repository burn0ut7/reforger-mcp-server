using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ReforgerMcp;

// Which Workbench started each running game server/client, and which server each client uses.
// Facts come from Windows (parent process, command line, UDP ports) and the server's own log,
// so launches made by hand in the editor are covered as well.
internal static partial class GameProcesses
{
    internal const int DefaultPort = 2001;
    internal const string LogSourcePrefix = "process-";
    internal sealed record Game(int ProcessId, DateTime StartedUtc, string Name, string Role, string[] Arguments, int? ParentId,
        string? Instance, int[] UdpPorts, string? LogDirectory, string? LogSession);
    internal sealed record Owner(int ProcessId, string? Instance);

    [GeneratedRegex(@"endpoint=[0-9.]+:(?<port>[0-9]{1,5})\b")] private static partial Regex Endpoint();

    internal static Game[] Observe()
    {
        var ports = UdpPorts();
        var result = new List<Game>();
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                if (!IsGame(process.ProcessName)) continue;
                try
                {
                    var (args, _) = MultiplayerProcess.Arguments(process.Handle);
                    if (ScriptWorker.Owns(process)) continue;
                    var started = process.StartTime.ToUniversalTime();
                    var logs = MultiplayerProcess.LogRoot(args);
                    result.Add(new(process.Id, started, process.ProcessName, Role(process.ProcessName, args), args, ParentId(process.Handle),
                        MultiplayerProcess.Option(args, GameIsolation.Marker), ports.GetValueOrDefault(process.Id) ?? [], logs,
                        MultiplayerProcess.Sessions(logs, started).FirstOrDefault()));
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { } // Exited, or not ours to inspect.
            }
        return result.OrderBy(g => g.ProcessId).ToArray();
    }

    // Servers and diagnostic clients. Never the normal game or its launcher: anti-cheat protects them, so they are not opened.
    internal static bool IsGame(string name) => name.StartsWith("ArmaReforgerServer", StringComparison.OrdinalIgnoreCase) || name.Equals(GameMouse.Executable, StringComparison.OrdinalIgnoreCase);

    internal static string Role(string name, string[] args) =>
        Has(args, "client") ? "client" : Has(args, "server") || Has(args, "config") || name.StartsWith("ArmaReforgerServer", StringComparison.OrdinalIgnoreCase) ? "server" : "game";

    private static bool Has(string[] args, string key) => args.Any(a => a.Equals("-" + key, StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith("-" + key + "=", StringComparison.OrdinalIgnoreCase));

    // The address a client was told to join; the engine uses localhost:2001 when -client has no value.
    internal static int TargetPort(string[] args)
    {
        var value = MultiplayerProcess.Option(args, "client");
        return value is not null && value.LastIndexOf(':') is >= 0 and var i &&
            ushort.TryParse(value.AsSpan(i + 1), CultureInfo.InvariantCulture, out var port) && port > 0 ? port : DefaultPort;
    }

    private static bool IsLocal(string[] args) => MultiplayerProcess.Option(args, "client") is not { } value || value.StartsWith('-') ||
        value.Split(':')[0] is "127.0.0.1" or "localhost";

    internal static Owner? FindOwner(Game game, WorkbenchInstances instances) =>
        FromWorkbench(game) is { } parent ? new(parent.Id, instances.Managed(parent.Id, parent.Started)?.Name) : null;

    // The Workbench that started this program.
    internal static (int Id, long Started)? FromWorkbench(Game game)
    {
        if (game.ParentId is not { } id) return null;
        try
        {
            using var parent = Process.GetProcessById(id);
            var started = parent.StartTime.ToUniversalTime();
            // A reused PID belongs to a process younger than its supposed child.
            if (started > game.StartedUtc || !parent.ProcessName.StartsWith("ArmaReforgerWorkbench", StringComparison.OrdinalIgnoreCase)) return null;
            return (id, started.Ticks);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }

    internal sealed record Row(int ProcessId, string Role, int? WorkbenchProcessId, string? Instance, string? UserName,
        int[]? UdpPorts, int? ServerProcessId, string? ServerLink, string? LogSession);

    // Running servers and clients, each with its Workbench. serverLink=confirmed: the server's log shows this
    // client's UDP port; expected: the client's configured local port matches that server.
    internal static Row[] Rows(WorkbenchInstances instances)
    {
        var games = Observe();
        var servers = games.Where(g => g.Role == "server").ToArray();
        var clientPorts = servers.ToDictionary(s => s.ProcessId, s => ConnectedPorts(s.LogDirectory, s.LogSession));
        return games.Select(game =>
        {
            var owner = FindOwner(game, instances);
            Game? server = null;
            string? link = null;
            if (game.Role == "client")
            {
                server = servers.FirstOrDefault(s => clientPorts[s.ProcessId].Overlaps(game.UdpPorts));
                if (server is not null) link = "confirmed";
                else if (IsLocal(game.Arguments) && (server = servers.FirstOrDefault(s => s.UdpPorts.Contains(TargetPort(game.Arguments)))) is not null) link = "expected";
            }
            return new Row(game.ProcessId, game.Role, owner?.ProcessId, owner?.Instance ?? game.Instance, MultiplayerProcess.Option(game.Arguments, "userName"),
                game.Role == "server" ? game.UdpPorts : null, server?.ProcessId, link, game.LogSession);
        }).ToArray();
    }

    // Workbenches with the log each writes, followed by the servers and clients.
    internal static object Report(WorkbenchInstances instances, ConsoleLogs logs)
    {
        var editors = new List<object>();
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                if (!process.ProcessName.StartsWith("ArmaReforgerWorkbench", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var managed = instances.Managed(process.Id, process.StartTime.ToUniversalTime().Ticks);
                    editors.Add(ToolOutput.Compact(new { processId = process.Id, role = "workbench", instance = managed?.Name, logSource = logs.WorkbenchSource(process) }));
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { } // Exited, or not ours to inspect.
            }
        return editors.Concat(Rows(instances).Select(ToolOutput.Compact)).ToArray();
    }

    private static HashSet<int> ConnectedPorts(string? directory, string? session)
    {
        var result = new HashSet<int>();
        if (directory is null || session is null) return result;
        try
        {
            using var stream = new FileStream(Path.Combine(directory, session, "console.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 256L * 1024 * 1024) return result;
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
                if (line.Contains("authenticating connection", StringComparison.Ordinal) && Endpoint().Match(line) is { Success: true } match &&
                    int.TryParse(match.Groups["port"].Value, CultureInfo.InvariantCulture, out var port)) result.Add(port);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return result;
    }

    // The log of each server and client seen so far, so a result can be read after the process has ended.
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (string Directory, string Session)> Logs = new();

    // log source "process-<pid>": the exact session of one server or client.
    internal static (string Directory, string Session)? Log(string source)
    {
        if (!source.StartsWith(LogSourcePrefix, StringComparison.Ordinal) ||
            !int.TryParse(source.AsSpan(LogSourcePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return null;
        var game = Observe().FirstOrDefault(g => g.ProcessId == id);
        if (game is null && Logs.TryGetValue(id, out var ended)) return ended;
        if (game is null) throw new ArgumentException($"No running Reforger server or client has PID {id}. Logs of closed processes remain under their profile's source.");
        return game is { LogDirectory: { } directory, LogSession: { } session } ? Logs[id] = (directory, session)
            : throw new InvalidOperationException($"PID {id} has no log session yet.");
    }

    internal static Dictionary<int, int[]> UdpPorts()
    {
        var size = 0;
        var error = GetExtendedUdpTable(0, ref size, false, 2, 1, 0); // AF_INET, UDP_TABLE_OWNER_PID
        for (var attempt = 0; attempt < 4 && error == 122; attempt++)
        {
            var memory = Marshal.AllocHGlobal(size += 1024);
            try
            {
                error = GetExtendedUdpTable(memory, ref size, false, 2, 1, 0);
                if (error != 0) continue;
                return Enumerable.Range(0, Marshal.ReadInt32(memory)).Select(i => memory + 4 + i * 12)
                    .Select(row => (Port: (Marshal.ReadByte(row, 4) << 8) | Marshal.ReadByte(row, 5), ProcessId: Marshal.ReadInt32(row, 8)))
                    .GroupBy(r => r.ProcessId).ToDictionary(g => g.Key, g => g.Select(r => r.Port).Distinct().Order().ToArray());
            }
            finally { Marshal.FreeHGlobal(memory); }
        }
        throw new Win32Exception((int)error, "UDP port owners are unavailable.");
    }

    private static int? ParentId(nint process)
    {
        var info = new nint[6]; // PROCESS_BASIC_INFORMATION
        return NtQueryInformationProcess(process, 0, info, info.Length * nint.Size, out _) == 0 ? (int)info[5] : null;
    }

    [DllImport("iphlpapi")] private static extern uint GetExtendedUdpTable(nint table, ref int size, bool order, int family, int tableClass, uint reserved);
    [DllImport("ntdll")] private static extern int NtQueryInformationProcess(nint process, int infoClass, [Out] nint[] buffer, int length, out int returned);
}
