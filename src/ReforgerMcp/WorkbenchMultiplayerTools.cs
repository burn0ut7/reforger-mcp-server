using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

[McpServerToolType]
public sealed class WorkbenchMultiplayerTools(WorkbenchInstances instances)
{
    private static async Task<object> Report(Func<Task<object>> action)
    {
        try { return await action(); }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException)) { throw new McpException(ex.Message); }
    }

    [McpServerTool(Name = "workbench_multiplayer_status", ReadOnly = true, OpenWorld = false)]
    [Description("Read live settings, processes and log candidates for tool=dedicated|peers. Running does not imply connected.")]
    public Task<object> Status(string tool, int processId, CancellationToken cancellationToken = default)
        => Report(() => instances.Session(processId).Multiplayer(tool, "status", processId, null, null, null, cancellationToken));

    [McpServerTool(Name = "workbench_multiplayer", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [Description("tool=dedicated|peers; action=start|stop|configure (configure: peers only). Dedicated start opens the stock plugin dialog. Peers start does not start a server or Play. A named instance uses its own server port and profiles, and its clients join its own server; other editors use port 2001. stop ends owned processes and delayed launches. A started process is not yet ready.")]
    public Task<object> Execute(string tool, string action, int processId, CancellationToken cancellationToken = default)
        => Report(() => action is "start" or "stop" or "configure"
            ? instances.Session(processId).Multiplayer(tool, action, processId, null, null, null, cancellationToken)
            : throw new ArgumentException("action must be start, stop or configure."));

    [McpServerTool(Name = "workbench_multiplayer_setting", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Read live setting when value is absent; value+reason writes a stopped session, values+reason several settings in one call ({\"peer.0.autoJoin\":\"true\"}), in order. tool=dedicated|peers. Existing peer entries only. Strings raw, bools true/false, integers decimal. UI may persist changes.")]
    public Task<object> Setting(string tool, int processId, [Description("dedicated: world,executable,profile,parameters,runPeers,maxFPS,peerExecutable. peers: executable,launchDelay. Both: peerCount (read-only), peer.INDEX.FIELD (zero-based): title,enabled,profile,parameters,autoJoin,autoReconnect,disableTimeout,windowed,forceUpdate,noFocus,maxFPS,width,height,x,y.")] string? field = null, string? value = null, string? reason = null, Dictionary<string, string>? values = null, CancellationToken cancellationToken = default)
        => Report(() => (field is null) == (values is null) || values is not null && value is not null ? throw new ArgumentException("Supply either field or values.")
            : instances.Session(processId).Multiplayer(tool, value is null && values is null ? "get" : "set", processId, field, value, reason, cancellationToken, values));
}
