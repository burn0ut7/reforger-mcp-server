using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

[McpServerToolType]
public sealed class WorkbenchScriptTools(WorkbenchSession scripts)
{
    private static async Task<object> Report(Func<Task<object>> action)
    {
        try { return await action(); }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException)) { throw new McpException(ex.Message); }
    }
    [McpServerTool(Name = "workbench_script_status", ReadOnly = true, OpenWorld = false)]
    [Description("Observe Workbench processes, windows and the existing compiler buffer; does not compile scripts.")]
    public Task<object> Status(CancellationToken cancellationToken = default) => Report(() => scripts.Status(cancellationToken));

    [McpServerTool(Name = "workbench_focus_policy", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("action=status|enable|disable: process-local Qt background activation/raising and taskbar-flash suppression. Enabled automatically; manual switching and foreground use remain available. disable permits focus-dependent exceptions until enable or Workbench exit. Returns per-API suppression counters; excludes startup before attachment and separate game clients.")]
    public Task<object> FocusPolicy(string action, int processId, CancellationToken cancellationToken = default)
        => Report(() => scripts.FocusPolicy(action, processId, cancellationToken));

    [McpServerTool(Name = "workbench_script_authorization", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("action=status|allow for Workbench's process-local Yes to All script permissions. Automatically allowed at native dispatch/startup; MCP launches add -scriptAuthorizeAll. Covers all protected script methods, including container/file access and process operations. Existing open dialogs must be resolved once. Returns live decision readback.")]
    public Task<object> ScriptAuthorization(string action, int processId, CancellationToken cancellationToken = default)
        => Report(() => scripts.ScriptAuthorization(action, processId, cancellationToken));

    [McpServerTool(Name = "workbench_resource_leak_assertion", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("action=status|suppress for the process-local Resources are leaking assertion. Automatic monitor also suppresses it; logging and existing dialogs remain unchanged.")]
    public Task<object> ResourceLeakAssertion(string action, int processId, CancellationToken cancellationToken = default)
        => Report(() => scripts.ResourceLeakAssertion(action, processId, cancellationToken));

    [McpServerTool(Name = "workbench_reload_scripts", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Reload scripts after automatically stopping embedded Play, with World Editor open. Saved tabs only; no automatic save. Returns fresh compile diagnostics or explicit unavailability.")]
    public Task<object> Reload(int processId, CancellationToken cancellationToken = default)
        => Report(() => scripts.Reload(processId, cancellationToken));

    [McpServerTool(Name = "workbench_camera", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Read or move the open World Editor perspective camera in edit mode, without Play or reload. PID alone reads. Optional [x,y,z] vectors (Y up): position moves, lookAt aims at a world point, direction restores a heading instead of lookAt. Omitted pose parts stay fixed. Returns observed position and direction. verified confirms pose, not rendered pixels. view_mismatch reports actual pose. Requires profile adapter.")]
    public Task<object> Camera(int processId, float[]? position = null, float[]? lookAt = null, float[]? direction = null, CancellationToken cancellationToken = default)
        => Report(() => scripts.Camera(processId, position, lookAt, direction, cancellationToken));

    [McpServerTool(Name = "workbench_open_world", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Open .ent resource or relative/absolute path; replaces clean world. Refuses Play or unsaved changes; returns world identity.")]
    public Task<object> OpenWorld(string resourceName, int processId, CancellationToken cancellationToken = default)
        => Report(() => scripts.OpenWorld(resourceName, processId, cancellationToken));

    [McpServerTool(Name = "workbench_open_prefab", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Open GUID-qualified prefab resource in definition mode; refuses Play or unsaved changes. Returns prefabResource/rootEntityId for inspection and save.")]
    public Task<object> OpenPrefab(string resourceName, int processId, CancellationToken cancellationToken = default)
        => Report(() => scripts.OpenWorld(resourceName, processId, cancellationToken, prefab: true));

    [McpServerTool(Name = "workbench_play_status", ReadOnly = true, OpenWorld = false)]
    [Description("Read current embedded Play flag; not scenario readiness.")]
    public Task<object> PlayStatus(int processId, CancellationToken cancellationToken = default)
        => Report(() => scripts.Play("status", processId, cancellationToken));

    [McpServerTool(Name = "workbench_play", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [Description("action=start|stop embedded Play, idempotently. Start requires saved clean world and preserves Play settings; stop discards runtime-only changes.")]
    public Task<object> Play(string action, int processId, CancellationToken cancellationToken = default)
        => Report(() => action is "start" or "stop" ? scripts.Play(action, processId, cancellationToken)
            : throw new ArgumentException("action must be start or stop; use workbench_play_status to observe."));

    [McpServerTool(Name = "workbench_operation", ReadOnly = true, OpenWorld = false)]
    [Description("Poll semantic operationId. Pass knownRevision from the previous response to omit unchanged content; returned poll arguments include it. Changed results retain diagnostics/blockers. details=true returns full stored diagnostics without execution. Last 16 operations retained until restart; completed results are not fresh observations.")]
    public Task<object> Operation(string operationId, bool details = false, CancellationToken cancellationToken = default, string? knownRevision = null)
        => Report(() => scripts.Operation(operationId, cancellationToken, details, knownRevision));
}


