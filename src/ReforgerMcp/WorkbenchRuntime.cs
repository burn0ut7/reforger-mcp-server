using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

public sealed partial class WorkbenchSession
{
    internal Task<object> Runtime(string action, int processId, string? entityName,
        string? componentType, string? method, CancellationToken ct, int offset = 0, int limit = 32,
        JsonElement[]? arguments = null, string returnType = "void", bool details = false)
    {
        var callCode = ValidateRuntime(action, processId, entityName, componentType, method, offset, limit, arguments, returnType);
        object Execute(CancellationToken token) => ExecuteRuntime(action, processId, entityName, componentType, method, token, offset, limit, arguments, returnType, details, callCode);
        return Start(action is "call" ? token => Logged(false, () => Execute(token)) : Execute, ct);
    }

    private const int DefaultUntilMs = 10_000;

    // Runs in order within one operation and stops at the first call that did not complete, so a later
    // call never acts on an unknown state. Every completed result is returned either way.
    internal Task<object> RuntimeBatch(int processId, RuntimeBatchCall[] calls, CancellationToken ct)
    {
        if (calls.Length is < 1 or > 16) throw new ArgumentException("calls must contain 1-16 items.");
        var code = calls.Select(c => ValidateRuntime("call", processId, c.EntityName, c.ComponentType, c.Method, 0, 32, c.Arguments, c.ReturnType)).ToArray();
        if (calls.Any(c => c.WaitMs is < 0 or > 30_000)) throw new ArgumentException("waitMs must be 0-30000.");
        if (calls.Any(c => c.Until is not null && c.ReturnType == "void")) throw new ArgumentException("until compares the returned value, so it needs a returnType.");
        // Each step waits at most as long as it says; the sum must leave time for the calls themselves.
        if (calls.Sum(c => c.WaitMs ?? (c.Until is null ? 0 : DefaultUntilMs)) > 150_000) throw new ArgumentException("The waits of one batch may add up to 150 seconds.");
        var until = calls.Select(c => c.Until is null ? null : new Regex(c.Until, RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)).ToArray();
        return Start(token => Logged(false, () =>
        {
            var results = new List<object?>();
            for (int i = 0; i < calls.Length; i++)
            {
                var call = calls[i];
                string failure;
                try
                {
                    token.ThrowIfCancellationRequested();
                    var watch = Stopwatch.StartNew();
                    var limit = call.WaitMs ?? DefaultUntilMs;
                    RuntimeResult result;
                    bool matched;
                    while (true)
                    {
                        result = ExecuteRuntime("call", processId, call.EntityName, call.ComponentType, call.Method, token, 0, 32, call.Arguments, call.ReturnType, false, code[i]);
                        matched = until[i] is null || result.Returned is { } value && until[i]!.IsMatch(value.ToString());
                        if (matched || result.State != "invoked" || watch.ElapsedMilliseconds >= limit) break;
                        Thread.Sleep(Math.Min(250, Math.Max(1, limit - (int)watch.ElapsedMilliseconds)));
                    }
                    if (result.State == "invoked" && matched)
                    {
                        results.Add(call.ReturnType == "void" ? "done" : result.Returned);
                        if (until[i] is null && call.WaitMs is { } pause) Thread.Sleep(pause);
                        continue;
                    }
                    if (!matched && result.State == "invoked")
                        return new { state = "timed_out", processId, results, failedCall = i, method = call.Method, error = $"The result did not match until within {limit} ms.", lastResult = result.Returned, notRun = calls.Length - i - 1 };
                    failure = result.State;
                    if (result.Adapter.TryGetProperty("error", out var message) && message.ValueKind == JsonValueKind.String && message.GetString() is { Length: > 0 } text) failure += ": " + text;
                }
                catch (Exception ex) when (i > 0) { failure = ex.Message; } // The first failure has no results to keep.
                return new { state = "stopped", processId, results, failedCall = i, method = call.Method, error = failure, notRun = calls.Length - i - 1 };
            }
            return new { state = "invoked", processId, results };
        }), ct);
    }

