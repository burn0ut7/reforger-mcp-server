using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

public sealed partial class WorkbenchSession
{
    internal Task<object> ReadReferenceChoices(int processId, string provider, string kind, CancellationToken ct) => Run(token =>
    {
        if (!Regex.IsMatch(provider, "^[A-Za-z_][A-Za-z0-9_]{0,95}$") || kind is not ("values" or "entities"))
            throw new ArgumentException("Use a provider class identifier and kind=values|entities.");
        using var process = SelectProcess();
        if (process.Id != processId) throw new InvalidOperationException("Workbench process changed.");
        var port = configuration.Workbench?.RuntimePort ?? throw new InvalidOperationException("Configure the Workbench runtime port and install the editor adapter.");
        RuntimeNet.VerifyListener(port, process.Id);
        var receipt = Guid.NewGuid().ToString("N");
        var response = RuntimeNet.Call(port, new { APIFunc = "RST_EditorChoices", provider, kind = kind == "entities" ? kind : "", token = receipt });
        if (response.GetProperty("adapterBuild").GetString() != Adapter.Build || response.GetProperty("token").GetString() != receipt)
            throw new InvalidOperationException("Editor choices adapter identity mismatch; install this server's adapter.");
        return (object)response;
    }, ct);

    internal Task<object> RefreshChoices(int processId, NativeWorkbench.VerificationScope verification, CancellationToken ct) => Run(token =>
    {
        var elapsed = Stopwatch.StartNew();
        using var process = SelectProcess();
        if (process.Id != processId) throw new InvalidOperationException("Workbench process changed; enable choices for the intended process again.");
        var windows = Windows(process.Id);
        var editor = windows.SingleOrDefault(w => w.Current.AutomationId == "Arma4WorkbenchApp.worldEditorMain");
        if (editor is null || windows.Any(IsModal) || windows.Any(w => !w.Current.IsEnabled))
            return new { state = "waiting_for_editor" };
        var port = configuration.Workbench?.RuntimePort ?? throw new InvalidOperationException("Configure workbench.runtimePort and install the editor adapter.");
        var window = editor.Current.NativeWindowHandle;
        var observed = (NativeWorkbench.ChoicesResult)NativeWorkbench.Execute(process, token,
            choices: new(window), verification: verification);
        int updated = 0;
        foreach (var group in observed.Controls.GroupBy(c => c.Provider))
        {
            if (!Regex.IsMatch(group.Key, "^[A-Za-z_][A-Za-z0-9_]{0,95}$"))
                throw new InvalidOperationException("Invalid provider identifier in dynamic choice metadata.");
            RuntimeNet.VerifyListener(port, process.Id);
            var receipt = Guid.NewGuid().ToString("N");
            var response = RuntimeNet.Call(port, new { APIFunc = "RST_EditorChoices", provider = group.Key, token = receipt });
            if (response.GetProperty("adapterBuild").GetString() != Adapter.Build || response.GetProperty("token").GetString() != receipt)
                throw new InvalidOperationException("Editor choices adapter identity mismatch; install this server's adapter.");
            var state = response.GetProperty("state").GetString();
            if (state == "world_unavailable") return new { state = "waiting_for_editor" };
            if (state != "ready") throw new InvalidOperationException("Choice provider " + group.Key + ": " + state);
            // JsonApiStruct omits registered empty arrays. A ready response
            // without values therefore means the provider found no sources.
            var supplied = response.TryGetProperty("values", out var rawValues)
                ? rawValues.EnumerateArray().Select(v => v.GetString() ?? "") : [];
            var values = supplied
                .Where(v => v.Length != 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            foreach (var control in group)
            {
                var items = new List<NativeWorkbench.Choice> { new("(None)", "", NativeWorkbench.ChoicesPrefix + group.Key) };
                items.AddRange(values.Select(v => new NativeWorkbench.Choice(v, v)));
                if (control.Value.Length != 0 && !values.Contains(control.Value, StringComparer.Ordinal))
                    items.Add(new(control.Value + " (not found)", control.Value, "The saved value has no source in this world."));
                var result = (NativeWorkbench.ChoicesResult)NativeWorkbench.Execute(process, token,
                    choices: new(window, control.Handle, group.Key, control.Value, items.ToArray()), verification: verification);
                updated += result.Updated;
            }
        }
        return new { state = "active", controls = observed.Controls.Length, updated, elapsedMs = elapsed.ElapsedMilliseconds };
    }, ct);
}

// Explicit process-local opt in. Each editor's refresh stops on errors/uncertain outcomes;
// it does not keep retrying failed native writes or substitute another backend.
public sealed class WorkbenchChoices(WorkbenchInstances instances, ILogger<WorkbenchChoices> logger) : BackgroundService
{
    private sealed class Entry : IDisposable
    {
        public object Status = new { state = "starting" };
        public bool Active = true;
        public Task Work = Task.CompletedTask;
        public readonly NativeWorkbench.VerificationScope Verification = new();
        public void Dispose() => Verification.Dispose();
    }
    private readonly Dictionary<int, Entry> entries = [];
    private readonly object stateLock = new();
    public object Configure(string action, int pid)
    {
        lock (stateLock)
        {
            if (action is not ("enable" or "disable" or "status")) throw new ArgumentException("action must be enable, disable or status.");
            if (action == "enable")
            {
                if (pid <= 0) throw new ArgumentException("Choose the current Workbench processId.");
                if (!entries.TryGetValue(pid, out var current) || !current.Active) entries[pid] = new Entry { Status = new { state = "starting", processId = pid } };
            }
            else if (action == "disable")
                foreach (var entry in entries.Where(e => pid <= 0 || e.Key == pid).Select(e => e.Value))
                { entry.Active = false; entry.Status = new { state = "disabled" }; }
            if (pid > 0) return entries.TryGetValue(pid, out var selected) ? selected.Status : new { state = "disabled" };
            var active = entries.Where(e => e.Value.Active).ToArray();
            return active.Length switch
            {
                0 => entries.Count == 1 ? entries.Values.Single().Status : new { state = "disabled" },
                1 => active[0].Value.Status,
                _ => new { state = "several", editors = active.Select(e => new { processId = e.Key, status = e.Value.Status }).ToArray() }
            };
        }
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var running = new List<Entry>();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(1000, stoppingToken);
                lock (stateLock)
                {
                    foreach (var done in running.Where(e => e.Work.IsCompleted && !e.Active).ToArray()) { done.Dispose(); running.Remove(done); }
                    foreach (var (pid, entry) in entries.Where(e => e.Value.Active && e.Value.Work.IsCompleted))
                    {
                        if (!running.Contains(entry)) running.Add(entry);
                        entry.Work = Refresh(pid, entry, stoppingToken);
                    }
                }
            }
        }
        finally
        {
            await Task.WhenAll(running.Select(e => e.Work));
            foreach (var entry in running) entry.Dispose();
        }
    }
    private async Task Refresh(int pid, Entry entry, CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            var result = await instances.Session(pid).RefreshChoices(pid, entry.Verification, stoppingToken);
            lock (stateLock) { if (entry.Active) entry.Status = result; }
        }
        catch (WorkbenchBusyException) { /* Known refusal before dispatch; wait for idle. */ }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (stateLock)
            {
                if (entry.Active)
                {
                    entry.Active = false;
                    entry.Status = new { state = "unavailable", processId = pid, error = ex.Message };
                }
            }
            logger.LogWarning("Dynamic choices stopped for process {ProcessId}: {Reason}", pid, ex.Message);
        }
    }
}

[McpServerToolType]
public sealed class WorkbenchChoicesTools(WorkbenchChoices choices, WorkbenchInstances instances)
{
    [McpServerTool(Name = "workbench_reference_choices", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read the choices an editor reference provider offers. kind=values returns names; entities returns parallel entityIds/entityNames/entityLabels, including unnamed entities. Edit mode only. Changes nothing. Check IDs and names again before a later edit; labels are not serialized references.")]
    public Task<object> Read(int processId, string provider, CancellationToken cancellationToken, string kind = "values") =>
        instances.Session(processId).ReadReferenceChoices(processId, provider, kind, cancellationToken);

    [McpServerTool(Name = "workbench_dynamic_choices", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("action=status|enable|disable: automatic inline choices for marked string combos; requires installed editor adapter. Refreshes live providers every second, changes no saved properties; stops on error. processId selects one editor; omit it to read or disable all.")]
    public object Configure(string action = "status", int processId = 0) => choices.Configure(action, processId);
}
