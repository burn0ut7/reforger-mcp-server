using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ReforgerMcp;

// Combines a stored prefab, config or layout with every parent it names.
internal static class ResourceResolver
{
    internal static object Resolve(PakStore.Corpus corpus, string resource, string[] terms, int limit)
    {
        var sources = new List<string>();
        var missing = new List<string>();
        var first = Find(corpus, resource, null) ?? throw new ArgumentException("Unknown resource. Use an entryId, a path or a {GUID}path reference to a text resource.");
        var templates = new Dictionary<string, int>();
        // The chain is numbered first, so «0 is the resource, «1 its parent and so on.
        var files = new List<(PakText Text, EnfusionNode Tree)>();
        for (var text = first; text is not null;)
        {
            if (sources.Contains(text.EntryId)) throw new InvalidDataException("Inheritance loop at " + text.EntryId);
            if (files.Count == 32) throw new InvalidDataException("Inheritance exceeds 32 parents.");
            var tree = EnfusionText.Parse(corpus.Text(text));
            EnfusionText.Mark(tree, files.Count);
            files.Add((text, tree)); sources.Add(text.EntryId);
            var parent = Root(tree, text).Parent;
            if (parent is null) break;
            var next = Find(corpus, parent, text.EntryId);
            if (next is null) missing.Add(parent);
            text = next;
        }
        foreach (var (text, tree) in files) Expand(Root(tree, text), text.EntryId, 0, true);
        var root = Root(files[^1].Tree, files[^1].Text);
        for (int i = files.Count - 2; i >= 0; i--) EnfusionText.Merge(root, Root(files[i].Tree, files[i].Text));

        var others = corpus.Paths[PathOf(first.EntryId)].Where(t => t.Sha256 != first.Sha256).DistinctBy(t => t.Sha256).Select(t => t.EntryId).ToArray();
        var lines = terms.Length == 0 ? Outline(root).ToList() : Matches(root, terms, int.MaxValue).ToList();
        // A large match keeps its own values and folds nested blocks until it fits.
        for (int depth = 4; terms.Length > 0 && lines.Count > limit && depth > 1; depth--) lines = Matches(root, terms, depth).ToList();
        return new
        {
            revision = corpus.Revision, chain = sources.Take(files.Count).ToArray(),
            templates = templates.Count == 0 ? null : templates.OrderBy(t => t.Value).Select(t => "«" + t.Value + " " + t.Key).Where(t => terms.Length == 0 || lines.Any(l => l.EndsWith(t[..t.IndexOf(' ')], StringComparison.Ordinal))).ToArray(),
            missingParents = missing.Count == 0 ? null : missing.Distinct().ToArray(),
            samePathElsewhere = others.Length == 0 ? null : others.Take(5).ToArray(),
            total = lines.Count, limited = lines.Count > limit ? (bool?)true : null, lines = lines.Take(limit).ToArray()
        };

        static EnfusionNode Root(EnfusionNode tree, PakText text) => tree.Children.FirstOrDefault(c => c.Block) ?? throw new InvalidDataException("No resource block in " + text.EntryId);

        // Components and config objects can start from their own template file. Child entities stay references.
        void Expand(EnfusionNode node, string from, int depth, bool root)
        {
            foreach (var child in node.Children) Expand(child, from, depth, false);
            if (root || node.Parent is null || !node.Parent.EndsWith(".ct", StringComparison.OrdinalIgnoreCase) && !node.Parent.EndsWith(".conf", StringComparison.OrdinalIgnoreCase)) return;
            if (depth == 16) throw new InvalidDataException("Template nesting exceeds 16 levels at " + from);
            if (Find(corpus, node.Parent, from) is not { } template) { missing.Add(node.Parent); return; }
            if (!templates.TryGetValue(template.EntryId, out var origin)) templates[template.EntryId] = origin = files.Count + templates.Count;
            var tree = EnfusionText.Parse(corpus.Text(template));
            EnfusionText.Mark(tree, origin);
            var basis = Root(tree, template);
            Expand(basis, template.EntryId, depth + 1, basis.Parent is null);
            EnfusionText.Merge(basis, new() { Head = node.Head, Block = true, Children = [.. node.Children] });
            node.Children.Clear();
            node.Children.AddRange(basis.Children);
        }

