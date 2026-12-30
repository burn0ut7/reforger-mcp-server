using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

internal sealed record ScriptResult(string State, string Reason)
{
    public bool RequiresFullCheck => State is not ("passed" or "failed");
    public string? ProjectPath { get; init; }
    public string? Configuration { get; init; }
    public string? Revision { get; init; }
    public string? BaselineRevision { get; init; }
    public string? FilePath { get; init; }
    public string? Method { get; init; }
    public bool? Modded { get; init; }
    public int? ScriptCount { get; init; }
    public string[]? Projects { get; init; }
    public string? WorkerId { get; init; }
    public string? Engine { get; init; }
    public ScriptMemory? Memory { get; init; }
    public Validation? Validation { get; init; }
    public ScriptDiagnostic? PreviewDiagnostic { get; init; }
    public long ElapsedMs { get; init; }
    public long? StartupMs { get; init; }
    public long? CompilerMs { get; init; }

    // Repeated edit calls should not feed hundreds of baseline warnings and process
    // details into an assistant's context. Keep the verdict and actionable errors.
    internal object Compact() => new
    {
        State, RequiresFullCheck, ElapsedMs,
        Reason = State is "passed" or "failed" or "preview" or "prepared" ? null : Reason,
        Method, PreviewDiagnostic,
        WorkerId = State == "preview" ? null : WorkerId,
        Configuration = Validation is null ? null : Configuration,
        Validation = Validation is null ? null : new
        {
            Validation.Errors, Validation.Warnings,
            Diagnostics = Validation.Errors == 0 ? null :
                Validation.Diagnostics.Where(d => d.Severity == "error").Take(5).ToArray()
        }
    };
}

public sealed class ScriptChecks(Configuration configuration) : BackgroundService
{
    internal readonly ScriptWorkerPool Pool = new(configuration);
    private readonly CancellationTokenSource shutdown = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try { while (await timer.WaitForNextTickAsync(stoppingToken)) Pool.Reap(); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await shutdown.CancelAsync();
        await base.StopAsync(cancellationToken);
        await Pool.Stop();
    }

    public override void Dispose()
    {
        shutdown.Cancel();
        Pool.Stop().GetAwaiter().GetResult();
        base.Dispose();
    }

