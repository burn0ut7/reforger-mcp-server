using System.Diagnostics;
using System.Text.Json;

namespace ReforgerMcp;

public sealed partial class WorkbenchSession
{
    internal ManagedInstance? Managed { get; init; }
    private sealed record TrackedProcess(int ProcessId, DateTime StartedUtc);
    private static readonly string[] PeerSettings = ["title", "enabled", "profile", "parameters", "autoJoin", "autoReconnect", "disableTimeout", "windowed", "forceUpdate", "noFocus", "maxFPS", "width", "height", "x", "y"];

    public Task<object> Multiplayer(string tool, string action, int processId, string? field, string? value, string? reason, CancellationToken ct, IReadOnlyDictionary<string, string>? values = null)
    {
        if (tool is not ("dedicated" or "peers")) throw new ArgumentException("tool must be dedicated or peers.");
        if (action is not ("status" or "start" or "stop" or "configure" or "get" or "set")) throw new ArgumentException("Unsupported multiplayer action.");
        if (processId <= 0) throw new ArgumentException("processId must come from workbench_status.");
        if (action == "set" && string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Explain the reason for changing the user's current setting.");
        return Start(token =>
        {
            using var process = SelectProcess();
            if (process.Id != processId) throw new InvalidOperationException("Workbench process changed; inspect workbench_status.");
            using var verification = new NativeWorkbench.VerificationScope();
            var windows = Windows(process.Id);
            RequiredWindow(windows, ResourceManager);
            if (windows.Any(IsModal) || windows.Any(w => !w.Current.IsEnabled)) throw Blocked(process, "Resolve Workbench dialogs before using multiplayer tools.");
            JsonElement Read(string name)
            {
                var result = JsonSerializer.SerializeToElement(NativeWorkbench.Execute(process, token, verification: verification, plugin: new(tool, "get", name)), Configuration.Json);
                if (result.GetProperty("state").GetString() != "observed") throw new InvalidOperationException("Live plugin setting unavailable: " + name + ". The loaded plugin or configuration may be incompatible.");
                return result.GetProperty("value").Clone();
            }
            if (action == "get") return NativeWorkbench.Execute(process, token, verification: verification, plugin: new(tool, "get", field));
            if (tool == "dedicated" && action != "status")
                NativeWorkbench.Execute(process, token, verification: verification, plugin: new(tool, "clear_closed_server", "serverProcess"));
            var count = Read("peerCount").GetInt32();
            if (count is < 0 or > 32) throw new InvalidOperationException("Unsupported peer count; the explicit limit is 32 configured entries.");
            var owned = new Dictionary<string, JsonElement>();
            if (tool == "dedicated") owned.Add("server", Read("serverProcess"));
            for (var i = 0; i < count; i++) owned.Add("peer." + i, Read($"peer.{i}.process"));
            var running = owned.Values.Any(p => p.TryGetProperty("running", out var r) && r.ValueKind == JsonValueKind.True);
            var uncertain = owned.Values.Any(p => p.GetProperty("state").GetString() is "unavailable" or "handle_unavailable");
            var claimPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReforgerMcp", "MultiplayerClaims", $"{process.Id}-{process.StartTime.ToUniversalTime().Ticks}-{tool}.json");
            bool Unsettled() => File.Exists(claimPath);
            var tracked = Unsettled() ? JsonSerializer.Deserialize<TrackedProcess[]>(File.ReadAllText(claimPath), Configuration.Json)
                ?? throw new InvalidDataException("Invalid multiplayer launch claim; inspect before retrying.") : [];
            bool StillAlive(TrackedProcess identity)
            {
                try { using var p = Process.GetProcessById(identity.ProcessId); return p.StartTime.ToUniversalTime() == identity.StartedUtc && !p.HasExited; }
                catch (ArgumentException) { return false; }
                // Access failures propagate: uncertainty must not become 'stopped'.
            }
            void SaveClaim()
            {
                Directory.CreateDirectory(Path.GetDirectoryName(claimPath)!);
                File.WriteAllText(claimPath, JsonSerializer.Serialize(tracked, Configuration.Json));
            }
            tracked = tracked.Concat(owned.Values.Where(p => p.TryGetProperty("running", out var r) && r.ValueKind == JsonValueKind.True)
                .Select(p => new TrackedProcess(p.GetProperty("processId").GetInt32(), p.GetProperty("startedUtc").GetDateTime()))).Distinct().ToArray();
            if (tracked.Length > 0) SaveClaim();
            running |= tracked.Any(StillAlive);
            if (action == "status")
            {
                var settings = new Dictionary<string, JsonElement>();
                foreach (var name in tool == "dedicated" ? new[] { "executable", "profile", "parameters", "runPeers", "maxFPS", "peerExecutable" } : new[] { "executable", "launchDelay" }) settings.Add(name, Read(name));
                // world exists only on the direct-world variant; JSON-config variants
                // remain usable through their current settings and Configure dialog.
                var world = tool == "dedicated" ? JsonSerializer.SerializeToElement(NativeWorkbench.Execute(process, token, verification: verification, plugin: new(tool, "get", "world")), Configuration.Json) : (JsonElement?)null;
                var peers = Enumerable.Range(0, count).Select(i => new { index = i,
                    settings = PeerSettings.ToDictionary(name => name, name => Read($"peer.{i}.{name}")), process = owned["peer." + i] }).ToArray();
                return new { state = uncertain ? "observation_incomplete" : running ? "processes_running" : Unsettled() ? "launch_unsettled" : "stopped",
                    processId, tool, settings, world, peers, server = tool == "dedicated" ? owned["server"] : (JsonElement?)null,
                    trackedProcesses = tracked.Select(p => new { p.ProcessId, p.StartedUtc, running = StillAlive(p) }).ToArray(),
                    scope = "Live loaded plugin settings and observations from its own OS process handles. Running is not proof of connection or scenario readiness. Check candidate console.log startup and connection events. Peer indices are zero-based; profile suffixes use the order of enabled peers starting at 1. Settings changes are live for this Workbench instance; no registry writes are performed." };
            }
            if (uncertain) throw new InvalidOperationException("A plugin process handle is unavailable. Inspect state before changing settings or launching; do not replay an uncertain operation.");
            if (action is "set" or "configure")
            {
                if (running || Unsettled()) throw new InvalidOperationException("Stop this plugin's session before changing its configuration.");
                if (action == "set")
                {
                    if (values is not null)
                    {
                        if (values.Count is < 1 or > 32) throw new ArgumentException("values must contain 1-32 settings.");
                        foreach (var pair in values) ValidateSetting(pair.Key, pair.Value); // All, before the first change.
                        var changes = new Dictionary<string, object?>();
                        foreach (var pair in values)
                        {
                            string? problem = null;
                            try
                            {
                                var from = Read(pair.Key);
                                var written = JsonSerializer.SerializeToElement(NativeWorkbench.Execute(process, token, verification: verification, plugin: new(tool, "set", pair.Key, pair.Value)), Configuration.Json);
                                var state = written.GetProperty("state").GetString();
                                changes[pair.Key] = new { state, from, to = pair.Value };
                                if (state != "updated") problem = "Not confirmed: " + state;
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { problem = ex.Message; }
                            if (problem is not null) return new { state = "stopped", failed = pair.Key, error = problem, changes, notChanged = values.Keys.Where(k => k != pair.Key && !changes.ContainsKey(k)) };
                        }
                        return new { state = "updated", changes };
                    }
                    ValidateSetting(field, value);
                    var before = Read(field!);
                    var result = NativeWorkbench.Execute(process, token, verification: verification, plugin: new(tool, "set", field, value));
                    return new { state = JsonSerializer.SerializeToElement(result, Configuration.Json).GetProperty("state").GetString(), reason, previousValue = before, result, persistence = "Loaded plugin instance only. Other settings are preserved. Workbench UI may subsequently save the instance; the MCP adapter does not write the registry." };
                }
                if (tool == "dedicated") throw new ArgumentException("Dedicated Server Tool configures inside its start dialog. Use individual live settings or start and cancel the dialog; configure is supported for Peer Tool.");
                return NativeWorkbench.Execute(process, token, verification: verification, plugin: new(tool, "configure"));
            }
            if (action == "start")
            {
                if (running) return new { state = "already_running", processId, tool, processes = owned, scope = "No launch invoked. Inspect all processes; a partially running group is not automatically repaired." };
                if (Unsettled()) throw new InvalidOperationException("Previous launch has not been explicitly stopped. Inspect status/logs, then stop to settle its lifecycle before another start.");
                if (!Environment.UserInteractive) throw new InvalidOperationException("Multiplayer requires an interactive desktop.");
                var (port, warning) = PrepareGame();
                SaveClaim(); // survives MCP reconnect; retain on failure/uncertainty
                var started = JsonSerializer.SerializeToElement(NativeWorkbench.Execute(process, token, verification: verification,
                    plugin: new(tool, tool == "dedicated" ? "run" : "start_peers")), Configuration.Json);
                var result = started.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone());
                result["game"] = new { port, instance = Managed?.Name, warning,
                    next = "After the processes start, log_sessions() lists them with their Workbench, server link and logs." };
                return result;
            }
            // Separates this launch from other editors' servers and clients. Only a named instance's port and profiles are changed; all launches get -nothrow, and clients open as inactive windows.
            (int? Port, string? Warning) PrepareGame()
            {
                string? TryRead(string from, string name)
                {
                    var read = JsonSerializer.SerializeToElement(NativeWorkbench.Execute(process, token, verification: verification, plugin: new(from, "get", name)), Configuration.Json);
                    return read.GetProperty("state").GetString() == "observed" ? read.GetProperty("value").ToString() : null;
                }
                // -addr applies to a directly opened world; a JSON configuration defines its own port.
                var direct = TryRead("dedicated", "world") is not null;
                var owners = GameProcesses.UdpPorts();
                int? Holder(int candidate) => owners.Where(o => o.Value.Contains(candidate)).Select(o => (int?)o.Key).FirstOrDefault();
                if (Managed is not { GamePort: > 0 } instance)
                {
                    if (tool == "dedicated") Write("parameters", GameIsolation.Quiet(Read("parameters").GetString() ?? "", client: false));
                    for (var i = 0; i < count; i++)
                        if (Read($"peer.{i}.enabled").ToString().Equals("true", StringComparison.OrdinalIgnoreCase))
                            Write($"peer.{i}.parameters", GameIsolation.Quiet(Read($"peer.{i}.parameters").GetString() ?? "", client: true));
                    if (tool != "dedicated" || !direct) return (null, null);
                    var address = MultiplayerProcess.Option(Read("parameters").GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries), "addr");
                    var configured = int.TryParse(address?.Split(':').Last(), out var explicitPort) ? explicitPort : GameProcesses.DefaultPort;
                    return (configured, Holder(configured) is { } other ? $"PID {other} already uses UDP port {configured}. A second server on it exits, and clients would join that process instead." : null);
                }
                var joins = direct;
                if (tool == "dedicated")
                {
                    if (direct && Holder(instance.GamePort) is { } holder)
                        throw new InvalidOperationException($"UDP port {instance.GamePort} of instance '{instance.Name}' is used by PID {holder}. Close that process, or reopen the instance to get another port.");
                    Update("parameters", "server", direct ? "addr" : null);
                }
                // Peer Tool clients follow this instance's dedicated server; without one they keep the stock address.
                else joins = direct && Holder(instance.GamePort) is not null;
                var index = 0;
                for (var i = 0; i < count; i++)
                    if (Read($"peer.{i}.enabled").ToString().Equals("true", StringComparison.OrdinalIgnoreCase))
                        Update($"peer.{i}.parameters", (tool == "dedicated" ? "client" : "peer") + ++index,
                            joins && Read($"peer.{i}.autoJoin").ToString().Equals("true", StringComparison.OrdinalIgnoreCase) ? "client" : null);
                return (joins ? instance.GamePort : null, null);

                void Update(string name, string profile, string? option) =>
                    Write(name, GameIsolation.Apply(Read(name).GetString() ?? "", instance, profile, option, instance.GamePort,
                        MultiplayerProcess.Option(MultiplayerProcess.Arguments(process.Handle).Item1, "addonsDir")));
                void Write(string name, string after)
                {
                    if (after == (Read(name).GetString() ?? "")) return;
                    var written = JsonSerializer.SerializeToElement(NativeWorkbench.Execute(process, token, verification: verification, plugin: new(tool, "set", name, after)), Configuration.Json);
                    if (written.GetProperty("state").GetString() != "updated") throw new InvalidOperationException($"Could not set {name}. Nothing was launched.");
                }
            }
            if (!running && !Unsettled() && tool != "peers") return new { state = "already_stopped", processId, tool };
            tracked = tracked.Concat(owned.Values.Where(p => p.TryGetProperty("running", out var r) && r.ValueKind == JsonValueKind.True)
                .Select(p => new TrackedProcess(p.GetProperty("processId").GetInt32(), p.GetProperty("startedUtc").GetDateTime()))).Distinct().ToArray();
            SaveClaim();
            var stopped = NativeWorkbench.Execute(process, token, verification: verification, plugin: new(tool, "stop"));
            if (tool == "dedicated") NativeWorkbench.Execute(process, token, verification: verification, plugin: new(tool, "clear_closed_server", "serverProcess"));
            // The native plugin may present authorization dialogs or fail to kill.
            // Keep the launch unsettled until all owned handles independently say stopped.
            var remaining = Enumerable.Range(0, count).Select(i => Read($"peer.{i}.process")).ToList();
            if (tool == "dedicated") remaining.Add(Read("serverProcess"));
            var survivors = tracked.Where(StillAlive).ToArray();
            if (survivors.Length == 0 && remaining.All(p => p.GetProperty("state").GetString() is "not_started" or "exited" or "closed_handle")) File.Delete(claimPath);
            return new { result = stopped, state = Unsettled() ? "stop_unsettled" : "stopped", processes = remaining, survivingProcesses = survivors,
                scope = "Stop is verified against original process identities as well as plugin handles. If authorization was denied, the built-in plugin may clear a still-running peer handle; survivingProcesses reports that loss of ownership. No alternate process-kill path is used." };
        }, ct);
    }

    private static void ValidateSetting(string? field, string? value)
    {
        if (field is null || value is null) throw new ArgumentException("field and value are required.");
        if (field == "launchDelay" && (!int.TryParse(value, out var delay) || delay is < 0 or > 1000)) throw new ArgumentException("launchDelay must be 0..1000 seconds.");
        if (field.EndsWith("maxFPS", StringComparison.Ordinal) && (!int.TryParse(value, out var fps) || fps < -1 || fps > 10000)) throw new ArgumentException("maxFPS must be -1..10000.");
        if (field == "world" && value.Length != 0 && (!value.EndsWith(".ent", StringComparison.OrdinalIgnoreCase) || value.Any(char.IsControl))) throw new ArgumentException("world must be empty (current world) or a .ent resource name/path.");
    }
}