        static string PathOf(string id) { var at = id.IndexOf(".pak/", StringComparison.OrdinalIgnoreCase); return at >= 0 ? id[(at + 5)..] : id[(id.IndexOf("/@loose/", StringComparison.Ordinal) + 8)..]; }
    }

    // A parent in the same source wins, then the archive closest to the original game data.
    private static PakText? Find(PakStore.Corpus corpus, string resource, string? from)
    {
        var path = resource.Trim('"');
        if (path.StartsWith('{')) path = path[(path.IndexOf('}') + 1)..];
        if (from is null && corpus.Texts.FirstOrDefault(t => t.EntryId == path) is { } exact) return exact;
        var source = from?[..(from.IndexOf('/') + 1)];
        return corpus.Paths[path].Where(t => t.EntryId != from).OrderByDescending(t => source is not null && t.EntryId.StartsWith(source, StringComparison.Ordinal))
            .ThenByDescending(t => corpus.Rank(t.EntryId)).FirstOrDefault();
    }

    private static string Name(EnfusionNode node) => EnfusionText.Reference().Replace(node.Head, "").Trim();

    private static IEnumerable<string> Outline(EnfusionNode root)
    {
        yield return Name(root);
        foreach (var node in root.Children)
        {
            if (!node.Block) { yield return " " + node.Head + " «" + node.Origin; continue; }
            yield return " " + Name(node) + (node.Children.Any(c => c.Block) ? " {" : " { " + node.Children.Count + " values }") + " «" + node.Origin;
            foreach (var child in node.Children.Where(c => c.Block)) yield return "  " + Name(child) + " «" + child.Origin;
        }
    }

    private static IEnumerable<string> Matches(EnfusionNode root, string[] terms, int depth)
    {
        var results = new List<string>();
        Visit(root, "");
        return results;

        void Visit(EnfusionNode node, string path)
        {
            foreach (var child in node.Children)
            {
                if (terms.All(t => child.Head.Contains(t, StringComparison.OrdinalIgnoreCase)))
                {
                    if (path.Length > 0) results.Add("in " + path);
                    results.AddRange(EnfusionText.Print(child, 1, -1, depth));
                }
                else if (child.Block) Visit(child, path.Length == 0 ? Name(child) : path + " > " + Name(child));
            }
        }
    }
}

