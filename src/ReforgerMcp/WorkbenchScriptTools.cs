using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

[McpServerToolType]
public sealed class WorkbenchScriptTools(WorkbenchInstances instances)
{
    private static async Task<object> Report(Func<Task<object>> action)
    {
        try { return await action(); }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException)) { throw new McpException(ex.Message); }
    }
    [McpServerTool(Name = "workbench_policy", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Editor behavior that is set automatically; normally no call is needed. policy=focus keeps Workbench in the background (action=status|enable|disable; disable only while a step needs the foreground). policy=scripts answers script permission prompts with Yes to All (status|allow). policy=leaks hides the Resources are leaking assertion, not its log lines (status|suppress). Lasts until Workbench exits.")]
    public Task<object> Policy(string policy, string action, int processId, CancellationToken cancellationToken = default)
        => Report(async () => ToolOutput.Policy(await (policy switch
        {
            "focus" => instances.Session(processId).FocusPolicy(action, processId, cancellationToken),
            "scripts" => instances.Session(processId).ScriptAuthorization(action, processId, cancellationToken),
            "leaks" => instances.Session(processId).ResourceLeakAssertion(action, processId, cancellationToken),
            _ => throw new ArgumentException("policy must be focus, scripts or leaks.")
        })));

    [McpServerTool(Name = "workbench_reload_scripts", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Reload scripts with World Editor open or closed. Stops embedded Play automatically. Saved tabs only; no automatic save. Returns fresh compile diagnostics or explicit unavailability. play=true starts Play right after a successful compile; playState says whether it runs, and log.nextLine is the startLine for log_wait.")]
    public Task<object> Reload(int processId, bool play = false, CancellationToken cancellationToken = default)
        => Report(() => instances.Session(processId).Reload(processId, cancellationToken, play));

    [McpServerTool(Name = "workbench_camera", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Read or move the World Editor perspective camera in edit mode. processId alone reads. Optional [x,y,z] vectors, Y up: position moves, lookAt aims at a world point, direction restores a heading instead of lookAt; omitted parts stay fixed. verified confirms the pose, not rendered pixels; view_mismatch reports the actual pose.")]
    public Task<object> Camera(int processId, float[]? position = null, float[]? lookAt = null, float[]? direction = null, CancellationToken cancellationToken = default)
        => Report(() => instances.Session(processId).Camera(processId, position, lookAt, direction, cancellationToken));

    [McpServerTool(Name = "workbench_open_world", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Open .ent resource or relative/absolute path; replaces clean world. Refuses Play or unsaved changes; returns world identity.")]
    public Task<object> OpenWorld(string resourceName, int processId, CancellationToken cancellationToken = default)
        => Report(() => instances.Session(processId).OpenWorld(resourceName, processId, cancellationToken));

    [McpServerTool(Name = "workbench_open_prefab", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Open GUID-qualified prefab resource in definition mode; refuses Play or unsaved changes. Returns prefabResource/rootEntityId for inspection and save.")]
    public Task<object> OpenPrefab(string resourceName, int processId, CancellationToken cancellationToken = default)
        => Report(() => instances.Session(processId).OpenWorld(resourceName, processId, cancellationToken, prefab: true));

    [McpServerTool(Name = "workbench_play_status", ReadOnly = true, OpenWorld = false)]
    [Description("Read current embedded Play flag; not scenario readiness.")]
    public Task<object> PlayStatus(int processId, CancellationToken cancellationToken = default)
        => Report(() => instances.Session(processId).Play("status", processId, cancellationToken));

    [McpServerTool(Name = "workbench_play", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [Description("action=start|stop embedded Play, idempotently. Start requires saved clean world and preserves Play settings; stop discards runtime-only changes. start returns log.nextLine: pass it as startLine to log_wait to catch a line written during startup.")]
    public Task<object> Play(string action, int processId, CancellationToken cancellationToken = default)
        => Report(() => action is "start" or "stop" ? instances.Session(processId).Play(action, processId, cancellationToken)
            : throw new ArgumentException("action must be start or stop; use workbench_play_status to observe."));

    [McpServerTool(Name = "workbench_operation", ReadOnly = true, OpenWorld = false)]
    [Description("Wait up to 20 seconds for a pending operationId of any Workbench tool; returns early on completion or a new dialog. Use the returned poll arguments as they are. details=true returns the full stored diagnostics of a finished operation without running it again. The last 16 operations per editor are kept (64 for window actions).")]
    public Task<object> Operation(string operationId, bool details = false, CancellationToken cancellationToken = default, string? knownRevision = null)
        => Report(() => instances.ForId(operationId) is var editor && editor.Windows.Owns(operationId)
            ? editor.Windows.Status(operationId, cancellationToken, details, knownRevision)
            : editor.Session.Operation(operationId, cancellationToken, details, knownRevision));
}


