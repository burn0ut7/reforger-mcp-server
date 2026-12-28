using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

[McpServerToolType]
public sealed class PakTools(PakStore store)
{
    private static async Task<object> Report(Func<Task<object>> action)
    {
        try { return await action(); }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException))
        { throw new McpException(ex.Message); }
    }

    [McpServerTool(Name = "pak_prepare", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Replace disk catalogue from configured roots or workbench_project_context projectToken. Unchanged archives are reused from the previous catalogue. Project scope uses loaded addons; includeAvailable adds available addons; addonGuids filters. Failure retires previous catalogue. Disk data excludes unsaved edits and effective override resolution.")]
    public Task<object> Prepare(string? projectToken = null, bool includeAvailable = false, string[]? addonGuids = null, CancellationToken cancellationToken = default)
        => Report(async () => ToolOutput.PakPrepared(await store.Prepare(cancellationToken, projectToken, includeAvailable, addonGuids)));

    [McpServerTool(Name = "pak_search", ReadOnly = true, OpenWorld = false)]
    [Description("Search catalogue paths by case-insensitive all-term query; empty query lists. items are entryIds. kind=all|script|sound|audio-config|prefab|config|layout|material. source is an exact label/GUID. revision pins catalogue identity; nextOffset continues the same filters.")]
    public Task<object> Search(string query = "", string kind = "all", string? extension = null, string? source = null,
        int offset = 0, int limit = 20, string? revision = null, CancellationToken cancellationToken = default)
        => Report(async () => ToolOutput.PakSearch(await store.Search(query, kind, extension, source, offset, limit, revision, cancellationToken)));

    [McpServerTool(Name = "pak_read", ReadOnly = true, OpenWorld = false)]
    [Description("Read UTF-8 lines by entryId OR reads (1-8 {entryId,offset,limit}; defaults 0/20). Offsets zero-based; lines are \"number: text\", one-based; limit=1-100, default 20. Batch limits total <=200; response <=32 KiB with per-item errors/nextOffset and limited flag. Lines clip at 2000 characters; revision pins catalogue identity.")]
    public Task<object> Read(string? entryId = null, int offset = 0, int limit = 20, string? revision = null,
        PakReadRequest[]? reads = null, CancellationToken cancellationToken = default) => Report(async () =>
        {
            if ((entryId is null) == (reads is null)) throw new ArgumentException("Supply either entryId or reads.");
            if (reads is null) return ToolOutput.PakRead(await store.ReadText(entryId!, offset, Math.Min(limit, 100), revision, cancellationToken));
            if (offset != 0 || limit != 20) throw new ArgumentException("Batch offsets/limits belong inside reads.");
            return ToolOutput.PakRead(await store.ReadBatch(reads, revision, cancellationToken));
        });

    [McpServerTool(Name = "pak_search_text", ReadOnly = true, OpenWorld = false)]
    [Description("Search readable scripts, prefabs, layouts and resource text; case-insensitive all-term line match. pathQuery filters entry paths; no inherited-value resolution. query OR queries (1-8); limit is per query: default 20, or 3 (at most 20) with queries. files groups \"number: text\" matches by entryId; total, offset, limit and nextOffset count matching lines. nextOffset continues a single query with the same filters.")]
    public Task<object> SearchText(string? query = null, string pathQuery = "", int offset = 0, int? limit = null,
        string? revision = null, string? source = null, string[]? queries = null, CancellationToken cancellationToken = default)
        => Report(async () =>
        {
            if ((query is null) == (queries is null)) throw new ArgumentException("Supply either query or queries.");
            if (queries is null) return ToolOutput.PakText(await store.SearchText(query!, pathQuery, offset, limit ?? 20, revision, cancellationToken, source));
            if (offset != 0) throw new ArgumentException("offset pages a single query; use query.");
            return ToolOutput.PakText(await store.SearchBatch(queries, pathQuery, source, revision, cancellationToken, limit ?? 3));
        });

    [McpServerTool(Name = "script_api", ReadOnly = true, OpenWorld = false)]
    [Description("Look up Enforce declarations. names (1-8 exact types): declaration, base chain, derived types, modded declarations and own members. members filters signatures by all terms, across bases and mods of names, or across every type without names. Members are \"line: signature\" at entryId:line. limit=1-200 members per type.")]
    public Task<object> Api(string[]? names = null, string? members = null, int limit = 60, string? revision = null, CancellationToken cancellationToken = default)
        => Report(() => store.Analyze<object>(revision, cancellationToken, corpus =>
        {
            var terms = PakStore.Terms(members ?? "");
            if (limit is < 1 or > 200) throw new ArgumentException("limit must be 1-200.");
            if (names is null ? terms.Length == 0 : names.Length is < 1 or > 8 || names.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("Supply 1-8 names, members, or both.");
            var index = corpus.Scripts(cancellationToken);
            if (names is null) { var found = ToolOutput.Compact(index.Members(terms, limit)); found.Insert(0, "revision", corpus.Revision); return found; }
            return new { revision = corpus.Revision, types = names.Distinct().Select(n => ToolOutput.Compact(index.Type(n.Trim(), terms, limit))).ToArray() };
        }));

    [McpServerTool(Name = "pak_resolve", ReadOnly = true, OpenWorld = false)]
    [Description("Combine a stored prefab, config or layout with its whole parent chain. resource=entryId, path or {GUID}path. Without find: outline of components and child blocks; find returns the merged blocks or values whose name contains all terms. \u00abN marks the chain entry that supplied a value. Disk inheritance only: same-path overrides in other addons are listed, not merged. { … } marks a nested block folded to fit limit (1-400 lines); find it by name.")]
    public Task<object> Resolve(string resource, string? find = null, int limit = 120, string? revision = null, CancellationToken cancellationToken = default)
        => Report(() => store.Analyze<object>(revision, cancellationToken, corpus =>
        {
            if (limit is < 1 or > 400) throw new ArgumentException("limit must be 1-400.");
            return ToolOutput.Compact(ResourceResolver.Resolve(corpus, resource, PakStore.Terms(find ?? ""), limit));
        }));

    [McpServerTool(Name = "addon_check", ReadOnly = true, OpenWorld = false)]
    [Description("Check an authored addon folder (absolute path, containing its .gproj) against the catalogue and the dependency addons beside it: missing resources, wrong or duplicate GUIDs, unknown classes in prefabs/configs/layouts, malformed blocks and missing text labels. Does not compile scripts or change files.")]
    public Task<object> Check(string addonDirectory, int limit = 40, CancellationToken cancellationToken = default)
        => Report(() => store.Analyze<object>(null, cancellationToken, corpus =>
        {
            if (limit is < 1 or > 200) throw new ArgumentException("limit must be 1-200.");
            return ToolOutput.Compact(AddonCheck.Check(corpus, addonDirectory, limit, cancellationToken));
        }));

    [McpServerTool(Name = "pak_extract", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Extract original entryId bytes to a new managed export, up to 64 MiB; no resource conversion.")]
    public Task<object> Extract(string entryId, string? revision = null, CancellationToken cancellationToken = default)
        => Report(() => store.Extract(entryId, revision, cancellationToken));
}
