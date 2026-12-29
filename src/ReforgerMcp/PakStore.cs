using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace ReforgerMcp;

public sealed record PakIdentity(string Source, string Archive, long Length, long LastWriteUtcTicks, string Sha256);
public sealed record PakText(string EntryId, string Sha256, int Length, string? TextError);
public sealed record PakSnapshot(int Format, string Revision, DateTimeOffset PreparedAt,
    Dictionary<string, string> Roots, List<PakIdentity> Archives, List<PakEntry> Entries, List<PakText> TextFiles)
{
    public Dictionary<string, string> LooseRoots { get; init; } = [];
    public List<LooseIdentity> LooseFiles { get; init; } = [];
    public ProjectBinding? Project { get; init; }
    public ProjectAddon[] Addons { get; init; } = [];
    private Dictionary<string, PakEntry>? textEntries;
    // Reuse the IDs already in TextFiles. Only keep the completed map, and retain
    // Dictionary.Add's duplicate check even for a reordered manifest.
    internal Dictionary<string, PakEntry> TextEntries()
    {
        if (textEntries is not null) return textEntries;
        var ids = new HashSet<string>(TextFiles.Count, StringComparer.Ordinal);
        foreach (var text in TextFiles) ids.Add(text.EntryId);
        var lookup = ids.GetAlternateLookup<ReadOnlySpan<char>>();
        var result = new Dictionary<string, PakEntry>(ids.Count, StringComparer.Ordinal);
        Span<char> scratch = stackalloc char[512];
        foreach (var entry in Entries)
        {
            var archive = entry.Storage == "loose" ? "@loose" : entry.Archive;
            var length = entry.Source.Length + archive.Length + entry.Path.Length + 2;
            if (length > scratch.Length) scratch = new char[length];
            scratch.TryWrite($"{entry.Source}/{archive}/{entry.Path}", out int written);
            if (lookup.TryGetValue(scratch[..written], out var id)) result.Add(id, entry);
        }
        return textEntries = result;
    }

    // Reads also accept non-text files and can run before the first text search.
    internal PakEntry? FindEntry(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (textEntries is not null && textEntries.TryGetValue(id, out var known)) return known;
        PakEntry? match = null;
        foreach (var entry in Entries)
        {
            var archive = entry.Storage == "loose" ? "@loose" : entry.Archive;
            int first = entry.Source.Length, second = first + archive.Length + 1;
            if (id.Length != second + 1 + entry.Path.Length || id[first] != '/' || id[second] != '/' ||
                !id.StartsWith(entry.Source, StringComparison.Ordinal) ||
                !id.AsSpan(first + 1, archive.Length).SequenceEqual(archive) ||
                !id.EndsWith(entry.Path, StringComparison.Ordinal)) continue;
            if (match is not null) throw new InvalidOperationException("Sequence contains more than one matching element");
            match = entry;
        }
        return match;
    }
}
public sealed record LooseIdentity(string Source, string Path, long Length, long LastWriteUtcTicks, string Sha256);
public sealed record PakPointer(string Revision, string ManifestSha256);
public sealed record PakReadRequest(string EntryId, int Offset = 0, int Limit = 20);

// Owns all PAK operations and derived files. A catalogue is an index only: text is read from the
// installed archives when it is needed, so nothing the game already stores is copied. A revision
// becomes visible only after its complete index has been saved. No partial or stale fallback.
public sealed class PakStore(Configuration config, ProjectContext? projects = null)
{
    private static readonly TimeSpan QueueWait = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim gate = new(1);
    internal Action? ScanReadForTesting { get; set; }
    private PakSnapshot? cached;
    // Entries of one revision whose text matched its hash. Freshness checks cover every later change.
    private ConcurrentDictionary<string, byte> verifiedTexts = new();
    private PakPointer? cachedPointer;
    private ScriptIndex? scripts;
    private ILookup<string, PakText>? paths;
    private Dictionary<string, int>? archiveScripts;

