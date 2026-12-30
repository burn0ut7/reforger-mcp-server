using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text;

namespace ReforgerMcp;

// Everything given to the engine comes from these saved bytes. No author's addon directory
// or shared profile is exposed as a search root to a worker.
internal sealed record ScriptInput(string ProjectPath, string[] DependencyPaths)
{
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    internal static ScriptInput Create(string projectPath, string[]? dependencyPaths)
    {
        static string Project(string path)
        {
            if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".gproj", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use an absolute path to a saved source .gproj.");
            return Path.GetFullPath(path);
        }
        var dependencies = (dependencyPaths ?? []).Select(Project).Order(Paths).ToArray();
        if (dependencies.Length > 64) throw new ArgumentException("At most 64 dependency projects.");
        return new(Project(projectPath), dependencies);
    }

    internal string Key => string.Join('|', new[] { ProjectPath }.Concat(DependencyPaths));
    internal string FilePath(string file) => Path.GetFullPath(file, Path.GetDirectoryName(ProjectPath)!);
}

internal sealed record ScriptSource(string Path, string Relative, string Guid, byte[] Bytes, byte[] Digest, long LastWrite)
{
    // Retain the exact hash input for immutable baseline files. A warm check still walks
    // every name and timestamp, but need not rebuild path strings or decode hashes.
    internal string Hash { get; } = Convert.ToHexString(Digest);
    internal byte[] Identity { get; } = Encoding.UTF8.GetBytes(Guid + "\0" + Path + "\0");
    internal string Destination(string addons) => System.IO.Path.Combine(addons, Guid, Relative);
}

