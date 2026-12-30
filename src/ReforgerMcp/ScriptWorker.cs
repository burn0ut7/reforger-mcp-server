using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace ReforgerMcp;

internal sealed record ScriptDiagnostic(string Severity, string? Path, int? Line, string? Addon, string Message);
internal sealed record Validation(bool Success, int Errors, int Warnings, ScriptDiagnostic[] Diagnostics);
internal sealed record ScriptMemory(int ProcessId, long WorkingSetBytes, long PrivateBytes, long PeakWorkingSetBytes,
    long? SampledPeakPrivateBytes = null, bool Exited = false);

// A worker belongs to one source graph and is exclusively leased during every operation.
// The job object, not a PID or a window, owns the lifetime of this one child process.
internal sealed class ScriptWorker : IDisposable
{
    private static readonly ConcurrentDictionary<int, long> Owned = new();
    private readonly SafeFileHandle job;
    private Process process = null!;
    private readonly string root, addons, profile, stock;
    private readonly ProcessStartInfo start;
    private readonly int port;
    private int sequence;
    private ScriptMemory? finalMemory;
    private string? consoleLog;
    internal ScriptDiagnostic? LastPreviewDiagnostic { get; private set; }
    private readonly string? onceConfiguration;
    internal bool OneShot => onceConfiguration is not null;
    internal string Engine => Preview ? "diagnostic" : OneShot ? "workbench-cli" : "workbench-net";
    private bool started, created, disposed;
    internal readonly bool Preview;
    internal readonly string Id = Guid.NewGuid().ToString("N");
    internal ScriptSnapshot Snapshot { get; private set; }
    internal readonly HashSet<(string File, int Offset)> Calibrated = [];
    internal ScriptChanges? Changes { get; private set; }
    internal bool Alive => started && !disposed && !process.HasExited;
    internal string DirectoryPath => root;
    internal static bool Owns(Process candidate) => Owned.TryGetValue(candidate.Id, out var ticks)
        && candidate.StartTime.ToUniversalTime().Ticks == ticks;