// Finds broken links in an authored addon folder before Workbench loads it.
internal static partial class AddonCheck
{
    private sealed record Use(string File, int Line, string Value);
    private sealed record Found(string File, int Line, string Problem, string Value);
    private const long MaxFile = 16 * 1024 * 1024;
    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase) { ".et", ".conf", ".layout" };
    private static readonly HashSet<string> Readable = new(Blocks, StringComparer.OrdinalIgnoreCase)
        { ".c", ".ent", ".layer", ".emat", ".acp", ".sig", ".ptc", ".agf", ".agr", ".ast", ".imageset", ".styles" };

    [GeneratedRegex("\\{([0-9A-Fa-f]{16})\\}([^\"{}\\r\\n|]+\\.[A-Za-z0-9]+)")]
    private static partial Regex Link();
    // Some values continue into the resource, as in `path.conf/Entry.Field`.
    [GeneratedRegex("^.*?\\.(?:et|conf|layout|emat|ent|c|acp|edds|xob|wav|sig|ptc|agf|agr|asi|ast|anm)(?=/)|^.*$", RegexOptions.IgnoreCase)]
    private static partial Regex Resource();
    [GeneratedRegex("([A-Za-z_]\\w*) \"\\{[0-9A-Fa-f]{16}\\}\"")]
    private static partial Regex Instance();
    [GeneratedRegex("^\\s*Name \"\\{([0-9A-Fa-f]{16})\\}([^\"]*)\"", RegexOptions.Multiline)]
    private static partial Regex Meta();
    [GeneratedRegex("\\bGUID \"([0-9A-Fa-f]{16})\"")]
    private static partial Regex ProjectGuid();
    [GeneratedRegex("Dependencies\\s*\\{([^}]*)\\}")]
    private static partial Regex Dependencies();
    [GeneratedRegex("\"#([A-Za-z0-9_]+-[A-Za-z0-9_.-]+)\"")]
    private static partial Regex Label();
    [GeneratedRegex("\\bId \"([^\"]+)\"")]
    private static partial Regex LabelId();

    private static IEnumerable<string> Files(string root) => Directory.EnumerateFiles(root, "*", new EnumerationOptions
    { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
        .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar).SkipLast(1).Any(p => p.StartsWith('.')));

    internal static object Check(PakStore.Corpus corpus, string addonDirectory, int limit, CancellationToken ct)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(addonDirectory));
        if (!Path.IsPathFullyQualified(addonDirectory) || !Directory.Exists(root)) throw new ArgumentException("addonDirectory must be an existing absolute folder.");
        PakStore.NoLinks(root);
        var project = Directory.EnumerateFiles(root, "*.gproj").FirstOrDefault() ?? throw new ArgumentException("addonDirectory must directly contain the addon's .gproj file.");
        var problems = new List<Found>();
        var declared = Dependencies().Match(File.ReadAllText(project)) is { Success: true } d
            ? Regex.Matches(d.Groups[1].Value, "[0-9A-Fa-f]{16}").Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];

        // Dependencies authored beside this addon are not in the catalogue, so their files are read directly.
        var siblings = new List<string>();
        foreach (var folder in Directory.EnumerateDirectories(Path.GetDirectoryName(root)!))
            if (folder != root && Directory.EnumerateFiles(folder, "*.gproj").FirstOrDefault() is { } other &&
                ProjectGuid().Match(File.ReadAllText(other)) is { Success: true } g && declared.Contains(g.Groups[1].Value)) siblings.Add(folder);

        var guids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var authored = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase); // Path to its GUID.
        var types = new HashSet<string>();
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var links = new List<Use>(); var instances = new List<Use>(); var texts = new List<Use>();
        int checkedFiles = 0;
        var gate = new Lock();
        foreach (var folder in siblings.Prepend(root))
        {
            var own = folder == root;
            // Metadata is merged in path order so the same folder always gives the same report.
            var metas = new ConcurrentBag<(string Path, string Id, string Named)>();
            Parallel.ForEach(Files(folder), new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount), CancellationToken = ct }, file =>
            {
                var path = Path.GetRelativePath(folder, file).Replace('\\', '/');
                var extension = Path.GetExtension(file).ToLowerInvariant();
                var meta = extension == ".meta";
                if (!meta) lock (gate) authored.TryAdd(path, null);
                if (!meta && extension is not (".st" or ".c") && !(own && Readable.Contains(extension)) || new FileInfo(file).Length > MaxFile) return;
                var text = File.ReadAllText(file);
                if (meta)
                {
                    if (Meta().Match(text) is { Success: true } name) metas.Add((path[..^5], name.Groups[1].Value, name.Groups[2].Value));
                    return;
                }
                if (extension == ".st") { lock (gate) foreach (Match id in LabelId().Matches(text)) labels.Add(id.Groups[1].Value); return; }
                if (extension == ".c") { var parsed = ScriptParser.Parse(text); lock (gate) foreach (var type in parsed) types.Add(type.Name); }
                if (!own) return;
                Read(path, extension, text);
            });
            foreach (var (path, id, named) in metas.OrderBy(m => m.Path, StringComparer.Ordinal))
            {
                if (own && !File.Exists(Path.Combine(folder, path))) problems.Add(new(path + ".meta", 0, "meta file has no resource", path));
                else if (own && !named.Equals(path, StringComparison.OrdinalIgnoreCase)) problems.Add(new(path + ".meta", 0, "meta file still names another path", named));
                if (own && guids.TryGetValue(id, out var taken) && !taken.Equals(path, StringComparison.OrdinalIgnoreCase))
                    problems.Add(new(path + ".meta", 0, "GUID already used by another file", "{" + id + "}" + taken));
                guids.TryAdd(id, path);
                authored[path] = id;
            }
        }
        links.Sort(Order); instances.Sort(Order); texts.Sort(Order);
        static int Order(Use a, Use b) => string.CompareOrdinal(a.File, b.File) is var c and not 0 ? c : a.Line.CompareTo(b.Line);

        void Read(string path, string extension, string text)
        {
            var blocks = Blocks.Contains(extension);
            string? malformed = null;
            if (blocks) try { EnfusionText.Parse(text); } catch (InvalidDataException ex) { malformed = ex.Message; }
            var localLinks = new List<Use>(); var localInstances = new List<Use>(); var localTexts = new List<Use>();
            var number = 0;
            foreach (var line in text.Split('\n'))
            {
                number++;
                if (!line.Contains('"') || extension == ".c" && line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                if (line.Contains('{'))
                {
                    foreach (Match m in Link().Matches(line)) localLinks.Add(new(path, number, Resource().Match(m.Value).Value));
                    if (blocks) foreach (Match m in Instance().Matches(line)) localInstances.Add(new(path, number, m.Groups[1].Value));
                }
                if (line.Contains("\"#", StringComparison.Ordinal)) foreach (Match m in Label().Matches(line)) localTexts.Add(new(path, number, m.Groups[1].Value));
            }
            lock (gate)
            {
                checkedFiles++;
                if (malformed is not null) problems.Add(new(path, 0, "malformed blocks", malformed));
                links.AddRange(localLinks); instances.AddRange(localInstances); texts.AddRange(localTexts);
            }
        }

        // Labels are only judged when this project owns strings with the same prefix.
        var prefixes = labels.Where(l => l.Contains('-')).Select(l => l[..l.IndexOf('-')]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var label in texts.Where(t => prefixes.Contains(t.Value[..t.Value.IndexOf('-')]) && !labels.Contains(t.Value) &&
            // Scripts build some labels from a prefix and a value.
            !(t.File.EndsWith(".c", StringComparison.OrdinalIgnoreCase) && labels.Any(l => l.StartsWith(t.Value, StringComparison.OrdinalIgnoreCase)))))
            problems.Add(new(label.File, label.Line, "text label not in the string table", "#" + label.Value));

        var scripts = corpus.Scripts(ct);
        var game = new List<(Use Use, string Id, string Path)>();
        foreach (var link in links)
        {
            var id = link.Value[1..17]; var path = link.Value[18..];
            if (authored.TryGetValue(path, out var known) && known is not null)
            { if (!known.Equals(id, StringComparison.OrdinalIgnoreCase)) game.Add((link, id, path)); }
            else if (guids.TryGetValue(id, out var moved)) problems.Add(new(link.File, link.Line, "path is outdated; the GUID belongs to " + moved, link.Value));
            else game.Add((link, id, path));
        }
        var unknown = instances.Where(i => !types.Contains(i.Value) && !scripts.Has(i.Value)).ToArray();
        // Installed files carry no meta data, so their GUIDs and native class names are confirmed by how other resources use them.
        var (used, classes) = Usage(corpus, game.Select(g => g.Id), unknown.Select(u => u.Value), ct);
        // Only an unrecognized GUID without an authored path needs a catalogue membership test.
        var installed = game.Where(g => !used.ContainsKey(Id(g.Id)) && !authored.ContainsKey(g.Path))
            .Select(g => g.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (installed.Count > 0) installed.IntersectWith(corpus.Entries.Select(e => e.Path));
        foreach (var (link, id, path) in game)
        {
            used.TryGetValue(Id(id), out var paths);
            // The installed game contains a few broken links of its own; a copied one is not this addon's fault.
            if (paths?.ContainsKey(path) == true) continue;
            var problem = authored.TryGetValue(path, out var actual) ? actual is null ? "resource has no meta file yet; open it once in Workbench" : "wrong GUID; the file has {" + actual + "}"
                : paths is not null ? "GUID belongs to " + paths.Keys.First()
                : installed.Contains(path) ? "unconfirmed GUID; no installed resource uses it" : "resource not found";
            problems.Add(new(link.File, link.Line, problem, link.Value));
        }
        foreach (var item in unknown.Where(u => !classes.ContainsKey(u.Value))) problems.Add(new(item.File, item.Line, "unknown class", item.Value));

        var grouped = problems.GroupBy(p => (p.Problem, p.Value)).Select(g => new
        {
            problem = g.Key.Problem, value = g.Key.Value,
            at = g.Take(3).Select(p => p.Line == 0 ? p.File : p.File + ":" + p.Line).ToArray(), more = g.Count() > 3 ? (int?)(g.Count() - 3) : null
        }).ToArray();
        return new
        {
            revision = corpus.Revision, addon = Path.GetFileName(root), checkedFiles, references = links.Count,
            authoredDependencies = siblings.Select(Path.GetFileName).ToArray(), problemTotal = grouped.Length, problems = grouped.Take(limit).ToArray()
        };
    }

    // Reads raw bytes: references and instances both start with `"{GUID}`.
    private static (ConcurrentDictionary<ulong, ConcurrentDictionary<string, byte>> Guids, ConcurrentDictionary<string, byte> Classes) Usage(
        PakStore.Corpus corpus, IEnumerable<string> ids, IEnumerable<string> names, CancellationToken ct)
    {
        var wantedIds = ids.Select(Id).ToHashSet(); var wantedNames = names.ToHashSet(StringComparer.Ordinal);
        var nameLookup = wantedNames.GetAlternateLookup<ReadOnlySpan<char>>();
        var longest = wantedNames.Select(n => n.Length).DefaultIfEmpty().Max();
        var guids = new ConcurrentDictionary<ulong, ConcurrentDictionary<string, byte>>();
        var classes = new ConcurrentDictionary<string, byte>();
        if (wantedIds.Count + wantedNames.Count == 0) return (guids, classes);
        using var pool = new PakArchive.ScanBuffers();
        // Partition an indexed list like text search. A shared enumerator hands adjacent
        // large terrain files to every worker, starving ordinary reads behind the two large slots.
        var documents = corpus.Texts.DistinctBy(t => t.Sha256).ToArray();
        Parallel.ForEach(documents, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount), CancellationToken = ct }, item =>
        {
            using var lease = pool.Rent(item.Length, ct);
            var text = corpus.Bytes(item, lease.Buffers);
            for (int at = 0, step; (step = text[at..].IndexOf("\"{"u8)) >= 0; at += 2)
            {
                at += step;
                if (at + 19 >= text.Length) break;
                if (text[at + 18] != '}' || !ulong.TryParse(text.Slice(at + 2, 16), NumberStyles.AllowHexSpecifier, null, out var id)) continue;
                var rest = text[(at + 19)..];
                if (rest[0] != '"')
                {
                    if (!wantedIds.Contains(id)) continue;
                    var end = rest.IndexOf((byte)'"');
                    if (end is > 0 and < 1024) guids.GetOrAdd(id, _ => new(StringComparer.OrdinalIgnoreCase)).TryAdd(Encoding.UTF8.GetString(rest[..end]), 0);
                    continue;
                }
                if (longest == 0) continue;
                var before = text[Math.Max(0, at - longest - 2)..Math.Max(0, at - 1)];
                var name = before[(before.LastIndexOfAny(" \n\t"u8) + 1)..];
                if (name.IsEmpty) continue;
                var chars = lease.Buffers.Chars(name.Length);
                int count = Encoding.UTF8.GetChars(name, chars);
                if (nameLookup.TryGetValue(chars[..count], out var word)) classes.TryAdd(word, 0);
            }
        });
        return (guids, classes);
    }
    private static ulong Id(string guid) => ulong.Parse(guid, NumberStyles.AllowHexSpecifier);
}