    // Called under the PAK gate. Retire all references to the old revision together,
    // even if the next client uses only status or metadata searches.
    private void SetCatalogue(PakSnapshot? snapshot, PakPointer? pointer)
    {
        cached = snapshot;
        cachedPointer = pointer;
        scripts = null;
        paths = null;
        archiveScripts = null;
        verifiedTexts = new();
    }
    // Resource source formats, not compiled textures, models, audio or terrain tiles.
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".c", ".et", ".conf", ".layout", ".emat", ".ent", ".layer", ".gproj", ".meta",
        ".json", ".xml", ".txt", ".styles", ".imageset", ".acp", ".sig", ".afm", ".smap",
        ".gamemat", ".physmat", ".ct", ".ptc", ".agf", ".agr", ".ast", ".bt", ".pap"
    };
    private string Store => Path.Combine(config.DataDirectory, "paks");
    private string Current => Path.Combine(Store, "current.json");
    private string RevisionDirectory(string revision) => Path.Combine(Store, revision);
    private const string ManifestName = "manifest.json.gz";
    private static readonly JsonSerializerOptions OldManifestJson = new(Configuration.Json) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip };
    private static readonly JsonSerializerOptions ManifestJson = new(Configuration.Json) { WriteIndented = false, IgnoreReadOnlyProperties = true };
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string HashFile(string path)
    {
        using var file = Open(path);
        return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
    }
    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    internal static void NoLinks(string path, HashSet<string>? checkedPaths = null)
    {
        if (checkedPaths?.Count >= 8192) checkedPaths.Clear();
        for (var item = new DirectoryInfo(Path.GetFullPath(path)); item is not null; item = item.Parent)
        {
            if (checkedPaths?.Contains(item.FullName) == true) break;
            try
            {
                if ((File.GetAttributes(item.FullName) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Linked paths are unsupported: " + item.FullName);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            checkedPaths?.Add(item.FullName);
        }
    }
    private void Configured()
    {
        NoLinks(Store);
        foreach (var root in config.PakDirectories.Values) NoLinks(root);
        foreach (var root in config.UnpackedDirectories.Values) NoLinks(root);
    }
    private static string Output(string root, string relative, HashSet<string>? checkedPaths = null)
    {
        PakArchive.ValidatePath(relative);
        string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Output escapes its destination.");
        NoLinks(full, checkedPaths);
        return full;
    }
    private static async Task Save(string path, object value, CancellationToken ct)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(output, value, Configuration.Json, ct);
    }
    private async Task<T> Run<T>(Func<Task<T>> action, CancellationToken ct)
    {
        // Parallel searches from one or several clients queue; only a long preparation outlasts the wait.
        if (!await gate.WaitAsync(QueueWait, ct)) throw new InvalidOperationException("PAK operation busy. Wait for the current request.");
        try { Configured(); return await action(); }
        finally { gate.Release(); }
    }
    private List<(string Source, string Name, string FullPath)> Files(CancellationToken ct = default,
        Dictionary<string, string>? roots = null, bool loose = false, bool isolateRoots = false,
        HashSet<string>? checkedPaths = null)
    {
        var files = new List<(string Source, string Name, string FullPath)>();
        roots ??= config.PakDirectories;
        var rootSet = roots.Values.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, root) in roots.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!Directory.Exists(root)) throw new IOException("PAK source unavailable: " + root);
            var pending = new Stack<(string Path, int Depth)>();
            pending.Push((root, 0));
            var paths = new List<string>();
            while (pending.TryPop(out var folder))
            {
                ct.ThrowIfCancellationRequested();
                NoLinks(folder.Path, checkedPaths);
                if (folder.Depth > 64) throw new InvalidDataException("PAK source directory depth exceeds 64.");
                foreach (var path in Directory.EnumerateFiles(folder.Path))
                    if (Path.GetExtension(path).Equals(".pak", StringComparison.OrdinalIgnoreCase) != loose) paths.Add(path);
                foreach (var child in Directory.EnumerateDirectories(folder.Path))
                    if (Path.GetFileName(child) is not (".git" or ".svn") && (!isolateRoots || !rootSet.Contains(Path.GetFullPath(child)))) pending.Push((child, folder.Depth + 1));
                if (paths.Count > 2_000_000) throw new InvalidDataException("Source inventory exceeds two million files.");
            }
            paths.Sort(StringComparer.Ordinal);
            foreach (var path in paths)
            {
                ct.ThrowIfCancellationRequested();
                NoLinks(path, checkedPaths);
                var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                PakArchive.ValidatePath(relative);
                files.Add((source, relative, path));
            }
        }
        return files;
    }
    private void Fresh(PakSnapshot snapshot, CancellationToken ct = default)
    {
        if (snapshot.Project is not null)
            (projects ?? throw new InvalidOperationException("Project context service is unavailable.")).Validate(snapshot.Project, ct).GetAwaiter().GetResult();
        else if (!snapshot.Roots.OrderBy(p => p.Key).SequenceEqual(config.PakDirectories.OrderBy(p => p.Key)) ||
            !snapshot.LooseRoots.OrderBy(p => p.Key).SequenceEqual(config.UnpackedDirectories.OrderBy(p => p.Key)))
            throw new InvalidOperationException("PAK configuration changed; run pak_prepare.");
        // Check shared ancestor directories once per freshness pass. Preparation, file opens
        // and each subsequent request still perform their own independent link checks.
        var files = Files(ct, snapshot.Roots, isolateRoots: snapshot.Project is not null,
            checkedPaths: new(StringComparer.Ordinal));
        if (files.Count != snapshot.Archives.Count) throw new InvalidOperationException("PAK catalogue stale: archive set changed; run pak_prepare.");
        for (int i = 0; i < files.Count; i++)
        {
            var file = new FileInfo(files[i].FullPath); var saved = snapshot.Archives[i];
            if (files[i].Source != saved.Source || files[i].Name != saved.Archive ||
                file.Length != saved.Length || file.LastWriteTimeUtc.Ticks != saved.LastWriteUtcTicks)
                throw new InvalidOperationException("PAK catalogue stale: archive identity changed; run pak_prepare.");
        }
        var loose = Files(ct, snapshot.LooseRoots, true, snapshot.Project is not null);
        if (loose.Count != snapshot.LooseFiles.Count) throw new InvalidOperationException("Source catalogue stale: loose file set changed; run pak_prepare.");
        for (int i = 0; i < loose.Count; i++)
        {
            var file = new FileInfo(loose[i].FullPath); var saved = snapshot.LooseFiles[i];
            if (loose[i].Source != saved.Source || loose[i].Name != saved.Path || file.Length != saved.Length || file.LastWriteTimeUtc.Ticks != saved.LastWriteUtcTicks ||
                (TextExtensions.Contains(file.Extension) && HashFile(file.FullName) != saved.Sha256))
                throw new InvalidOperationException("Source catalogue stale: loose file changed; run pak_prepare: " + loose[i].Name);
        }
    }
    private PakSnapshot Load(string? revision, CancellationToken ct = default)
    {
        NoLinks(Current);
        if (!File.Exists(Current)) throw new InvalidOperationException("PAK catalogue not prepared; run pak_prepare.");
        var pointer = JsonSerializer.Deserialize<PakPointer>(File.ReadAllText(Current), Configuration.Json)
            ?? throw new InvalidDataException("Invalid PAK pointer.");
        if (!Guid.TryParseExact(pointer.Revision, "N", out _)) throw new InvalidDataException("Invalid PAK revision.");
        var path = Path.Combine(RevisionDirectory(pointer.Revision), ManifestName);
        if (!File.Exists(path) && File.Exists(Path.Combine(RevisionDirectory(pointer.Revision), "manifest.json")))
            throw new InvalidDataException("Content catalogue upgrade required; run pak_prepare.");
        NoLinks(path);
        var snapshot = cached;
        if (snapshot is null || cachedPointer != pointer)
        {
            if (HashFile(path) != pointer.ManifestSha256) throw new InvalidDataException("PAK manifest damaged; run pak_prepare.");
            using var file = Open(path);
            using var json = new GZipStream(file, CompressionMode.Decompress);
            snapshot = ManifestStrings.ReadSnapshot(json, ManifestJson, ct);
            if (snapshot.Format != 5 || snapshot.TextFiles is null || snapshot.Revision != pointer.Revision) throw new InvalidDataException("Content catalogue upgrade required; run pak_prepare.");
            SetCatalogue(snapshot, pointer);
        }
        if (revision is not null && revision != snapshot.Revision) throw new InvalidOperationException("PAK revision changed; restart the search.");
        return snapshot;
    }
    // One freshness check after the read covers every change up to that point. A stale catalogue
    // takes precedence over whatever error it caused, such as an entry that no longer exists.
    private T Checked<T>(string? revision, CancellationToken ct, Func<PakSnapshot, T> action)
    {
        var snapshot = Load(revision, ct);
        T result;
        try { result = action(snapshot); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Fresh(snapshot, ct); throw; }
        Fresh(snapshot, ct);
        return result;
    }
    // Reads catalogued text from the installed files, for any number of parallel readers.
    // The hash is compared on the first read of each entry in a revision.
    internal sealed class TextSource : IDisposable
    {
        private readonly PakSnapshot snapshot;
        private readonly Dictionary<string, PakEntry> entries;
        private readonly ConcurrentDictionary<string, byte> verified;
        private readonly ConcurrentDictionary<(string Source, string Archive), Lazy<SafeFileHandle>> files = new();
        public TextSource(PakStore store, PakSnapshot snapshot)
        {
            this.snapshot = snapshot;
            entries = snapshot.TextEntries();
            verified = store.verifiedTexts;
        }
        public ReadOnlySpan<byte> Read(PakText text, CancellationToken ct, PakArchive.ReadBuffers? buffers = null)
        {
            var entry = entries[text.EntryId];
            ReadOnlySpan<byte> bytes;
            if (entry.Storage == "loose") bytes = ReadLoose(Output(snapshot.LooseRoots[entry.Source], entry.Path));
            else
            {
                var handle = files.GetOrAdd((entry.Source, entry.Archive), static (key, roots) => new(() =>
                {
                    var path = Path.Combine(roots[key.Source], key.Archive);
                    NoLinks(path);
                    return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
                }), snapshot.Roots).Value;
                bytes = buffers is null ? PakArchive.Read(handle, entry, ct) : buffers.Read(handle, entry, ct);
            }
            if (!verified.ContainsKey(text.EntryId))
            {
                if (Hash(bytes) != text.Sha256) throw new InvalidDataException("Source text changed; run pak_prepare: " + text.EntryId);
                verified.TryAdd(text.EntryId, 0);
            }
            return bytes;
        }
        public void Dispose() { foreach (var file in files.Values) if (file.IsValueCreated) file.Value.Dispose(); }
    }
    // Offline analysis over one catalogue revision, built on the same verified text as the searches.
    internal sealed class Corpus(PakStore store, PakSnapshot snapshot, TextSource content, CancellationToken ct)
    {
        private static readonly object scriptsGate = new();
        public string Revision => snapshot.Revision;
        public IReadOnlyList<PakEntry> Entries => snapshot.Entries;
        public IEnumerable<PakText> Texts => snapshot.TextFiles.Where(t => t.TextError is null);
        public ILookup<string, PakText> Paths => store.paths ??= Texts.ToLookup(t => t.EntryId[PathStart(t.EntryId)..], StringComparer.OrdinalIgnoreCase);
        public void Source(string? source) => ValidateSource(snapshot, source);
        public string Text(PakText text) => PakArchive.Text(content.Read(text, ct));
        public ReadOnlySpan<byte> Bytes(PakText text, PakArchive.ReadBuffers buffers) => content.Read(text, ct, buffers);
        // Only scripts in their proper place count, not reference copies packed elsewhere in a mod.
        // Archives with more scripts are closer to the original game data than mods that copy parts of it.
        public int Rank(string entryId) => ArchiveScripts.GetValueOrDefault(entryId[..PathStart(entryId)]);
        private Dictionary<string, int> ArchiveScripts => store.archiveScripts ??= Texts.Where(t => t.EntryId.EndsWith(".c", StringComparison.OrdinalIgnoreCase) &&
                t.EntryId.AsSpan(PathStart(t.EntryId)).StartsWith("scripts/", StringComparison.OrdinalIgnoreCase))
            .GroupBy(t => t.EntryId[..PathStart(t.EntryId)]).ToDictionary(g => g.Key, g => g.Count());
        private static int PathStart(string id)
        {
            var end = id.IndexOf(".pak/", StringComparison.OrdinalIgnoreCase);
            return end >= 0 ? end + 5 : id.IndexOf("/@loose/", StringComparison.Ordinal) + 8;
        }
        public ScriptIndex Scripts(CancellationToken ct)
        {
            lock (scriptsGate)
            {
                if (store.scripts is { } known) return known;
                // Identical files, such as the game and server copies, are read once from the highest-ranked archive.
                var files = Texts.Where(t => t.EntryId.EndsWith(".c", StringComparison.OrdinalIgnoreCase))
                    .GroupBy(t => t.Sha256).Select(g => g.OrderByDescending(t => Rank(t.EntryId)).First()).ToArray();
                var parsed = new List<ScriptType>[files.Length];
                Parallel.For(0, files.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount), CancellationToken = ct },
                    i => parsed[i] = [.. ScriptParser.Parse(Text(files[i])).Select(t => t with { EntryId = files[i].EntryId })]);
                return store.scripts = new(parsed.SelectMany(p => p), Rank);
            }
        }
    }
    internal Task<T> Analyze<T>(string? revision, CancellationToken ct, Func<Corpus, T> action) => Run(() => Task.Run(() => Checked(revision, ct, s =>
    {
        using var content = new TextSource(this, s);
        return action(new(this, s, content, ct));
    }), ct), ct);

    private static object Summary(PakSnapshot s, string directory, int? reusedArchives = null) => new
    {
        state = "ready", revision = s.Revision, preparedAt = s.PreparedAt, reusedArchives, sources = s.Roots, unpackedSources = s.LooseRoots,
        project = s.Project, addons = s.Addons, looseFileCount = s.LooseFiles.Count,
        archiveCount = s.Archives.Count, entryCount = s.Entries.Count,
        sourceCoverage = s.Roots.Concat(s.LooseRoots).DistinctBy(p => p.Key).Select(root => new
        {
            source = root.Key, root = root.Value,
            archiveCount = s.Archives.Count(a => a.Source == root.Key),
            looseFileCount = s.LooseFiles.Count(a => a.Source == root.Key),
            entryCount = s.Entries.Count(e => e.Source == root.Key),
            scriptCount = s.Entries.Count(e => e.Source == root.Key && e.Extension == ".c")
        }).ToArray(),
        searchableFiles = s.TextFiles.Count(p => p.TextError is null),
        excludedTextFiles = s.TextFiles.Count(p => p.TextError is not null),
        excludedExamples = s.TextFiles.Where(p => p.TextError is not null).Take(10).Select(p => new { p.EntryId, p.TextError }).ToArray(),
        textCoverage = s.TextFiles.GroupBy(p => Path.GetExtension(p.EntryId)).Select(g => new
        { extension = g.Key, searchable = g.Count(p => p.TextError is null), excluded = g.Count(p => p.TextError is not null) }).ToArray(),
        supportedTextExtensions = TextExtensions.Order().ToArray(),
        manifest = Path.Combine(directory, ManifestName),
        extensions = s.Entries.GroupBy(e => e.Extension).OrderByDescending(g => g.Count())
            .Select(g => new { extension = g.Key, count = g.Count() }).ToArray(),
        freshness = "Source sets, sizes and times checked per operation; loose text candidates rehashed. Searched content hashes verified. Disk bytes only; no unsaved buffers, inheritance resolution or effective override precedence."
    };
    public Task<object> Status(CancellationToken ct, bool details = true) => Run(() =>
    {
        try
        {
            var snapshot = Load(null, ct);
            Fresh(snapshot, ct);
            return Task.FromResult(details ? Summary(snapshot, RevisionDirectory(snapshot.Revision)) : new
            {
                state = "ready", revision = snapshot.Revision, project = snapshot.Project,
                sources = snapshot.Roots.Keys.Concat(snapshot.LooseRoots.Keys).Distinct().ToArray(),
                searchableFiles = snapshot.TextFiles.Count(p => p.TextError is null),
                excludedTextFiles = snapshot.TextFiles.Count(p => p.TextError is not null),
                scope = "Disk sources only; effective overrides and unsaved edits are not resolved."
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or JsonException)
        { return Task.FromResult<object>(new { state = "unavailable", reason = ex.Message }); }
    }, ct);

    // The catalogue being replaced, as a source of unchanged archives. Null when absent or damaged.
    private sealed class Superseded(PakSnapshot snapshot)
    {
        private readonly Dictionary<string, PakIdentity> archives = snapshot.Archives
            .GroupBy(a => Path.GetFullPath(Path.Combine(snapshot.Roots[a.Source], a.Archive)), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        private readonly ILookup<(string, string), PakEntry> entries = snapshot.Entries.Where(e => e.Storage == "pak").ToLookup(e => (e.Source, e.Archive));
        public Dictionary<string, PakText> Texts { get; } = snapshot.TextFiles.ToDictionary(t => t.EntryId);
        public (PakIdentity Identity, IEnumerable<PakEntry> Entries)? Archive(string path, long length, long ticks) =>
            archives.TryGetValue(Path.GetFullPath(path), out var a) && a.Length == length && a.LastWriteUtcTicks == ticks
                ? (a, entries[(a.Source, a.Archive)]) : null;
    }
    // Format 4 kept a copy of all text beside a plain index. Its index is still a valid record of
    // unchanged archives, which saves hashing every installed archive once more.
    private PakSnapshot? FormatFour()
    {
        if (!File.Exists(Current) || JsonSerializer.Deserialize<PakPointer>(File.ReadAllText(Current), Configuration.Json) is not { } pointer ||
            !Guid.TryParseExact(pointer.Revision, "N", out _)) return null;
        var path = Path.Combine(RevisionDirectory(pointer.Revision), "manifest.json");
        if (!File.Exists(path)) return null;
        NoLinks(path);
        if (HashFile(path) != pointer.ManifestSha256) throw new InvalidDataException("PAK manifest damaged.");
        using var file = Open(path);
        return JsonSerializer.Deserialize<PakSnapshot>(file, OldManifestJson) is { Format: 4, TextFiles: not null } snapshot && snapshot.Revision == pointer.Revision
            ? snapshot : throw new InvalidDataException("Unsupported catalogue format.");
    }
    private Superseded? Previous(CancellationToken ct)
    {
        try
        {
            return FormatFour() is { } old ? new(old) : new(Load(null, ct));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or JsonException or ArgumentException or UnauthorizedAccessException)
        { return null; }
    }
    // Only the current revision is ever read, so every other one is left over from an earlier
    // preparation, an interrupted one included. Folders holding anything else are kept.
    private void RemoveCatalogues(string? keep)
    {
        foreach (var directory in Directory.EnumerateDirectories(Store))
            if (Path.GetFileName(directory) is var name && name != keep && Guid.TryParseExact(name, "N", out _)) RemoveCatalogue(directory);
    }
    private static void RemoveCatalogue(string directory)
    {
        try
        {
            NoLinks(directory);
            string[] own = [ManifestName, "manifest.json", "content.bin"];
            if (Directory.EnumerateFileSystemEntries(directory).Any(e => !own.Contains(Path.GetFileName(e)))) return;
            foreach (var name in own) File.Delete(Path.Combine(directory, name));
            Directory.Delete(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    public Task<object> Prepare(CancellationToken ct, string? projectToken = null, bool includeAvailable = false, string[]? addonGuids = null) => Run<object>(async () =>
    {
        var roots = new Dictionary<string, string>(config.PakDirectories);
        var looseRoots = new Dictionary<string, string>(config.UnpackedDirectories);
        ProjectBinding? binding = null;
        ProjectAddon[] addons = [];
        if (projectToken is not null)
        {
            var observed = await (projects ?? throw new InvalidOperationException("Project context service unavailable.")).Resolve(projectToken, ct);
            binding = ProjectContext.Binding(observed);
            var selected = ProjectContext.Unique(observed).Where(a => includeAvailable || a.Loaded).ToArray();
            if (addonGuids is not null)
            {
                if (addonGuids.Length is < 1 or > 1024 || addonGuids.Any(g => !selected.Any(a => a.Guid.Equals(g, StringComparison.OrdinalIgnoreCase))))
                    throw new ArgumentException("addonGuids must select observed addons within the requested loaded/available scope.");
                selected = selected.Where(a => addonGuids.Contains(a.Guid, StringComparer.OrdinalIgnoreCase)).ToArray();
            }
            if (selected.Select(a => a.Guid).Distinct(StringComparer.OrdinalIgnoreCase).Count() != selected.Length)
                throw new InvalidOperationException("Multiple project locations share an addon GUID; resolve ambiguity before preparing.");
            addons = selected.Select(a => ProjectContext.Describe(a, observed.Context.Addons.Any(x => !x.Loaded && x.Guid == a.Guid && x.ProjectFile == a.ProjectFile))).ToArray();
            if (addons.Any(a => a.DeclarationState != "read")) throw new InvalidOperationException("Selected addon project declarations are unavailable or differ from loaded identities; inspect workbench_project_context.");
            roots = addons.ToDictionary(a => a.Guid, a => a.Root);
            looseRoots = new(roots);
        }
        else if (includeAvailable || addonGuids is not null) throw new ArgumentException("includeAvailable/addonGuids require projectToken.");
        if (roots.Count == 0 && looseRoots.Count == 0) throw new InvalidOperationException("Configure pakDirectories/unpackedDirectories or supply a projectToken.");
        foreach (var root in roots.Values.Concat(looseRoots.Values))
        {
            NoLinks(root);
            var input = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(config.DataDirectory));
            if (input.Equals(output, StringComparison.OrdinalIgnoreCase) || input.StartsWith(output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || output.StartsWith(input + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Source roots and dataDirectory must not overlap.");
        }
        NoLinks(Current);
        var previous = Previous(ct);
        if (File.Exists(Current)) File.Delete(Current);
        SetCatalogue(null, null);
        var files = Files(ct, roots, isolateRoots: binding is not null);
        var loose = Files(ct, looseRoots, true, binding is not null);
        Directory.CreateDirectory(Store);
        var revision = Guid.NewGuid().ToString("N");
        var directory = RevisionDirectory(revision);
        Directory.CreateDirectory(directory);
        // Keep every source handle read-locked until publication, so a multi-archive snapshot
        // cannot combine parts from a concurrent game update.
        var streams = new Dictionary<(string, string), FileStream>();
        try
        {
            foreach (var file in files) streams.Add((file.Source, file.Name), Open(file.FullPath));
            var identities = new List<PakIdentity>();
            var looseIdentities = new List<LooseIdentity>();
            var entries = new List<PakEntry>();
            // Entry ID in the new catalogue to its text record in the previous one.
            var reusable = new Dictionary<string, PakText>();
            var reusedArchives = 0;
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var stream = streams[(file.Source, file.Name)];
                // Same path, size and time is the identity every search already relies on.
                if (previous?.Archive(file.FullPath, stream.Length, File.GetLastWriteTimeUtc(file.FullPath).Ticks) is { } same)
                {
                    identities.Add(same.Identity with { Source = file.Source, Archive = file.Name });
                    foreach (var old in same.Entries)
                    {
                        var entry = old with { Source = file.Source, Archive = file.Name };
                        entries.Add(entry);
                        if (TextExtensions.Contains(entry.Extension) && previous.Texts.TryGetValue(old.Id, out var text)) reusable[entry.Id] = text;
                    }
                    if (entries.Count > 2_000_000) throw new InvalidDataException("Catalogue exceeds two million entries.");
                    reusedArchives++;
                    continue;
                }
                var sha = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
                identities.Add(new(file.Source, file.Name, stream.Length, File.GetLastWriteTimeUtc(file.FullPath).Ticks, sha));
                entries.AddRange(PakArchive.Catalogue(stream, file.Source, file.Name, ct));
                if (entries.Count > 2_000_000) throw new InvalidDataException("Catalogue exceeds two million entries.");
            }
            foreach (var file in loose)
            {
                ct.ThrowIfCancellationRequested();
                using var stream = Open(file.FullPath);
                if (stream.Length > int.MaxValue) throw new InvalidDataException("Loose file exceeds indexed size bound: " + file.Name);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
                looseIdentities.Add(new(file.Source, file.Name, stream.Length, File.GetLastWriteTimeUtc(file.FullPath).Ticks, hash));
                entries.Add(new(file.Source, "", file.Name, 0, (int)stream.Length, (int)stream.Length, 0, "loose"));
                if (entries.Count > 2_000_000) throw new InvalidDataException("Catalogue exceeds two million entries.");
            }
            var textFiles = new List<PakText>();
            var looseHashes = looseIdentities.ToDictionary(f => (f.Source, f.Path), f => f.Sha256);
            foreach (var entry in entries.Where(e => TextExtensions.Contains(e.Extension)))
            {
                ct.ThrowIfCancellationRequested();
                if (entry.OriginalBytes > PakArchive.MaxPayload || entry.StoredBytes > PakArchive.MaxPayload)
                {
                    textFiles.Add(new(entry.Id, "", 0, "Exceeds 64 MiB read limit."));
                    continue;
                }
                if (entry.Storage == "pak" && reusable.TryGetValue(entry.Id, out var known)) { textFiles.Add(known with { EntryId = entry.Id }); continue; }
                var bytes = entry.Storage == "pak" ? PakArchive.Read(streams[(entry.Source, entry.Archive)], entry, ct)
                    : ReadLoose(Output(looseRoots[entry.Source], entry.Path));
                var hash = Hash(bytes);
                if (entry.Storage == "loose" && hash != looseHashes[(entry.Source, entry.Path)])
                    throw new InvalidOperationException("Loose text changed during preparation: " + entry.Id);
                string? error = null;
                try { PakArchive.Text(bytes); }
                catch (Exception ex) when (ex is DecoderFallbackException or InvalidDataException) { error = ex.Message; }
                textFiles.Add(new(entry.Id, hash, error is null ? bytes.Length : 0, error));
            }
            var snapshot = new PakSnapshot(5, revision, DateTimeOffset.UtcNow,
                roots, identities, entries, textFiles) { LooseRoots = looseRoots, LooseFiles = looseIdentities, Project = binding, Addons = addons };
            Fresh(snapshot, ct);
            var manifest = Path.Combine(directory, ManifestName);
            await using (var output = new FileStream(manifest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (var packed = new GZipStream(output, CompressionLevel.Fastest))
                await JsonSerializer.SerializeAsync(packed, snapshot, ManifestJson, ct);
            var pointer = new PakPointer(revision, HashFile(manifest));
            var temp = Path.Combine(Store, revision + ".pointer.tmp");
            await Save(temp, pointer, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, Current, true);
            SetCatalogue(snapshot, pointer);
            RemoveCatalogues(revision);
            return Summary(snapshot, directory, reusedArchives);
        }
        catch
        {
            // No old revision is silently restored after a failed explicit refresh.
            if (File.Exists(Current)) File.Delete(Current);
            SetCatalogue(null, null);
            RemoveCatalogue(directory);
            throw;
        }
        finally { foreach (var stream in streams.Values) stream.Dispose(); }
    }, ct);

    private static void Page(int offset, int limit)
    {
        if (offset < 0 || limit is < 1 or > 100) throw new ArgumentException("offset must be nonnegative; limit must be 1–100.");
    }
    internal static string[] Terms(string query) => query.Length <= 500
        ? query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        : throw new ArgumentException("Query exceeds 500 characters.");
    private static bool Match(string value, string[] terms)
    {
        foreach (var term in terms)
            if (!value.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
    private static void ValidateSource(PakSnapshot s, string? source)
    {
        if (source is not null && !s.Roots.ContainsKey(source) && !s.LooseRoots.ContainsKey(source))
            throw new ArgumentException("Unknown source; use workbench_status(details=true) pak.sourceCoverage.");
    }
    private static readonly Dictionary<string, string[]> Kinds = new()
    {
        ["all"] = [], ["script"] = [".c"], ["sound"] = [".wav", ".snd"],
        ["audio-config"] = [".acp", ".sig", ".afm", ".smap"], ["prefab"] = [".et"],
        ["config"] = [".conf"], ["layout"] = [".layout"], ["material"] = [".emat"]
    };
    public Task<object> Search(string query, string kind, string? extension, string? source, int offset, int limit,
        string? revision, CancellationToken ct) => Run(() => Checked(revision, ct, s =>
    {
        Page(offset, limit);
        if (!Kinds.TryGetValue(kind, out var extensions)) throw new ArgumentException("Unknown kind: " + string.Join(", ", Kinds.Keys));
        var terms = Terms(query);
        ValidateSource(s, source);
        var wanted = extension is null ? null : "." + extension.TrimStart('.');
        var items = new List<PakEntry>(limit);
        int total = 0;
        foreach (var entry in s.Entries)
        {
            if ((source is not null && entry.Source != source) || !Match(entry.Path, terms)) continue;
            if (extensions.Length != 0 || wanted is not null)
            {
                var ext = Path.GetExtension(entry.Path.AsSpan());
                // Preserve the manifest's invariant lowercasing for Unicode extensions.
                if (!Ascii.IsValid(ext)) ext = entry.Extension.AsSpan();
                if ((extensions.Length > 0 && !MatchesKind(ext, extensions)) ||
                    (wanted is not null && !ext.Equals(wanted, StringComparison.OrdinalIgnoreCase))) continue;
            }
            if (total >= offset && items.Count < limit) items.Add(entry);
            total++;
        }
        return Task.FromResult<object>(new { revision = s.Revision, total, offset,
            nextOffset = offset + items.Count < total ? (int?)(offset + items.Count) : null, items });

        static bool MatchesKind(ReadOnlySpan<char> ext, string[] kinds)
        {
            foreach (string kind in kinds)
                if (ext.Equals(kind, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }), ct);

    private PakEntry Entry(PakSnapshot snapshot, string id) => snapshot.FindEntry(id)
        ?? throw new ArgumentException("Unknown entryId. Use an exact ID returned by pak_search.");
    private byte[] Read(PakSnapshot snapshot, PakEntry entry, CancellationToken ct)
    {
        if (entry.Storage == "loose")
        {
            var bytes = ReadLoose(Output(snapshot.LooseRoots[entry.Source], entry.Path));
            if (Hash(bytes) != snapshot.LooseFiles.Single(f => f.Source == entry.Source && f.Path == entry.Path).Sha256)
                throw new InvalidOperationException("Loose file changed; run pak_prepare: " + entry.Id);
            return bytes;
        }
        var path = Path.Combine(snapshot.Roots[entry.Source], entry.Archive);
        NoLinks(path);
        using var file = Open(path);
        return PakArchive.Read(file, entry, ct);
    }
    private static byte[] ReadLoose(string path)
    {
        using var file = Open(path);
        if (file.Length > PakArchive.MaxPayload) throw new InvalidDataException("Loose read exceeds 64 MiB.");
        var bytes = new byte[(int)file.Length]; file.ReadExactly(bytes); return bytes;
    }
    private sealed record TextLine(int Line, string Text, bool Truncated);
    private sealed record TextPage(PakEntry Entry, string Sha256, int Total, int Offset, TextLine[] Lines);

    // Count the whole file for paging but materialize only the requested windows,
    // even when several windows in a batch refer to the same large resource.
    private TextPage[] ReadPages(PakSnapshot snapshot, PakReadRequest[] requests, PakArchive.ReadBuffers buffers, CancellationToken ct)
    {
        var entry = Entry(snapshot, requests[0].EntryId);
        var bytes = Read(snapshot, entry, ct);
        // Keep decoder errors relative to the original file even for non-catalogued binary entries.
        if (bytes.Length > PakArchive.ReadBuffers.BlockSize) PakArchive.Utf8.GetCharCount(bytes);
        var lines = new PakTextLines(bytes, buffers, ct);
        var pages = requests.Select(r => new List<TextLine>(r.Limit)).ToArray();
        int total = 0;
        while (lines.MoveNext())
        {
            for (int i = 0; i < requests.Length; i++)
            {
                if (total < requests[i].Offset || pages[i].Count == requests[i].Limit) continue;
                var line = lines.Current;
                pages[i].Add(new(total + 1, line[..Math.Min(line.Length, 2000)].ToString(), line.Length > 2000));
            }
            total++;
        }
        var hash = Hash(bytes);
        return requests.Select((r, i) => new TextPage(entry, hash, total, r.Offset, pages[i].ToArray())).ToArray();
    }

    public Task<object> ReadText(string entryId, int offset, int limit, string? revision, CancellationToken ct) => Run(() => Checked(revision, ct, s =>
    {
        Page(offset, limit);
        var page = ReadPages(s, [new(entryId, offset, limit)], new(), ct)[0];
        return Task.FromResult<object>(new { revision = s.Revision, entry = page.Entry, sha256 = page.Sha256,
            evidence = page.Entry.Extension == ".c" ? "Existing Enforce source; proto external declarations do not contain native bodies." : "Archive text; no resource conversion.",
            total = page.Total, offset, nextOffset = offset + page.Lines.Length < page.Total ? (int?)(offset + page.Lines.Length) : null, lines = page.Lines });
    }), ct);

    public Task<object> ReadBatch(PakReadRequest[] reads, string? revision, CancellationToken ct) => Run(() => Checked(revision, ct, s =>
    {
        if (reads is null || reads.Length is < 1 or > 8 || reads.Any(r => r is null || string.IsNullOrWhiteSpace(r.EntryId) || r.EntryId.Length > 4096))
            throw new ArgumentException("reads must contain 1-8 entryId/offset/limit requests; entryId length 1-4096.");
        foreach (var request in reads) Page(request.Offset, request.Limit);
        if (reads.Sum(r => r.Limit) > 200) throw new ArgumentException("Batch requested limits must total at most 200 lines.");
        var pages = new TextPage?[reads.Length];
        var errors = new string?[reads.Length];
        var buffers = new PakArchive.ReadBuffers();
        foreach (var group in reads.Select((request, index) => (request, index)).GroupBy(r => r.request.EntryId))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var windows = ReadPages(s, group.Select(r => r.request).ToArray(), buffers, ct);
                int window = 0;
                foreach (var (_, index) in group) pages[index] = windows[window++];
            }
            catch (Exception ex) when (ex is ArgumentException or DecoderFallbackException or InvalidDataException or IOException)
            {
                var error = ex.Message[..Math.Min(ex.Message.Length, 500)];
                foreach (var (_, index) in group) errors[index] = error;
            }
        }
        var lengths = pages.Select(p => p?.Lines.Length ?? 0).ToArray();
        bool limited = false;
        object Result() => new
        {
            revision = s.Revision, limited,
            results = reads.Select((request, i) => pages[i] is { } p
                ? (object)new { entryId = p.Entry.Id, sha256 = p.Sha256, total = p.Total, offset = p.Offset,
                    nextOffset = p.Offset + lengths[i] < p.Total ? (int?)(p.Offset + lengths[i]) : null,
                    lines = p.Lines.Take(lengths[i]).ToArray() }
                : new { entryId = request.EntryId, offset = request.Offset, error = errors[i] }).ToArray()
        };
        // Budget includes metadata, escaping and whitespace, not just source characters.
        var result = Result();
        while (JsonSerializer.SerializeToUtf8Bytes(result, Configuration.Json).Length > 32 * 1024)
        {
            ct.ThrowIfCancellationRequested();
            var largest = Enumerable.Range(0, pages.Length).Where(i => lengths[i] > 0)
                .OrderByDescending(i => pages[i]!.Lines.Take(lengths[i]).Sum(l => l.Text.Length)).FirstOrDefault(-1);
            if (largest < 0) throw new ArgumentException("Batch identities exceed the response budget; reduce batch size.");
            lengths[largest]--;
            limited = true;
            result = Result();
        }
        return Task.FromResult(result); // A stale catalogue invalidates the entire batch, never just one item.
    }), ct);

    private const string TextSearchScope = "Literal text, all terms on one line; no inherited-value or override resolution. Binary/unsupported formats excluded; workbench_status reports coverage.";
    private sealed record TextHit(string EntryId, int Line, string Text, bool Truncated, string Sha256);

    private static object[] GroupHits(List<TextHit> hits) => hits.GroupBy(h => (h.EntryId, h.Sha256))
        .Select(g => (object)new
        {
            entryId = g.Key.EntryId, sha256 = g.Key.Sha256,
            matches = g.Select(h => new { line = h.Line, text = h.Text, truncated = h.Truncated }).ToArray()
        }).ToArray();

    public Task<object> SearchText(string query, string pathQuery, int offset, int limit, string? revision,
        CancellationToken ct, string? source = null) =>
        ScanText([query], pathQuery, offset, limit, revision, ct, source, false);

    public Task<object> SearchBatch(string[] queries, string pathQuery = "", string? source = null,
        string? revision = null, CancellationToken ct = default, int limit = 3) =>
        ScanText(queries, pathQuery, 0, Math.Min(limit, 20), revision, ct, source, true);

    private Task<object> ScanText(string[] queries, string pathQuery, int offset, int limit, string? revision,
        CancellationToken ct, string? source, bool batch) => Run(() => Checked(revision, ct, s =>
    {
        Page(offset, limit);
        if (queries is null || queries.Length is < 1 or > 8)
            throw new ArgumentException("Supply 1–8 queries.");
        if (queries.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Content queries must not be empty.");
        var terms = queries.Select(Terms).ToArray();
        var paths = Terms(pathQuery);
        var candidates = SearchValues.Create(terms.SelectMany(t => t).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            StringComparison.OrdinalIgnoreCase);
        ValidateSource(s, source);
        var items = queries.Select(_ => new List<TextHit>()).ToArray();
        var totals = new int[queries.Length];
        int searched = 0, excluded = 0;
        using var content = new TextSource(this, s);
        var prefix = source is null ? null : source + "/";
        var selected = s.TextFiles.Where(e =>
            (prefix is null || e.EntryId.StartsWith(prefix, StringComparison.Ordinal)) && Match(e.EntryId, paths)).ToArray();
        var excludedExamples = selected.Where(d => d.TextError is not null).Take(5)
            .Select(d => (object)new { d.EntryId, d.TextError }).ToList();
        excluded = selected.Count(d => d.TextError is not null);
        var documents = selected.Where(d => d.TextError is null).ToArray();
        searched = documents.Length;
        var unique = new List<PakText>();
        var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var document in documents)
            if (indexes.TryAdd(document.Sha256, unique.Count)) unique.Add(document);
        var counts = new int[unique.Count * queries.Length];
        using var pool = new PakArchive.ScanBuffers();
        // Archive handles are read-only and shared; positioned reads never share a cursor.
        // Workers retain counts only. Preview text is collected later in catalogue order.
        try
        {
            Parallel.For(0, unique.Count, new ParallelOptions
            { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount), CancellationToken = ct },
                i => ScanDocument(unique[i], counts.AsSpan(i * queries.Length, queries.Length), default, default));
        }
        catch (AggregateException ex)
        {
            ct.ThrowIfCancellationRequested();
            // Preserve the owning reader's error rather than expose a parallel-runtime wrapper.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.Flatten().InnerExceptions[0]).Throw();
            throw;
        }
        // Merge in original catalogue order, independent of worker completion order.
        Span<int> skips = stackalloc int[queries.Length];
        Span<int> takes = stackalloc int[queries.Length];
        Span<int> preview = stackalloc int[queries.Length];
        foreach (var document in documents)
        {
            ct.ThrowIfCancellationRequested();
            var local = counts.AsSpan(indexes[document.Sha256] * queries.Length, queries.Length);
            bool needPreview = false;
            for (int q = 0; q < queries.Length; q++)
            {
                skips[q] = Math.Max(0, offset - totals[q]);
                takes[q] = local[q] > skips[q] ? limit - items[q].Count : 0;
                needPreview |= takes[q] > 0;
                totals[q] += local[q];
            }
            if (needPreview)
            {
                preview.Clear();
                ScanDocument(document, preview, skips, takes);
            }
        }

        void ScanDocument(PakText document, Span<int> found, ReadOnlySpan<int> skip, Span<int> take)
        {
            using var lease = pool.Rent(document.Length, ct);
            var bytes = content.Read(document, ct, lease.Buffers);
            ScanReadForTesting?.Invoke();
            var lines = new PakTextLines(bytes, lease.Buffers, ct);
            int lineNumber = 0;
            while (lines.MoveNext(take.IsEmpty ? candidates : null))
            {
                var line = lines.Current;
                lineNumber++;
                if ((lineNumber & 255) == 0) ct.ThrowIfCancellationRequested();
                if (!line.ContainsAny(candidates)) continue;
                for (int q = 0; q < terms.Length; q++)
                {
                    bool match = true;
                    foreach (var term in terms[q])
                        if (!line.Contains(term, StringComparison.OrdinalIgnoreCase)) { match = false; break; }
                    if (!match) continue;
                    if (!take.IsEmpty && found[q] >= skip[q] && take[q] > 0)
                    {
                        int max = batch ? 180 : 2000;
                        items[q].Add(new(document.EntryId, lineNumber,
                            line[..Math.Min(line.Length, max)].ToString(), line.Length > max, document.Sha256));
                        take[q]--;
                    }
                    found[q]++;
                }
            }
        }
        if (!batch)
            return Task.FromResult<object>(new { revision = s.Revision, total = totals[0], offset,
                nextOffset = offset + items[0].Count < totals[0] ? (int?)(offset + items[0].Count) : null,
                searchedFiles = searched, excludedUnreadableFiles = excluded, excludedExamples, scope = TextSearchScope, files = GroupHits(items[0]) });
        return Task.FromResult<object>(new { revision = s.Revision, searchedFiles = searched,
            excludedUnreadableFiles = excluded, excludedExamples, scope = TextSearchScope,
            continuation = "For more matches, call pak_search_text with the group's query, nextOffset as offset, this revision, and the same source/pathQuery.",
            groups = queries.Select((query, q) => new { query, total = totals[q],
                nextOffset = items[q].Count < totals[q] ? (int?)items[q].Count : null, files = GroupHits(items[q]) }).ToArray() });
    }), ct);

    public Task<object> Extract(string entryId, string? revision, CancellationToken ct) => Run<object>(async () =>
    {
        var s = Load(revision, ct);
        Fresh(s, ct);
        var entry = Entry(s, entryId);
        var bytes = Read(s, entry, ct);
        var directory = Path.Combine(Store, "exports", Guid.NewGuid().ToString("N"));
        var path = Output(directory, entry.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, ct);
        Fresh(s, ct);
        var result = new { revision = s.Revision, entry, sha256 = Hash(bytes), file = path,
            archive = s.Archives.SingleOrDefault(a => a.Source == entry.Source && a.Archive == entry.Archive),
            looseFile = entry.Storage == "loose" ? s.LooseFiles.Single(f => f.Source == entry.Source && f.Path == entry.Path) : null,
            meaning = "Original file bytes exported without transformation." };
        await Save(Path.Combine(directory, "provenance.json"), result, ct);
        return result;
    }, ct);
}