    internal ScriptWorker(Configuration configuration, ScriptSnapshot snapshot, bool preview, string? onceConfiguration = null)
    {
        Snapshot = snapshot;
        Preview = preview;
        this.onceConfiguration = onceConfiguration;
        var config = configuration.Workbench ?? throw new InvalidOperationException("Workbench is not configured.");
        root = Path.Combine(configuration.DataDirectory, "script-checks", Id);
        addons = Path.Combine(root, "addons");
        profile = Path.Combine(root, "profile");
        var exe = preview ? TestServer.Executable(config) : config.Executable;
        var folder = Path.GetDirectoryName(exe)!;
        stock = preview ? Path.Combine(folder, "addons") :
            configuration.PakDirectories.GetValueOrDefault("game") ??
            config.AddonDirectories.FirstOrDefault(p => File.Exists(Path.Combine(p, "data", "ArmaReforger.gproj"))) ??
            throw new InvalidOperationException("Configure the stock game addons directory.");
        if (!File.Exists(Path.Combine(stock, "data", "ArmaReforger.gproj")) || !File.Exists(Path.Combine(stock, "core", "core.gproj")))
            throw new InvalidOperationException("Missing game or core project in " + stock);
        if (stock.Contains(',') || root.Contains(',')) throw new InvalidOperationException("Addon search directories cannot contain commas.");
        using var socket = new Socket(AddressFamily.InterNetwork, preview ? SocketType.Dgram : SocketType.Stream,
            preview ? ProtocolType.Udp : ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        port = ((IPEndPoint)socket.LocalEndPoint!).Port;
        start = new(exe) { UseShellExecute = false, WorkingDirectory = folder };
        foreach (var arg in new[] { "-gproj", snapshot.Main(addons), "-addonsDir", stock + "," + addons, "-profile", root })
            start.ArgumentList.Add(arg);
        string[] options = preview
            ? ["-nothrow", "-addr", "127.0.0.1:" + port, "-maxFPS", "60", "-RST_ScriptPreview"]
            : ["-forcesettings", Path.Combine(root, "settings.ini"), "-noSplash", "-noGameScriptsOnInit"];
        foreach (var arg in options) start.ArgumentList.Add(arg);
        if (OneShot)
            foreach (var arg in new[] { "-wbModule=ScriptEditor", "-run", "-validate=" + onceConfiguration })
                start.ArgumentList.Add(arg);
        start.Environment["TEMP"] = start.Environment["TMP"] = Path.Combine(root, "temp");
        job = ProcessFamily.Create();
    }

    internal async Task Start(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(root)) throw new IOException("Worker directory already exists.");
        Directory.CreateDirectory(addons);
        created = true;
        Directory.CreateDirectory(Path.Combine(root, "temp"));
        Directory.CreateDirectory(profile);
        Snapshot.Stage(addons, null, manifestsOnly: !Preview && !OneShot);
        if (Preview)
        {
            Changes = new ScriptChanges(Snapshot);
            Directory.CreateDirectory(Path.Combine(profile, "Source"));
            var path = Path.Combine(Path.GetDirectoryName(Snapshot.Main(addons))!, "Scripts", "Game", "RST_ScriptCheck.c");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var script = typeof(ScriptWorker).Assembly.GetManifestResourceStream("ReforgerMcp.ScriptCheck")
                ?? throw new InvalidOperationException("Missing embedded preview worker.");
            using var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            script.CopyTo(destination);
        }
        else
        {
            // Boot on manifests only. This keeps even a broken first edit diagnosable via ValidateScripts.
            // Qt resets an INI that has no matching version, including its NET API port.
            var qt = FileVersionInfo.GetVersionInfo(Path.Combine(start.WorkingDirectory, "Qt6Core.dll"));
            string settings = $"[General]\nQtVersion={qt.FileMajorPart}.{qt.FileMinorPart}.{qt.FileBuildPart}\n\n[Workbench]\nlegacyOptionsLoaded=true\nLSP_Enabled=0\nAutoRebuildScripts=0\n";
            File.WriteAllText(Path.Combine(root, "settings.ini"), OneShot
                ? settings + "NetAPI_Enabled=0\n" : WorkbenchInstanceFiles.WithNetApi(settings, port));
        }
        if (!Environment.UserInteractive) throw new InvalidOperationException("Script checks require an interactive desktop.");
        process = Preview ? VisibleServer.Start(start) :
            Process.Start(start) ?? throw new InvalidOperationException("Compiler process did not start.");
        started = true;
        try { ProcessFamily.Assign(job, process); }
        catch
        {
            if (!process.HasExited) process.Kill();
            throw;
        }
        Owned[process.Id] = process.StartTime.ToUniversalTime().Ticks;
        if (OneShot) return;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(35))
        {
            await Task.Delay(50, token);
            CheckAlive();
            var log = Log();
            if (Preview && log.Contains("Can't compile \"", StringComparison.Ordinal))
                throw new InvalidOperationException("The preview baseline did not compile. Use mode=full for project diagnostics. " + LastErrors(log));
            if (!log.Contains("Loaded addons:", StringComparison.Ordinal)) continue;
            if (Preview)
            {
                if (!log.Contains("RST_ScriptCheck first frame", StringComparison.Ordinal)) continue;
            }
            else
            {
                process.Refresh();
                if (process.MainWindowHandle == 0) continue;
                try { RuntimeNet.VerifyListener(port, process.Id); }
                catch (InvalidOperationException) { continue; }
            }
            VerifyMounts(log, Snapshot, addons, stock);
            if (!Preview) Snapshot.Stage(addons, null);
            return;
        }
        throw new TimeoutException("Compiler process did not become ready. " + LastErrors(Log()));
    }

    internal static void VerifyMounts(string log, ScriptSnapshot snapshot, string addons, string stock)
    {
        var required = snapshot.Projects.ToDictionary(project => project.Guid,
            project => Path.Combine(addons, project.Guid, Path.GetFileName(project.Path)), StringComparer.OrdinalIgnoreCase);
        required.Add(ScriptSnapshot.Core, Path.Combine(stock, "core", "core.gproj"));
        required.Add(ScriptSnapshot.Game, Path.Combine(stock, "data", "ArmaReforger.gproj"));
        var at = log.LastIndexOf("Loaded addons:", StringComparison.Ordinal);
        if (at < 0) throw new InvalidDataException("Loaded addon list is missing.");
        foreach (var line in log[(at + "Loaded addons:".Length)..].TrimStart().Split('\n'))
        {
            var match = Regex.Match(line, @"ENGINE\s+: gproj: '(.+)' guid: '([a-fA-F0-9]{16})'");
            if (!match.Success) break;
            if (!required.Remove(match.Groups[2].Value, out var expected) ||
                !ScriptInput.Paths.Equals(Path.GetFullPath(match.Groups[1].Value), Path.GetFullPath(expected)))
                throw new InvalidDataException("Unexpected, duplicate or mismatched loaded project: " + match.Groups[1].Value);
        }
        if (required.Count > 0) throw new InvalidDataException("Unverified loaded projects: " + string.Join(", ", required.Keys));
    }

    private string Log(bool complete = false)
    {
        var logs = Path.Combine(root, "logs");
        var path = consoleLog ??= Directory.Exists(logs) ? Directory.EnumerateFiles(logs, "console.log", SearchOption.AllDirectories).FirstOrDefault() : null;
        if (path is null) return "";
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > 32 * 1024 * 1024 && complete) throw new InvalidDataException("Compiler log exceeds 32 MiB.");
        using var reader = new StreamReader(file);
        if (complete) return reader.ReadToEnd();
        var buffer = new char[Math.Min(1024 * 1024, file.Length)];
        return new string(buffer, 0, reader.ReadBlock(buffer));
    }

    private static string LastErrors(string log) => string.Join(" ", log.Split('\n')
        .Where(line => line.Contains("(E):", StringComparison.Ordinal)).TakeLast(3).Select(x => x[..Math.Min(x.Length, 320)].Trim()));

    private void CheckAlive()
    {
        if (!Alive) throw new InvalidOperationException("Compiler process exited. " + LastErrors(Log()));
    }

    internal ScriptMemory? Memory()
    {
        if (!Alive) return finalMemory;
        process.Refresh();
        return new(process.Id, process.WorkingSet64, process.PrivateMemorySize64, process.PeakWorkingSet64);
    }

    internal async Task<Validation> Validate(ScriptSnapshot snapshot, string configuration, int maxDiagnostics, CancellationToken token)
    {
        if (Preview || snapshot.Shape != Snapshot.Shape) throw new InvalidOperationException("A fresh full compiler is required.");
        if (OneShot)
        {
            if (configuration != onceConfiguration || snapshot.Revision != Snapshot.Revision)
                throw new InvalidOperationException("One-shot compiler input mismatch.");
            long peakWorkingSet = 0, peakPrivate = 0;
            var timer = Stopwatch.StartNew();
            while (Alive)
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(45)) throw new TimeoutException("Script validation timed out.");
                try
                {
                    if (Memory() is { } memory)
                    {
                        peakWorkingSet = Math.Max(peakWorkingSet, memory.PeakWorkingSetBytes);
                        peakPrivate = Math.Max(peakPrivate, memory.PrivateBytes);
                    }
                }
                catch (InvalidOperationException) when (process.HasExited) { }
                await Task.Delay(25, token);
            }
            finalMemory = new(process.Id, 0, 0, peakWorkingSet, peakPrivate, true);
            var log = Log(complete: true);
            VerifyMounts(log, snapshot, addons, stock);
            return ScriptValidationLog.Parse(log, process.ExitCode, configuration, snapshot, maxDiagnostics);
        }
        CheckAlive();
        snapshot.Stage(addons, Snapshot);
        Snapshot = snapshot;
        RuntimeNet.VerifyListener(port, process.Id);
        var result = await RuntimeNet.CallAsync(port, new { APIFunc = "ValidateScripts", Configuration = configuration },
            seconds: 40, maxResponseBytes: 16 * 1024 * 1024, cancellationToken: token);
        CheckAlive();
        return ParseValidation(result, snapshot, addons, maxDiagnostics);
    }

    internal static Validation ParseValidation(JsonElement result, ScriptSnapshot snapshot, string addons, int maxDiagnostics)
    {
        var success = result.GetProperty("Success").GetBoolean();
        var errors = result.GetProperty("Errors");
        var warnings = result.GetProperty("Warnings");
        if (success && errors.GetArrayLength() != 0) throw new InvalidDataException("Inconsistent ValidateScripts result.");
        IEnumerable<ScriptDiagnostic> Read(JsonElement array, string severity)
        {
            foreach (var item in array.EnumerateArray())
            {
                string? Value(string key) => item.TryGetProperty(key, out var v) ? v.GetString() : null;
                var path = Value("fileAbs");
                var message = Value("error") ?? throw new InvalidDataException("Missing compiler diagnostic text.");
                yield return new(severity, string.IsNullOrEmpty(path) ? Value("file") : snapshot.Original(path, addons),
                    item.TryGetProperty("line", out var line) && line.TryGetInt32(out var n) ? n : null,
                    Value("addon"), message[..Math.Min(message.Length, 2000)]);
            }
        }
        return new(success, errors.GetArrayLength(), warnings.GetArrayLength(),
            [.. Read(errors, "error").Concat(Read(warnings, "warning")).Take(maxDiagnostics)]);
    }

    internal async Task<bool> ProjectMethod(string source, CancellationToken token)
    {
        if (!Preview) throw new InvalidOperationException("Requires a preview worker.");
        CheckAlive();
        var n = sequence++;
        LastPreviewDiagnostic = null;
        var startOffset = new FileInfo(consoleLog!).Length;
        string Marker(string kind) => Path.Combine(profile, $"{kind}{n}.txt");
        var sourcePath = Path.Combine(profile, "Source", "Check.c");
        File.WriteAllText(sourcePath, source + "\nint RST_ScriptCheckReceipt()\n{\n\treturn " + n + ";\n}\n");
        using (File.Open(Marker("request"), FileMode.CreateNew)) { }
        var watch = Stopwatch.StartNew();
        while (!File.Exists(Marker("done")))
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Preview receipt timed out.");
            CheckAlive();
            await Task.Delay(1, token);
        }
        var response = File.ReadAllText(Marker("reply")).Trim();
        foreach (var name in new[] { "request", "done", "reply" }) File.Delete(Marker(name));
        CheckAlive();
        if (response == $"accepted {n} {n}") return true;
        if (response == $"rejected {n} -1")
        {
            using var file = new FileStream(consoleLog!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > startOffset && file.Length - startOffset <= 1024 * 1024)
            {
                file.Position = startOffset;
                using var reader = new StreamReader(file);
                while (reader.ReadLine() is { } line)
                {
                    var found = Regex.Match(line, @"SCRIPT\s+\(E\):\s+\$profile:Source/Check\.c\((\d+)\): error: (.*)");
                    if (!found.Success || !int.TryParse(found.Groups[1].Value, out var number)) continue;
                    string message = found.Groups[2].Value;
                    LastPreviewDiagnostic = new("preview", null, number, null, message[..Math.Min(500, message.Length)]);
                    break;
                }
            }
            return false;
        }
        throw new InvalidDataException("Unverified preview receipt.");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Changes?.Dispose();
        job.Dispose();
        if (started)
        {
            if (!process.WaitForExit(5000)) throw new InvalidOperationException("Compiler worker did not exit.");
            Owned.TryRemove(process.Id, out _);
        }
        process?.Dispose();
        if (created && Path.GetFileName(root) == Id && Directory.Exists(root)) Directory.Delete(root, true);
    }
}