    private static string? ValidateRuntime(string action, int processId, string? entityName, string? componentType, string? method,
        int offset, int limit, JsonElement[]? arguments, string returnType)
    {
        if (action is not ("status" or "prepare" or "inspect" or "call")) throw new ArgumentException("Invalid runtime action.");
        if (action == "inspect" && (string.IsNullOrWhiteSpace(entityName) || Encoding.UTF8.GetByteCount(entityName) > 240 ||
            entityName.Any(char.IsControl) || offset < 0 || offset > int.MaxValue - 64 || limit is < 1 or > 64 ||
            (componentType is not null && !Regex.IsMatch(componentType, "^[A-Za-z_][A-Za-z0-9_]{0,95}$"))))
            throw new ArgumentException("Inspection requires an entity name (at most 240 UTF-8 bytes), optional component type identifier, nonnegative offset and limit 1-64.");
        if (processId <= 0) throw new ArgumentException("processId must come from workbench_status.");
        if (action is "prepare" or "call")
        {
            if (string.IsNullOrWhiteSpace(entityName) || Encoding.UTF8.GetByteCount(entityName) > 240 || entityName.Any(char.IsControl))
                throw new ArgumentException("entityName must contain 1-240 UTF-8 bytes without control characters.");
            foreach (var identifier in new[] { componentType, method })
                if (identifier is null || !Regex.IsMatch(identifier, "^[A-Za-z_][A-Za-z0-9_]{0,95}$"))
                    throw new ArgumentException("componentType and method must be identifiers of 1-96 ASCII letters, digits or underscores.");
        }
        return action is "prepare" or "call" ? RuntimeCall.Build(method!, arguments, returnType) : null;
    }

