using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

[McpServerToolType]
public sealed class WorkbenchTools(Workbench workbench, PakStore store, WorkbenchInstances? instances = null, ConsoleLogs? logs = null)
{
    private static object Report(Func<object> action)
    {
        try { return action(); }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException))
        { throw new McpException(ex.Message); }
    }

    [McpServerTool(Name = "workbench_status", ReadOnly = true, OpenWorld = false)]
    [Description("List every running editor with its processId, instance, project and logSource, the servers and clients each one started, and PAK catalogue state, revision and source labels. serverLink=confirmed means the server's log shows that client. processId returns one editor instead: version, windows, policies and the script compiler's current output. details=true adds configuration, launch history and full catalogue coverage.")]
    public async Task<object> Status(CancellationToken cancellationToken = default, bool details = false, int? processId = null)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (processId is { } id) return ToolOutput.Policy(await instances!.Session(id).Status(cancellationToken));
            var observed = workbench.Status(details);
            var catalogue = await store.Status(cancellationToken, details);
            return new { workbench = details || instances is null || logs is null ? observed : Editors(observed), pak = catalogue };
        }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException))
        { throw new McpException(ex.Message); }
    }

    private System.Text.Json.Nodes.JsonObject Editors(object observed)
    {
        var status = ToolOutput.Node(observed);
        if (status["instances"] is not System.Text.Json.Nodes.JsonArray editors) return status;
        var games = GameProcesses.Rows(instances!);
        System.Text.Json.Nodes.JsonArray Games(IEnumerable<GameProcesses.Row> rows) => new([.. rows.Select(r => (System.Text.Json.Nodes.JsonNode?)ToolOutput.Compact(
            new { r.ProcessId, r.Role, r.UserName, r.UdpPorts, r.ServerProcessId, r.ServerLink }))]);
        var ids = new HashSet<int>();
        status["instances"] = new System.Text.Json.Nodes.JsonArray([.. editors.Select(editor =>
        {
            var id = editor!["processId"]!.GetValue<int>();
            ids.Add(id);
            string? log = null;
            var idle = instances!.Idle(id);
            try { using var process = System.Diagnostics.Process.GetProcessById(id); log = logs!.WorkbenchSource(process); }
            catch (ArgumentException) { } // Exited during the observation.
            var row = ToolOutput.Compact(new
            {
                processId = id, instance = editor["instance"]?["name"], title = editor["instance"]?["title"], project = editor["instance"]?["project"], windowTitle = editor["windowTitle"],
                responding = editor["responding"], runtimePort = editor["instance"]?["runtimePort"], logSource = log, idleMinutes = idle.Minutes >= 10 ? idle.Minutes : (int?)null, keptOpen = idle.Kept, observationError = editor["observationError"]
            });
            if (Games(games.Where(g => g.WorkbenchProcessId == id)) is { Count: > 0 } owned) row["games"] = owned;
            return (System.Text.Json.Nodes.JsonNode?)row;
        })]);
        if (Games(games.Where(g => g.WorkbenchProcessId is not { } owner || !ids.Contains(owner))) is { Count: > 0 } others) status["otherGames"] = others;
        return status;
    }

    [McpServerTool(Name = "workbench_terminate", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Kill a frozen editor by processId; unsaved work is lost. Otherwise use workbench_close.")]
    public object Terminate(int processId) => Report(() => workbench.Terminate(processId));

    [McpServerTool(Name = "workbench_open_project", ReadOnly = false, Destructive = false, OpenWorld = true)]
    [Description("Start Workbench with an absolute .gproj. Pass instance to open it beside running editors with its own profile, settings, logs and NET API port. Without instance it uses the shared profile and refuses if any Workbench is running. Use the returned processId in every later call, and workbench_runtime_setup(action=wait) to know when it is ready.")]
    public object OpenProject(
        [Description("Absolute path to the addon .gproj file; paths with spaces are supported.")] string projectPath,
        CancellationToken cancellationToken = default,
        [Description("Optional additional addon IDs or GUIDs passed as -addons. Must be available in configured addonDirectories; native dependencies still apply.")] string[]? addons = null,
        [Description("Name for a separate editor, 1-32 lowercase letters, digits or hyphens. Reusing the name of a closed instance restores its settings and profile.")] string? instance = null,
        [Description("Task title for a named instance, 1–4 words up to 40 characters. Defaults to the readable instance name. World Editor adds · World. Leaves addon metadata unchanged.")] string? title = null)
        => Report(() => workbench.OpenProject(projectPath, cancellationToken, addons, instance, title));

    [McpServerTool(Name = "workbench_title", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Change the taskbar and window captions of one running named Workbench and its World Editor. Returns observed captions. Does not rename the instance, change addon files or switch focus.")]
    public object Title(int processId, [Description("Short task name, 1–4 words up to 40 characters, without the World suffix.")] string title)
        => Report(() => instances!.Retitle(processId, title));
}
