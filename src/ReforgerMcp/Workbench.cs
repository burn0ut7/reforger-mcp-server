using System.Diagnostics;
using System.ComponentModel;

namespace ReforgerMcp;

// Direct process lifecycle only. Window metadata is not an editor protocol.
public sealed class Workbench(Configuration configuration, WorkbenchInstances? managedInstances = null) : IDisposable
{
    private readonly WorkbenchInstances named = managedInstances ?? new(configuration);
    private readonly object gate = new();
    private Process? launched;
    private string? requestedProject;
    private DateTimeOffset? launchedAt;

    public object Status(bool details = true)
    {
        lock (gate)
        {
            var config = configuration.Workbench;
            if (config is null)
                return new { state = "not_configured", message = "Configure workbench.executable and workbench.addonDirectories." };
            var missing = MissingInputs(config);
            var instances = Observe(config);
            if (!details)
                return new
                {
                    state = instances.Length > 0 ? "running" : missing.Length > 0 ? "unavailable" : "stopped",
                    missingInputs = missing, instances, projectReadiness = "unverified"
                };
            object? lastLaunch = null;
            if (launched is not null)
            {
                var exited = launched.HasExited;
                lastLaunch = new
                {
                    processId = launched.Id, requestedProject, launchedAt,
                    state = exited ? "exited" : "running",
                    exitCode = exited ? (int?)launched.ExitCode : null
                };
            }
            return new
            {
                state = instances.Length > 0 ? "running" : missing.Length > 0 ? "unavailable" : "stopped",
                executable = config.Executable, addonDirectories = config.AddonDirectories,
                missingInputs = missing, instances, lastLaunch,
                projectReadiness = "unverified",
                scope = "OS process and window observations only. Window titles are not proof of the active project or successful initialization. " +
                    "lastLaunch records this server session's request, not current editor state; it is lost on server restart."
            };
        }
    }

