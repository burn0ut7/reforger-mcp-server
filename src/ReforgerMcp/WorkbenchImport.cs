using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Automation;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

// Imports source files through Resource Manager, as "Register and Import" and "Reimport resource" do.
internal static class ImportFiles
{
    internal const int Limit = 32;
    internal sealed record Source(string Root, string File)
    {
        internal string FullPath => Root + File;
        internal bool Registered => System.IO.File.Exists((Output ?? FullPath) + ".meta");
        // What the import writes beside the source. Null: the game reads the source itself, such as .wav.
        internal string? Output => Path.GetExtension(File).ToLowerInvariant() switch
        {
            ".fbx" => Path.ChangeExtension(FullPath, ".xob"),
            ".tif" or ".tiff" or ".png" or ".tga" or ".dds" or ".jpg" or ".hdr" => Path.ChangeExtension(FullPath, ".edds"),
            _ => null
        };
    }

    // The addon is the nearest folder above the file that has a .gproj.
    internal static Source Resolve(string file, string? project)
    {
        if (string.IsNullOrWhiteSpace(file) || file.Contains('"') || file.Any(char.IsControl)) throw new ArgumentException("files must be paths.");
        if (!Path.IsPathFullyQualified(file))
            file = Path.Combine(Path.GetDirectoryName(project) ?? throw new ArgumentException("Pass absolute paths for an editor without an instance name."), file);
        file = Path.GetFullPath(file);
        if (!File.Exists(file)) throw new ArgumentException("File not found: " + file);
        if (Path.GetExtension(file).ToLowerInvariant() is ".meta" or ".xob" or ".edds") throw new ArgumentException("Pass the source file, not its import result: " + file);
        for (var folder = Path.GetDirectoryName(file); folder is not null; folder = Path.GetDirectoryName(folder))
            if (Directory.EnumerateFiles(folder, "*.gproj").Any())
            {
                var root = folder.Replace('\\', '/').TrimEnd('/') + "/";
                return new(root, file.Replace('\\', '/')[root.Length..]);
            }
        throw new ArgumentException("Not inside an addon folder with a .gproj: " + file);
    }
}

public sealed partial class WorkbenchSession
{
    private const int ImportSeconds = 170;
    private const int BuildSeconds = 60;
    private static readonly string[] ImportDialogs = ["Register Resource File(s)", "Reimport resource"];