    internal async Task<ScriptResult> Check(string projectPath, string mode, string? filePath, string target,
        string[]? dependencyPaths, string? expectedRevision, int maxDiagnostics, CancellationToken cancellationToken,
        bool warmFull = false, bool details = true)
    {
        var watch = Stopwatch.StartNew();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown.Token);
        var token = cancel.Token;
        ScriptInput? input = null;
        ScriptSnapshot? snapshot = null;
        string? file = null;
        long? startupMs = null, compilerMs = null;
        ScriptResult Result(string state, string reason, ScriptWorker? worker = null) => new(state, reason)
        {
            ProjectPath = input?.ProjectPath, Configuration = target, FilePath = file,
            Revision = snapshot?.Revision, ScriptCount = snapshot?.Count,
            Projects = details ? snapshot?.Projects.Select(p => p.Path).ToArray() : null,
            WorkerId = worker is { OneShot: false } ? worker.Id : null, Engine = worker?.Engine,
            Memory = details ? worker?.Memory() : null, ElapsedMs = watch.ElapsedMilliseconds,
            StartupMs = startupMs, CompilerMs = compilerMs
        };
        try
        {
            if (mode is not ("full" or "auto" or "prepare" or "preview")) throw new ArgumentException("mode must be full, auto, prepare or preview.");
            if (target is not ("PC" or "WORKBENCH") || (mode == "prepare" && target != "PC"))
                throw new ArgumentException("Use PC or WORKBENCH. Only PC edits support a preview baseline.");
            if (maxDiagnostics is < 1 or > 200) throw new ArgumentException("maxDiagnostics must be 1-200.");
            if (mode is "auto" or "preview" && string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("auto and preview require a saved filePath.");
            if (mode is "full" or "prepare" && filePath is not null) throw new ArgumentException("filePath only applies to preview or auto. Full checks always cover the selected configuration.");
            var config = configuration.Workbench ?? throw new InvalidOperationException("Workbench is not configured.");
            input = ScriptInput.Create(projectPath, dependencyPaths);
            file = filePath is null ? null : input.FilePath(filePath);
            ScriptSnapshot Read(ScriptChanges? cache = null) => ScriptSnapshot.Capture(input, config, token, cache, file);
            void Guard(ScriptSnapshot current)
            {
                if (expectedRevision is not null && !StringComparer.OrdinalIgnoreCase.Equals(expectedRevision, current.Revision))
                    throw new ScriptStaleException("The requested revision no longer matches the saved source graph.");
                if (file is not null)
                {
                    var saved = current.Files.FirstOrDefault(f => ScriptInput.Paths.Equals(f.Path, file));
                    if (saved is null || !saved.Relative.EndsWith(".c", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("filePath must be a saved .c file in this source graph. Use full without filePath for a deletion.");
                    if (target == "PC" && saved.Relative.StartsWith(@"Scripts\Workbench", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("Choose configuration=WORKBENCH for this editor script.");
                }
                if (target == "PC" && !current.Files.Any(f => f.Relative.EndsWith(".c", StringComparison.OrdinalIgnoreCase)
                    && !f.Relative.StartsWith(@"Scripts\Workbench", StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("No gameplay scripts are present. Choose configuration=WORKBENCH for editor scripts.");
            }
            void Verify(ScriptChanges? cache = null)
            {
                try
                {
                    if (Read(cache).Revision != snapshot!.Revision) throw new ScriptStaleException("Saved scripts or dependencies changed during the check.");
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    throw new ScriptStaleException("Could not recheck saved inputs: " + e.Message);
                }
            }
            async Task<ScriptWorker> Ensure(ScriptWorkerPool.Lease lease, string? onceConfiguration = null)
            {
                var before = lease.Worker;
                var time = Stopwatch.StartNew();
                var worker = await lease.Ensure(snapshot!, token, onceConfiguration);
                if (!ReferenceEquals(before, worker)) startupMs = time.ElapsedMilliseconds;
                return worker;
            }

            token.ThrowIfCancellationRequested();
            if (mode == "prepare")
            {
                using var lease = Pool.Rent(input, preview: true)!;
                snapshot = Read();
                Guard(snapshot);
                var worker = await Ensure(lease);
                try { Verify(); }
                catch { lease.Discard(); throw; }
                return Result("prepared", "Saved baseline loaded. Use preview for advisory method checks, or auto to allow a full validation.", worker)
                    with { BaselineRevision = snapshot.Revision };
            }

            string reason = mode == "full" ? "Explicit full validation." :
                target != "PC" ? "Editor scripts require full validation." : "No prepared preview baseline.";
            if (mode is "auto" or "preview" && target == "PC")
            {
                using var lease = Pool.Rent(input, preview: true, existingOnly: true);
                if (lease?.Worker is { } worker)
                {
                    if (!worker.Alive)
                    {
                        lease.Discard();
                        throw new ScriptCheckException("unavailable", "Preview process exited. Prepare a new baseline or use full.");
                    }
                    snapshot = Read(worker.Changes);
                    Guard(snapshot);
                    var baseline = worker.Snapshot;
                    var item = snapshot.Files.FirstOrDefault(x => ScriptInput.Paths.Equals(x.Path, file));
                    if (item is null || snapshot.Shape != baseline.Shape ||
                        !item.Relative.StartsWith(@"Scripts\Game\", StringComparison.OrdinalIgnoreCase))
                        reason = "The script set, manifest or module requires full validation.";
                    else if (snapshot.Files.Where((f, i) => f != item && f.Hash != baseline.Files[i].Hash).Any())
                        reason = "Other saved files differ from the prepared baseline.";
                    else
                    {
                        var original = baseline.Files.First(f => ScriptInput.Paths.Equals(f.Path, file));
                        if (ScriptMethod.Change(original.Bytes, item.Bytes) is not { } edit)
                            reason = "The change is outside a single supported method body or changes a super target.";
                        else
                        {
                            var key = (item.Path, edit.Method.Open);
                            var time = Stopwatch.StartNew();
                            try
                            {
                                if (!worker.Calibrated.Contains(key) && await worker.ProjectMethod(edit.Control, token))
                                    worker.Calibrated.Add(key);
                                if (!worker.Calibrated.Contains(key))
                                    reason = "The original method cannot be projected. Full validation is needed for this class.";
                                else if (!await worker.ProjectMethod(edit.Candidate, token))
                                {
                                    if (mode == "preview")
                                    {
                                        compilerMs = time.ElapsedMilliseconds;
                                        Verify(worker.Changes);
                                        return Result("needs_full", "Projected method rejected. Check the actual class with full.", worker)
                                            with { PreviewDiagnostic = worker.LastPreviewDiagnostic is { } d ? d with { Path = file } : null,
                                                Method = edit.Method.Owner + "." + edit.Method.Name, Modded = edit.Method.Modded,
                                                BaselineRevision = baseline.Revision };
                                    }
                                    reason = "The projected method was rejected. Confirming against the actual class.";
                                }
                                else
                                {
                                    compilerMs = time.ElapsedMilliseconds;
                                    Verify(worker.Changes);
                                    return Result("preview", "The projected method compiled. Run full to check the original class and all callers.", worker)
                                        with { Method = edit.Method.Owner + "." + edit.Method.Name, Modded = edit.Method.Modded,
                                            BaselineRevision = baseline.Revision };
                                }
                            }
                            catch (ScriptStaleException) { throw; }
                            catch { lease.Discard(); throw; }
                        }
                    }
                }
            }

            if (mode == "preview") return Result("needs_full", reason);
            using var full = Pool.Rent(input, preview: false)!;
            var current = Read();
            if (snapshot is not null && current.Revision != snapshot.Revision)
                throw new ScriptStaleException("Saved source changed between preview and full validation.");
            snapshot = current;
            Guard(snapshot);
            var validator = await Ensure(full, warmFull ? null : target);
            var engine = Stopwatch.StartNew();
            Validation validation;
            try { validation = await validator.Validate(snapshot, target, maxDiagnostics, token); }
            catch { full.Discard(); throw; }
            compilerMs = engine.ElapsedMilliseconds;
            Verify();
            return Result(validation.Success ? "passed" : "failed", reason, validator) with { Validation = validation };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (ScriptStaleException e) { return Result("stale", e.Message); }
        catch (ScriptCheckException e) { return Result(e.State, e.Message); }
        catch (ArgumentException e) { return Result("invalid", e.Message); }
        catch (InvalidDataException e) { return Result("unsupported", e.Message); }
        catch (Exception e) { return Result("unavailable", e.Message); }
    }
}

[McpServerToolType]
public sealed class ScriptCheckTools(ScriptChecks checks)
{
    [McpServerTool(Name = "script_check", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Checks saved scripts and declared dependencies in a private copy. full validates a configuration in visible Workbench then exits by default. prepare starts a diagnostic server with a visible console that can execute trusted addon initialization. preview checks one changed Game method against that baseline. It is advisory and can miss errors. auto permits full validation for other edits or rejected projections. Each request runs once. Load the real project in Workbench for final testing and Play. Warm workers expire after five idle minutes. Different checkouts run independently. Busy and capacity responses do not queue.")]
    public async Task<object> Check(
        [Description("Absolute path to a trusted source .gproj.")] string projectPath,
        [Description("full (default), prepare before editing, preview for a fast advisory check that never starts a full compile, or auto to allow full validation when a preview is insufficient.")] string mode = "full",
        [Description("For preview or auto, saved .c path, absolute or relative to the addon folder.")] string? filePath = null,
        [Description("PC or WORKBENCH. A pass covers only this configuration.")] string configuration = "PC",
        [Description("Exact .gproj paths for dependencies in other directories or duplicate GUIDs.")] string[]? dependencyPaths = null,
        [Description("Optional SHA-256 revision of all current saved inputs. A mismatch returns stale.")] string? expectedRevision = null,
        [Description("1-200 with details, errors first. The compact reply shows up to five errors and total counts.")] int maxDiagnostics = 20,
        [Description("Opt into a reusable full Workbench validator on a trusted network. Its native NET API listener can bind all IPv4 interfaces. Default false keeps the NET API disabled and exits after validation.")] bool warmFull = false,
        [Description("Include revision, project paths, engine, routing reason, warnings, memory and timing.")] bool details = false,
        CancellationToken cancellationToken = default)
    {
        var result = await checks.Check(projectPath, mode, filePath, configuration, dependencyPaths, expectedRevision, maxDiagnostics,
            cancellationToken, warmFull, details);
        return details ? result : result.Compact();
    }

    [McpServerTool(Name = "script_workers", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("status lists private compiler processes, per-checkout revisions, RAM, commit and busy state. release ends exactly one idle worker and discards its temporary copy. Authoring editors and original scripts are untouched.")]
    public object Workers(string action = "status", [Description("Worker ID returned by script_check, required for release.")] string? workerId = null)
    {
        if (action == "status") return checks.Pool.Status();
        if (action == "release" && !string.IsNullOrWhiteSpace(workerId)) return new { state = checks.Pool.Release(workerId), workerId };
        throw new ModelContextProtocol.McpException("Use status or release with a workerId.");
    }
}