    private RuntimeResult ExecuteRuntime(string action, int processId, string? entityName, string? componentType, string? method,
        CancellationToken token, int offset, int limit, JsonElement[]? arguments, string returnType, bool details, string? callCode)
    {
        var port = configuration.Workbench?.RuntimePort ?? throw new InvalidOperationException(
            "Runtime adapter is not configured. Set workbench.runtimePort to the editor port and use workbench_runtime_setup(action=install). No alternate executor is used.");
        using var process = SelectProcess();
        if (process.Id != processId) throw new InvalidOperationException("Workbench process changed.");
        var receipt = "r" + Guid.NewGuid().ToString("N");
        var activity = new RuntimeActivity(action, receipt, entityName ?? "", componentType ?? "", method ?? "", returnType,
            arguments?.Select(a => RuntimeCall.Typed(a).GetProperty("type").GetString()!).ToArray() ?? []);
        var watch = Stopwatch.StartNew();
        var trace = action is "prepare" or "call";
        if (trace) ToolActivityLog.RecordRuntime(activity);
        try
        {
            // A window that closes while it is read throws; nothing has been sent yet, so read again once.
            bool Obstructed()
            {
                var windows = Windows(process.Id);
                RequiredWindow(windows, ResourceManager);
                return windows.Any(IsModal) || windows.Any(w => !w.Current.IsEnabled);
            }
            bool obstructed;
            try { obstructed = Obstructed(); }
            catch (Exception ex) when (ex is System.Windows.Automation.ElementNotAvailableException or System.Runtime.InteropServices.COMException)
            { Thread.Sleep(50); obstructed = Obstructed(); }
            if (obstructed) throw Blocked(process, "Resolve editor dialogs before runtime access.");
            RuntimeNet.VerifyListener(port, process.Id);
            token.ThrowIfCancellationRequested();
            activity = activity with { Dispatch = "sent_outcome_unknown" };
            var response = RuntimeNet.Call(port, new { APIFunc = "RST_Runtime", protocol = 2, action, token = receipt, entityName, componentType, method, offset, limit, callCode });
            if (response.ValueKind != JsonValueKind.Object || !response.TryGetProperty("protocol", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var protocol) || protocol != 2 ||
                !response.TryGetProperty("adapterBuild", out var build) || build.ValueKind != JsonValueKind.String || build.GetString() != RuntimeAdapter.Build ||
                !response.TryGetProperty("token", out var echoed) || echoed.ValueKind != JsonValueKind.String || echoed.GetString() != receipt ||
                !response.TryGetProperty("state", out var stateValue) || stateValue.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException("Runtime adapter build/protocol/receipt mismatch; outcome unknown. Do not replay. Inspect workbench_runtime_setup status.");
            var state = stateValue.GetString();
            if (state is not ("playing" or "not_playing" or "prepared" or "entity_missing" or "unsupported_component" or
                "component_missing_or_ambiguous" or "invalid_request" or "compile_rejected" or "stale_target" or "invoked" or "call_failed" or "incompatible_protocol" or "observed"))
                throw new InvalidOperationException("Unrecognized runtime response; outcome unknown. Do not replay.");
            JsonElement? returned = null;
            if (action == "call" && state == "invoked")
            {
                if (!response.TryGetProperty("resultJson", out var payload) || payload.ValueKind != JsonValueKind.String)
                    throw new InvalidOperationException("Runtime invocation result missing; outcome unknown. Do not replay.");
                using var parsed = JsonDocument.Parse(payload.GetString()!);
                if (!parsed.RootElement.TryGetProperty("called", out var called) || called.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidOperationException("Runtime invocation result malformed; outcome unknown. Do not replay.");
                if (!called.GetBoolean()) state = "call_failed";
                else if (returnType != "void") returned = parsed.RootElement.GetProperty("value").Clone();
            }
            int? Timing(string name) => response.TryGetProperty(name, out var value) && value.TryGetInt32(out var ms) && ms >= 0 ? ms : null;
            // JsonApiStruct RegV encodes Enforce bool fields as numeric 0/1.
            bool? attempted = response.TryGetProperty("invocationAttempted", out var attempt)
                ? attempt.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Number when attempt.TryGetInt32(out var flag) && flag is 0 or 1 => flag == 1,
                    _ => throw new InvalidOperationException("Invalid runtime invocation flag; outcome unknown. Do not replay.")
                } : null;
            activity = activity with { State = state!, Dispatch = "returned", InvocationAttempted = attempted,
                PrepareMs = Timing("prepareMs"), CompileMs = Timing("compileMs"), InvokeMs = Timing("invokeMs"),
                ElapsedMs = watch.Elapsed.TotalMilliseconds };
            return new RuntimeResult(state!, process.Id,
                receipt, action is "prepare" or "call" ? returnType : null, returned, attempted,
                new { prepareMs = activity.PrepareMs, compileMs = activity.CompileMs, invokeMs = activity.InvokeMs, serverMs = activity.ElapsedMs },
                watch.ElapsedMilliseconds, response,
                action == "inspect"
                    ? "Live embedded Play observation. Components are ScriptComponent-derived; reflected primitive fields only, not properties/getters or an atomic multi-request snapshot. Unsupported values remain explicit."
                    : "Embedded Workbench Play only. Invoked means the synchronous named call returned true; inspect logs and gameplay state for script exceptions/deferred effects. Return values use the requested compiler-checked type; void explicitly discards results. Never replay an uncertain call.", details);
        }
        catch (Exception ex)
        {
            activity = activity with { State = activity.Dispatch == "sent_outcome_unknown" ? "uncertain" : "rejected",
                ErrorType = ex.GetType().Name };
            throw;
        }
        finally
        {
            if (trace) ToolActivityLog.RecordRuntime(activity with { ElapsedMs = watch.Elapsed.TotalMilliseconds });
        }
    }
}

public sealed record RuntimeBatchCall(string Method, string? EntityName = null, string? ComponentType = null, JsonElement[]? Arguments = null, string ReturnType = "void",
    [property: Description("Pause after this call, or with until the longest wait for a match (default 10000); 0-30000.")] int? WaitMs = null,
    [property: Description("Regex. Repeats the call until its returned value matches. Only for methods that are safe to repeat.")] string? Until = null);

// Kept in the existing bounded operation history. Presentation never calls the engine.
internal sealed record RuntimeResult(string State, int ProcessId, string Receipt,
    string? ReturnType, JsonElement? Returned, bool? InvocationAttempted, object Timings,
    long ElapsedMs, JsonElement Adapter, string Scope, bool Details, System.Text.Json.Nodes.JsonNode? Log = null)
{
    internal object Present(string operationId, bool details = false)
    {
        if (!details && !Details && State is ("playing" or "not_playing" or "prepared"))
            return new { state = State, processId = ProcessId, operationId, world = Adapter.TryGetProperty("world", out var world) && world.GetString() is { Length: > 0 } name ? name : null };
        if (!details && !Details && State != "invoked") return ToolOutput.RuntimeObservation(Adapter, State, ProcessId, operationId, InvocationAttempted, Log);
        if (details || Details)
            return new
            {
                state = State, processId = ProcessId, operationId, receipt = Receipt,
                returnType = ReturnType, returned = Returned, invocationAttempted = InvocationAttempted,
                timings = Timings, elapsedMs = ElapsedMs, adapter = Adapter, scope = Scope, log = Log?.DeepClone()
            };
        return new
        {
            state = State, processId = ProcessId, operationId, returned = Returned, elapsedMs = ElapsedMs, log = Log?.DeepClone()
        };
    }
}

[McpServerToolType]
public sealed class WorkbenchRuntimeTools(WorkbenchInstances instances)
{
    private static async Task<object> Report(Func<Task<object>> operation)
    {
        try { return await operation(); }
        catch (Exception e) when (e is not (McpException or OperationCanceledException)) { throw new McpException(e.Message); }
    }
    [McpServerTool(Name = "workbench_runtime_inspect", ReadOnly = true, OpenWorld = false)]
    [Description("Without entityName: whether embedded Play is running, and in which world. With entityName: list its script components, or the primitive fields of componentType. Editor Play only, not separate servers or clients.")]
    public Task<object> Inspect(int processId, string? entityName = null, string? componentType = null, int offset = 0, int limit = 32,
        CancellationToken cancellationToken = default)
        => Report(() => entityName is null && componentType is not null ? throw new ArgumentException("componentType requires entityName.")
            : instances.Session(processId).Runtime(entityName is null ? "status" : "inspect", processId, entityName, componentType, null, cancellationToken, offset, limit));