    public object OpenProject(string projectPath, CancellationToken cancellationToken, string[]? addons = null, string? instance = null, string? title = null)
    {
        lock (gate)
        {
            var config = configuration.Workbench ?? throw new InvalidOperationException("Workbench is not configured.");
            if (!Environment.UserInteractive) throw new InvalidOperationException("Workbench needs an interactive desktop.");
            var selectedAddons = ValidateAddons(addons);
            if (string.IsNullOrWhiteSpace(projectPath) || !Path.IsPathFullyQualified(projectPath))
                throw new ArgumentException("projectPath must be an absolute path to an existing .gproj file.");
            projectPath = Path.GetFullPath(projectPath);
            if (!Path.GetExtension(projectPath).Equals(".gproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(projectPath))
                throw new ArgumentException("projectPath must be an existing .gproj file.");
            var missing = MissingInputs(config);
            if (missing.Length > 0) throw new InvalidOperationException("Missing configured Workbench inputs: " + string.Join(", ", missing));

            if (instance is not null) WorkbenchInstances.ValidateName(instance);
            if (title is not null)
            {
                if (instance is null) throw new ArgumentException("title requires a named instance.");
                title = WorkbenchTitles.Validate(title);
            }

            // Shared across server processes in this Windows session. No lock is held across an await.
            using var launchMutex = new Mutex(false, @"Local\ReforgerMcp.Workbench.Launch");
            var acquired = false;
            try
            {
                try { acquired = launchMutex.WaitOne(instance is null ? 0 : 5000); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new InvalidOperationException("Workbench launch is busy. Inspect workbench_status before another request.");
                cancellationToken.ThrowIfCancellationRequested();
                if (instance is not null) return OpenInstance(config, instance, projectPath, selectedAddons, cancellationToken, title);
                var instances = Observe(config);
                if (instances.Length > 0)
                    throw new InvalidOperationException("Workbench is already running or could not be inspected (PIDs: " +
                        string.Join(", ", instances.Select(p => p.ProcessId)) +
                        "). No project was opened or switched. Pass instance=<name> to open this project in a separate editor beside them, " +
                        "or close the existing editor explicitly before launching.");

                var start = StartInfo(config, projectPath, selectedAddons);
                cancellationToken.ThrowIfCancellationRequested();
                // Once Start is called, never retry or cancel/kill the editor because a client disconnected.
                var process = Process.Start(start) ?? throw new InvalidOperationException("Process.Start returned no process. Inspect workbench_status before retrying.");
                launched?.Dispose();
                launched = process;
                requestedProject = projectPath;
                launchedAt = DateTimeOffset.UtcNow;
                return new
                {
                    state = "started", processId = process.Id, requestedProject, launchedAt,
                    executable = config.Executable, arguments = start.ArgumentList.ToArray(),
                    projectReadiness = "unverified",
                    message = "The process was started; project initialization may still fail or display a dialog. " +
                        "Use workbench_status and inspect the editor. Do not replay a launch after an uncertain response."
                };
            }
            finally { if (acquired) launchMutex.ReleaseMutex(); }
        }
    }

    // The executable is started directly, since Steam may not start a second copy of a running app.
    internal static ProcessStartInfo StartInfo(WorkbenchConfiguration config, string projectPath, string[] addons, ManagedInstance? instance = null)
    {
        var start = new ProcessStartInfo(config.Executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(config.Executable)!
        };
        start.ArgumentList.Add("-gproj");
        start.ArgumentList.Add(projectPath);
        start.ArgumentList.Add("-scriptAuthorizeAll");
        if (addons.Length > 0)
        {
            start.ArgumentList.Add("-addons");
            start.ArgumentList.Add(string.Join(",", addons));
        }
        var directories = AddonSearch(config, projectPath);
        if (directories.Length > 0)
        {
            start.ArgumentList.Add("-addonsDir");
            start.ArgumentList.Add(string.Join(",", directories));
        }
        if (instance is not null)
        {
            // -forcesettings replaces the registry settings with this INI file, for reads and writes,
            // so instances neither share a NET API port nor overwrite the main editor's preferences.
            start.ArgumentList.Add("-forcesettings");
            start.ArgumentList.Add(instance.SettingsFile);
            start.ArgumentList.Add("-profile");
            start.ArgumentList.Add(instance.Directory);
        }
        // No -nothrow here: with it, Workbench refuses to start servers and clients. GameWindows answers its error dialogs.
        return start;
    }

    // A project outside the configured folders is a working copy. Its neighbors, such as a copy of the addon that a
    // test project depends on, must win over the originals with the same GUID.
    internal static string[] AddonSearch(WorkbenchConfiguration config, string projectPath)
    {
        static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (config.AddonDirectories.Length == 0 || Path.GetDirectoryName(Path.GetDirectoryName(Full(projectPath))) is not { } folder) return config.AddonDirectories;
        return config.AddonDirectories.Any(d => (folder + Path.DirectorySeparatorChar).StartsWith(Full(d) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            ? config.AddonDirectories : [folder.Replace('\\', '/'), .. config.AddonDirectories];
    }

    private object OpenInstance(WorkbenchConfiguration config, string name, string projectPath, string[] addons, CancellationToken cancellationToken, string? title)
    {
        string[] arguments = [];
        var record = named.Launch(name, projectPath, addons, instance =>
        {
            WorkbenchInstanceFiles.Prepare(instance, config.SharedProfileDirectory);
            var start = StartInfo(config, projectPath, addons, instance);
            arguments = start.ArgumentList.ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            // Once Start is called, never retry or cancel/kill the editor because a client disconnected.
            var verified = NativeWorkbench.VerifyBeforeLaunch(config.Executable);
            var started = Process.Start(start) ?? throw new InvalidOperationException("Process.Start returned no process. Inspect workbench_status before retrying.");
            _ = Task.Run(() => NativeWorkbench.PrepareLaunch(started.Id, verified));
            return started;
        }, title);
        return new
        {
            state = "started", instance = record.Name, title = record.Caption, processId = record.ProcessId, runtimePort = record.Port, gamePort = record.GamePort,
            requestedProject = record.ProjectPath, launchedAt = record.LaunchedAt, executable = config.Executable, arguments,
            profileDirectory = record.ProfileDirectory, logSource = record.LogSource, projectReadiness = "unverified",
            message = "A separate editor was started; project initialization may still fail or display a dialog. Pass this processId to every " +
                "later Workbench call. Call workbench_runtime_setup(action=\"wait\", processId) once to know when it is ready. Do not replay a launch after an uncertain response."
        };
    }

    internal static string[] ValidateAddons(string[]? addons)
    {
        if (addons is null) return [];
        if (addons.Length > 256 || addons.Any(a => string.IsNullOrWhiteSpace(a) || a.Length > 128 ||
            a.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.'))))
            throw new ArgumentException("addons must contain at most 256 addon IDs or GUIDs, using letters, digits, underscores, hyphens or periods.");
        return addons.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string[] MissingInputs(WorkbenchConfiguration config) =>
        (File.Exists(config.Executable) ? Array.Empty<string>() : [config.Executable])
        .Concat(config.AddonDirectories.Where(p => !Directory.Exists(p))).ToArray();

    public object Terminate(int processId)
    {
        lock (gate)
        {
            var config = configuration.Workbench ?? throw new InvalidOperationException("Workbench is not configured.");
            using var process = Process.GetProcessById(processId);
            if (ScriptWorker.Owns(process)) throw new InvalidOperationException("Release compiler workers through script_workers.");
            if (!process.ProcessName.Equals(Path.GetFileNameWithoutExtension(config.Executable), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Selected PID is not the configured Workbench process name.");
            if (process.HasExited) return new { state = "exited", processId };
            // Only the explicitly selected process is terminated, never its children.
            // Windows permissions remain authoritative; access denial is reported.
            process.Kill();
            return new { state = process.WaitForExit(5000) ? "exited" : "termination_pending", processId };
        }
    }

    private WorkbenchInstance[] Observe(WorkbenchConfiguration config)
    {
        var result = new List<WorkbenchInstance>();
        var configuredName = Path.GetFileNameWithoutExtension(config.Executable);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var name = process.ProcessName;
                    if (!name.Equals(configuredName, StringComparison.OrdinalIgnoreCase) &&
                        !name.StartsWith("ArmaReforgerWorkbench", StringComparison.OrdinalIgnoreCase)) continue;
                    if (process.HasExited || ScriptWorker.Owns(process)) continue;
                    try
                    {
                        result.Add(new(process.Id, process.MainModule?.FileName, process.MainWindowTitle,
                            process.Responding, null)
                        { Instance = Describe(process, config) });
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        if (!process.HasExited) result.Add(new(process.Id, null, null, null, ex.Message));
                    }
                }
                catch (InvalidOperationException) { /* Process exited during enumeration. */ }
            }
        }
        return result.OrderBy(p => p.ProcessId).ToArray();
    }

    private object Describe(Process process, WorkbenchConfiguration config) =>
        named.Managed(process.Id, process.StartTime.ToUniversalTime().Ticks) is { } instance
            ? new { managed = true, title = instance.Caption, name = (string?)instance.Name, project = (string?)instance.ProjectPath, runtimePort = (int?)instance.Port, logSource = (string?)instance.LogSource }
            : new { managed = false, name = (string?)null, project = (string?)null, runtimePort = config.RuntimePort, logSource = (string?)null };

    public void Dispose()
    {
        lock (gate) { launched?.Dispose(); launched = null; }
    }
}

public sealed record WorkbenchInstance(int ProcessId, string? Executable, string? WindowTitle, bool? Responding, string? ObservationError)
{
    // Launch record of a named instance; other editors use the configured shared profile and port.
    public object? Instance { get; init; }
}