    internal Task<object> Import(int processId, string[] files, string fbx, CancellationToken ct)
    {
        if (fbx is not ("model" or "animation")) throw new ArgumentException("fbx must be model or animation.");
        if (files.Length is < 1 or > ImportFiles.Limit) throw new ArgumentException($"files must contain 1-{ImportFiles.Limit} paths.");
        if (Adapter != RuntimeAdapter.Current)
            throw new InvalidOperationException("This editor predates file import. Use workbench_runtime_setup(action=install) when safe to reload.");
        var sources = files.Select(f => ImportFiles.Resolve(f, Managed?.ProjectPath)).DistinctBy(s => s.FullPath, StringComparer.OrdinalIgnoreCase).ToArray();
        return Start(token =>
        {
            var port = configuration.Workbench?.RuntimePort ?? throw new InvalidOperationException("Configure workbench.runtimePort and install the profile adapter.");
            using var process = SelectProcess();
            if (process.Id != processId) throw new InvalidOperationException("Workbench process changed.");
            if (Windows(process.Id) is var open && (open.Any(IsModal) || open.Any(w => !w.Current.IsEnabled))) throw Blocked(process, "Resolve editor dialogs before importing.");
            RuntimeNet.VerifyListener(port, processId);
            var watch = Stopwatch.StartNew();
            var results = new System.Text.Json.Nodes.JsonArray();
            var failed = 0;
            windows.Answered = ImportDialogs;
            for (var i = 0; i < sources.Length; i++)
            {
                var left = ImportSeconds - (int)watch.Elapsed.TotalSeconds;
                if (left < 15) return new { state = "stopped", processId, results, reason = "Time is up.", notStarted = sources[i..].Select(s => s.File) };
                token.ThrowIfCancellationRequested();
                var source = sources[i];
                var log = Follower(process);
                var before = Written(source.Output);
                var registered = source.Registered;
                var receipt = Guid.NewGuid().ToString("N");
                var call = Task.Run(() => RuntimeNet.Call(port, new { APIFunc = "RST_Import", token = receipt, build = RuntimeAdapter.Build, action = registered ? "rebuild" : "register", root = source.Root, file = source.File }, left));
                var messages = new HashSet<string>();
                while (Task.WaitAny([call], 200) < 0) AnswerImportDialogs(processId, fbx, messages);
                var reply = call.GetAwaiter().GetResult();
                var state = reply.TryGetProperty("state", out var s) ? s.GetString() : null;
                if (state is null or "adapter_mismatch" || reply.GetProperty("token").GetString() != receipt)
                    throw new InvalidOperationException("The editor runs an older adapter. Call workbench_runtime_setup(action=\"install\") once, then import again.");
                // Workbench builds in the background after it answered.
                var lines = new List<LogEvent>();
                var built = Stopwatch.StartNew();
                while (true)
                {
                    lines.AddRange(log?.Drain() ?? []);
                    if (state != "done" || source.Output is null || Finished(source.Output, before) || messages.Count > 0 || built.Elapsed.TotalSeconds > BuildSeconds) break;
                    Thread.Sleep(100);
                    if (built.ElapsedMilliseconds > 500) AnswerImportDialogs(processId, fbx, messages);
                }
                var problems = messages.Concat(lines.Where(e => e.Severity is "error" or "warning" && e.Category != "SCRIPT").Select(e => e.ToString())).Distinct().ToArray();
                var ok = state == "done" && reply.GetProperty("resource").GetString() is { Length: > 0 } && (source.Output is null || Written(source.Output) > before);
                if (!ok) failed++;
                results.Add((System.Text.Json.Nodes.JsonNode)ToolOutput.Compact(new
                {
                    file = source.File, state = ok ? registered ? "reimported" : "imported" : state == "refused" ? "refused" : "failed",
                    resource = reply.GetProperty("resource").GetString() is { Length: > 0 } name ? name : null,
                    output = ok && source.Output is not null ? Path.GetFileName(source.Output) : null,
                    log = problems.Length > 0 ? problems.Take(10) : null
                }));
            }
            return new { state = failed == 0 ? "imported" : "import_failed", processId, results, elapsedMs = watch.ElapsedMilliseconds };
        }, ct);
    }

    // Workbench asks what a new .fbx contains and reports failures in message boxes. Their text goes into messages.
    private static void AnswerImportDialogs(int processId, string fbx, HashSet<string> messages)
    {
        try
        {
            foreach (var dialog in Windows(processId).Where(w => ImportDialogs.Contains(w.Current.Name)))
                if (!Press(dialog, fbx == "model" ? "as Model" : "as Animation"))
                {
                    foreach (AutomationElement text in dialog.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)))
                        if (text.Current.Name is { Length: > 0 } message) messages.Add(message);
                    Press(dialog, "OK");
                }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException) { } // Opening or closing.
    }

    private LogFollower? Follower(Process process)
    {
        try { return new(logs.ProcessLog(process)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    private static bool Finished(string output, DateTime before)
    {
        if (Written(output) <= before) return false;
        try { using var file = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read); return file.Length > 0; }
        catch (IOException) { return false; } // Still being written.
    }

    private static DateTime Written(string? path) => path is not null && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
}

[McpServerToolType]
public sealed class WorkbenchImportTools(WorkbenchInstances instances)
{
    [McpServerTool(Name = "workbench_import", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Import source files (.fbx, .tif, .png, .wav, ...) of a loaded addon: registers new ones, which writes the .meta with a GUID, and imports registered ones again, for example after the source or its .meta settings changed. Paths are absolute or relative to the project of the editor. Returns per file the resource name to reference, the written .xob or .edds, and the log lines that explain a failure.")]
    public async Task<object> Import(int processId, string[] files, [Description("What a new .fbx contains if Workbench cannot tell: model or animation.")] string fbx = "model", CancellationToken cancellationToken = default)
    {
        try { return await instances.Session(processId).Import(processId, files, fbx, cancellationToken); }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException)) { throw new McpException(ex.Message); }
    }
}