    [McpServerTool(Name = "workbench_runtime_call", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [Description("Validate and run public component methods in embedded Play: one method, or calls (1-16) in order until one fails. Items omit entityName/componentType to use the outer ones; waitMs pauses between steps and until repeats a call until its result matches, so a whole test sequence is one call. results lists return values. log holds script output and errors written during the call, and nextLine for log_wait. out/inout values are not returned. validateOnly checks one method without running it. Running code cannot be cancelled.")]
    public Task<object> Call(int processId, string? entityName = null, string? componentType = null, string? method = null, [Description("All declared arguments, including optional ones; max 9. Plain values (5, 1.5, true, \"text\", [x,y,z]), or {type,value} with type=int|float|bool|string|vector, needed for a whole-number float. Inputs only.")] JsonElement[]? arguments = null,
        [Description("int|float|bool|string|vector|void; void discards result. Objects/arrays unsupported.")] string returnType = "void", RuntimeBatchCall[]? calls = null, bool details = false, bool validateOnly = false, CancellationToken cancellationToken = default)
        => Report(() =>
        {
            if ((method is null) == (calls is null)) throw new ArgumentException("Supply either method or calls.");
            if (calls is null) return instances.Session(processId).Runtime(validateOnly ? "prepare" : "call", processId, entityName, componentType, method, cancellationToken, arguments: arguments, returnType: returnType, details: details);
            if (arguments is not null || returnType != "void" || details || validateOnly) throw new ArgumentException("arguments and returnType belong inside calls; details and validateOnly apply to one method.");
            return instances.Session(processId).RuntimeBatch(processId,
                [.. calls.Select(c => c with { EntityName = c.EntityName ?? entityName, ComponentType = c.ComponentType ?? componentType })], cancellationToken);
        });
}