internal sealed record ScriptSnapshot(ScriptInput Input, ProjectFileInfo[] Projects, ScriptSource[] Files,
    string Shape, string Revision)
{
    internal const string Game = "58D0FB3206B6F859", Core = "5614BBCCBB55ED1C";
    internal int Count => Files.Length - Projects.Length;
    internal string Main(string addons) => Files[0].Destination(addons);

    internal static ScriptSnapshot Capture(ScriptInput input, WorkbenchConfiguration config, CancellationToken token,
        ScriptChanges? changes = null, string? target = null)
    {
        var projects = Resolve(input, config, token);
        var files = new List<ScriptSource>();
        long bytes = 0;
        using var shape = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var revision = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(ProjectFileInfo project, SourceEntry file, bool manifest)
        {
            token.ThrowIfCancellationRequested();
            var path = file.Path;
            long modified = file.Modified;
            if (files.Count >= 20000 || file.Length > 16 * 1024 * 1024 || (bytes += file.Length) > 128 * 1024 * 1024)
                throw new InvalidDataException("Source limit exceeded (20,000 files, 16 MiB/file, 128 MiB/project graph).");
            ScriptSource item;
            if (!manifest && !ScriptInput.Paths.Equals(path, target) &&
                changes?.Cached(path, modified, file.Length) is { } cached && cached.Guid == project.Guid)
                item = cached;
            else
            {
                var root = Path.GetDirectoryName(project.Path)!;
                var relative = Path.GetRelativePath(root, path);
                if (Path.IsPathRooted(relative) || relative.StartsWith("..\\", StringComparison.Ordinal))
                    throw new InvalidDataException("Source escaped its project: " + path);
                if (!manifest)
                {
                    var module = relative.Split(Path.DirectorySeparatorChar)[1].ToLowerInvariant();
                    if (module is not ("game" or "gamecode" or "gamelib" or "workbenchgame" or "core" or "workbench"))
                        throw new InvalidDataException("Unsupported script module folder: " + relative);
                }
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (file.Length != stream.Length) throw new ScriptStaleException("File changed while reading " + path);
                var data = new byte[checked((int)stream.Length)];
                stream.ReadExactly(data);
                item = new(path, relative, project.Guid, data, SHA256.HashData(data), modified);
                if (manifest && item.Hash != project.Sha256) throw new ScriptStaleException("Project changed while resolving dependencies.");
            }
            shape.AppendData(item.Identity);
            if (manifest) shape.AppendData(item.Digest);
            revision.AppendData(item.Identity);
            revision.AppendData(item.Digest);
            files.Add(item);
        }
        foreach (var project in projects)
        {
            var manifest = new FileInfo(project.Path);
            Add(project, new(manifest.FullName, manifest.LastWriteTimeUtc.Ticks, manifest.Length), true);
            var scripts = Path.Combine(Path.GetDirectoryName(project.Path)!, "Scripts");
            if (!Directory.Exists(scripts)) continue;
            foreach (var file in Sources(scripts, token))
                Add(project, file, false);
        }
        if (files.Count == projects.Length) throw new InvalidDataException("No saved .c scripts in the source graph.");
        return new(input, projects, files.ToArray(), Convert.ToHexString(shape.GetHashAndReset()),
            Convert.ToHexString(revision.GetHashAndReset()));
    }

    private readonly record struct SourceEntry(string Path, long Modified, long Length);

    private static List<SourceEntry> Sources(string directory, CancellationToken token)
    {
        EnsureLocal(new DirectoryInfo(directory));
        // Read metadata directly from each directory entry. This avoids allocating
        // FileInfo for every unchanged script on both sides of a preview.
        static bool Local(ref FileSystemEntry entry)
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked source paths are unsupported: " + entry.ToFullPath());
            return true;
        }
        var source = new FileSystemEnumerable<SourceEntry>(directory,
            static (ref FileSystemEntry e) => new(e.ToFullPath(), e.LastWriteTimeUtc.UtcTicks, e.Length),
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 })
        {
            ShouldRecursePredicate = Local,
            ShouldIncludePredicate = static (ref FileSystemEntry e) => !e.IsDirectory &&
                Path.GetExtension(e.FileName).Equals(".c", StringComparison.OrdinalIgnoreCase) && Local(ref e)
        };
        List<SourceEntry> entries = [];
        foreach (var entry in source)
        {
            token.ThrowIfCancellationRequested();
            if (entries.Count >= 20000) throw new InvalidDataException("Too many scripts in " + directory);
            entries.Add(entry);
        }
        entries.Sort(static (a, b) => ScriptInput.Paths.Compare(a.Path, b.Path));
        return entries;
    }

    private static void EnsureLocal(FileSystemInfo info)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Linked source paths are unsupported: " + info.FullName);
    }

    private static ProjectFileInfo[] Resolve(ScriptInput input, WorkbenchConfiguration config, CancellationToken token)
    {
        static ProjectFileInfo Read(string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists) throw new FileNotFoundException("Missing source project: " + path);
            EnsureLocal(file);
            EnsureLocal(file.Directory!);
            return ProjectFile.Read(file.FullName);
        }
        var main = Read(input.ProjectPath);
        var explicitProjects = new Dictionary<string, ProjectFileInfo>();
        foreach (var path in input.DependencyPaths)
        {
            var project = Read(path);
            if (project.Guid is Game or Core || project.Guid == main.Guid || !explicitProjects.TryAdd(project.Guid, project))
                throw new InvalidDataException("Duplicate or reserved dependency GUID: " + project.Guid);
        }
        // Search a sibling checkout first, then configured source roots in declared order.
        // Two copies in the same root need an explicit dependencyPaths selection.
        var indexes = new Dictionary<string, List<ProjectFileInfo>>(ScriptInput.Paths);
        ProjectFileInfo Find(ProjectFileInfo owner, string guid)
        {
            if (explicitProjects.TryGetValue(guid, out var chosen)) return chosen;
            var adjacent = Path.GetDirectoryName(Path.GetDirectoryName(owner.Path)!);
            foreach (var root in new[] { adjacent }.Concat(config.AddonDirectories).OfType<string>().Distinct(ScriptInput.Paths))
            {
                if (!Directory.Exists(root)) continue;
                if (!indexes.TryGetValue(root, out var index))
                {
                    indexes[root] = index = [];
                    foreach (var dir in new DirectoryInfo(root).EnumerateDirectories())
                    {
                        token.ThrowIfCancellationRequested();
                        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        try
                        {
                            foreach (var item in dir.EnumerateFiles("*.gproj"))
                            {
                                try { index.Add(Read(item.FullName)); }
                                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { }
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                }
                var matches = index.Where(x => x.Guid == guid).ToArray();
                if (matches.Length > 1) throw new InvalidDataException($"Ambiguous dependency {guid}. Specify its .gproj in dependencyPaths.");
                if (matches.Length == 1) return matches[0];
            }
            throw new InvalidDataException($"Missing source dependency {guid} for {owner.Path}. Supply its .gproj in dependencyPaths.");
        }

        var result = new Dictionary<string, ProjectFileInfo>();
        var visiting = new HashSet<string>();
        bool game = false;
        void Visit(ProjectFileInfo project)
        {
            if (project.Guid is Game or Core || project.Modules.Length != 0)
                throw new InvalidDataException("Only source addons with standard inherited script module paths are supported: " + project.Path);
            if (visiting.Contains(project.Guid)) throw new InvalidDataException("Circular project dependency: " + project.Guid);
            if (result.TryGetValue(project.Guid, out var existing))
            {
                if (!ScriptInput.Paths.Equals(existing.Path, project.Path)) throw new InvalidDataException("Conflicting sources for " + project.Guid);
                return;
            }
            if (result.Count >= 65) throw new InvalidDataException("Too many dependency projects.");
            var root = Path.GetDirectoryName(project.Path)!;
            if (Directory.EnumerateFiles(root, "*.pak").Any())
                throw new InvalidDataException("Packed projects cannot be checked as source: " + root);
            result.Add(project.Guid, project);
            visiting.Add(project.Guid);
            foreach (var guid in project.Dependencies)
            {
                if (guid == Game) game = true;
                else if (guid != Core) Visit(Find(project, guid));
            }
            visiting.Remove(project.Guid);
        }
        Visit(main);
        if (!game) throw new InvalidDataException("Missing Arma Reforger dependency in the project graph.");
        if (explicitProjects.Keys.Except(result.Keys).Any()) throw new InvalidDataException("dependencyPaths contains an unrelated addon.");
        return [.. result.Values];
    }

    internal void Stage(string addons, ScriptSnapshot? previous, bool manifestsOnly = false)
    {
        for (int i = 0; i < Files.Length; i++)
        {
            var item = Files[i];
            if (manifestsOnly && !item.Relative.EndsWith(".gproj", StringComparison.OrdinalIgnoreCase)) continue;
            if (previous is not null && previous.Shape == Shape && item.Hash == previous.Files[i].Hash) continue;
            var destination = item.Destination(addons);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllBytes(destination, item.Bytes);
        }
    }

    internal string Original(string path, string addons)
    {
        if (!Path.IsPathFullyQualified(path)) return path;
        var relative = Path.GetRelativePath(addons, path);
        var pieces = relative.Split(Path.DirectorySeparatorChar, 2);
        if (pieces.Length != 2) return path;
        var project = Projects.FirstOrDefault(p => ScriptInput.Paths.Equals(p.Guid, pieces[0]));
        return project is null ? path : Path.Combine(Path.GetDirectoryName(project.Path)!, pieces[1]);
    }
}

internal sealed class ScriptStaleException(string message) : Exception(message);

// Only previews can reuse a baseline file. Walk all names and metadata every time, and hash
// the target, manifests and any files signaled by the watcher (even same-time rewrites).
// Overflow or a directory change disables caching. Full validation always re-reads all bytes.
internal sealed class ScriptChanges : IDisposable
{
    private readonly Dictionary<string, ScriptSource> index;
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> dirty = new(ScriptInput.Paths);
    private volatile bool disabled;

    internal ScriptChanges(ScriptSnapshot snapshot)
    {
        index = snapshot.Files.ToDictionary(f => f.Path, ScriptInput.Paths);
        foreach (var project in snapshot.Projects)
        {
            var directory = Path.Combine(Path.GetDirectoryName(project.Path)!, "Scripts");
            if (!Directory.Exists(directory)) continue;
            try
            {
                var watcher = new FileSystemWatcher(directory)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.DirectoryName
                };
                watchers.Add(watcher);
                watcher.Error += (_, _) => disabled = true;
                watcher.Changed += Mark;
                watcher.Created += Mark;
                watcher.Deleted += Mark;
                watcher.Renamed += (sender, e) => { Mark(sender, e); dirty.TryAdd(e.OldFullPath, 0); };
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                disabled = true;
                break;
            }
        }
    }

    private void Mark(object sender, FileSystemEventArgs e)
    {
        if (e.FullPath.EndsWith(".c", StringComparison.OrdinalIgnoreCase)) dirty.TryAdd(e.FullPath, 0);
        else if (e.ChangeType != WatcherChangeTypes.Changed && !Path.HasExtension(e.FullPath)) disabled = true;
    }

    internal ScriptSource? Cached(string path, long modified, long length) =>
        !disabled && !dirty.ContainsKey(path) && index.TryGetValue(path, out var file) && file.LastWrite == modified &&
        file.Bytes.Length == length && file.Path == path ? file : null;

    public void Dispose() { foreach (var watcher in watchers) watcher.Dispose(); }
}
