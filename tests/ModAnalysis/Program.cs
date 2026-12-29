using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using ReforgerMcp;

// Script lookup, inheritance merging and addon checks against a small synthetic game and addon.
var root = Path.GetFullPath(Path.Combine(".temp", "mod-analysis-tests", Guid.NewGuid().ToString("N")));
var game = Path.Combine(root, "game"); var mod = Path.Combine(root, "mods", "MyMod"); var library = Path.Combine(root, "mods", "Library");
void Write(string folder, string path, string text)
{ var full = Path.Combine(folder, path); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllText(full, text); }
void Check(bool value, string name) { if (!value) throw new Exception(name); Console.WriteLine("PASS " + name); }

void CheckScanBuffers()
{
    Directory.CreateDirectory(root);
    var path = Path.Combine(root, "payloads.dat");
    var raw = new byte[130_007];
    new Random(9).NextBytes(raw);
    using var packed = new MemoryStream();
    using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, true)) zlib.Write(raw);
    var payload = packed.ToArray();
    var broken = payload.ToArray();
    broken[^1] ^= 1;
    File.WriteAllBytes(path, [.. payload, .. "abc"u8, .. broken]);
    using var file = File.OpenHandle(path);
    var zipped = new PakEntry("game", "test.pak", "large.et", 0, payload.Length, raw.Length, 262);
    var plain = new PakEntry("game", "test.pak", "small.et", payload.Length, 3, 3, 0);
    using var pool = new PakArchive.ScanBuffers();
    using var first = pool.Rent(raw.Length, default);
    using var second = pool.Rent(raw.Length, default);
    var read = first.Buffers.Read(file, zipped, default);
    Check(second.Buffers.Read(file, plain, default).SequenceEqual("abc"u8) && read.SequenceEqual(raw),
        "simultaneous scan leases have independent payloads");
    Check(first.Buffers.Read(file, plain, default).SequenceEqual("abc"u8) &&
        first.Buffers.Read(file, plain with { StoredBytes = 0, OriginalBytes = 0 }, default).IsEmpty,
        "shorter raw reads never expose a previous payload's tail");
    foreach (var bad in new[] { plain with { OriginalBytes = 2 }, plain with { Offset = long.MaxValue },
        zipped with { OriginalBytes = raw.Length - 1 }, zipped with { StoredBytes = 5 },
        zipped with { StoredBytes = 16 }, zipped with { Offset = payload.Length + 3 } })
    {
        try { first.Buffers.Read(file, bad, default); throw new Exception("Invalid payload accepted"); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { }
    }
    Check(first.Buffers.Read(file, zipped, default).SequenceEqual(raw), "length and checksum failures preserve the next scan");
    const int big = 5 << 20;
    using var left = pool.Rent(big, default);
    using var right = pool.Rent(big, default);
    using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
    try { using var third = pool.Rent(big, cancel.Token); throw new Exception("Large read gate exceeded"); }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    using var small = pool.Rent(3, default);
    Check(small.Buffers.Read(file, plain, default).SequenceEqual("abc"u8), "large read waits are cancellable and independent of ordinary reads");
}
CheckScanBuffers();

var types = ScriptParser.Parse("""
/*! Base doc */
class Base<Class T> : Managed
{
	//! Gets the range.
	//! \return meters
	proto external float GetRange();
	[Attribute("1;2}", desc: "a ] b { c")]
	protected ref array<int> m_aValues = {1, 2, 3};
	static const string TEXT = "} class Fake {";
	/* class Hidden { */
#ifdef PLATFORM
	void Start(int a, float b = 1.0)
	{
#else
	void Start()
	{
#endif
		if (a) { Print("}"); }
	}
	void Base() { }
}
modded class SCR_Thing extends SCR_Other { override void EOnInit(IEntity owner) { int local; } }
enum EKind : EParent { ONE, TWO = 4, THREE }
class Empty {}
""");
Check(types.Select(t => t.Name).SequenceEqual(["Base", "SCR_Thing", "EKind", "Empty"]), "types survive braces in strings, comments and conditions");
Check(types[0].Base == "Managed" && types[1] is { Modded: true, Base: "SCR_Other" } && types[2].Base == "EParent", "bases of generic, extends and enum declarations");
Check(types[0].Members.Select(m => m.Signature).SequenceEqual(["proto external float GetRange()",
    "[Attribute] protected ref array<int> m_aValues = {1, 2, 3}", "static const string TEXT = \"} class Fake {\"",
    "void Start(int a, float b = 1.0)", "void Base()"]), "member signatures without bodies or locals");
Check(types[0].Members[0] is { Line: 6, Doc: "Gets the range. \\return meters" }, "member line and documentation");
Check(types[0].Members[4].Line == 20, "lines stay correct after a skipped condition branch");
Check(types[2].Members.Select(m => m.Signature).SequenceEqual(["ONE", "TWO = 4", "THREE"]), "enum values");

Write(game, "scripts/Game/Radio.c", "class BaseRadio\n{\n\tproto external float GetRange();\n}\nclass SCR_Radio : BaseRadio\n{\n\tvoid Tune(int f) {}\n}\n");
Write(game, "scripts/Game/Mods.c", "modded class SCR_Radio\n{\n\tvoid MyRangeBoost() {}\n}\n");
Write(game, "Prefabs/Base.et", """
GenericEntity {
 ID "1"
 components {
  RigidBody "{1000000000000001}" {
   Mass 5
   Static 1
  }
  SCR_Radio "{1000000000000002}" : "{AAAAAAAAAAAAAA01}Prefabs/Radio.ct" {
   Power 9
  }
 }
}
""");
Write(game, "Prefabs/Radio.ct", "SCR_Radio \"{1000000000000009}\" {\n Power 1\n Range 100\n Labels {\n  A B\n }\n}\n");
Write(game, "Prefabs/Child.et", """
GenericEntity : "{AAAAAAAAAAAAAA02}Prefabs/Base.et" {
 ID "2"
 components {
  RigidBody "{1000000000000001}" {
   Mass 7
  }
  MeshObject "{1000000000000003}" {
   Object "{AAAAAAAAAAAAAA03}Assets/a.xob"
  }
 }
}
""");
Write(game, "Prefabs/Orphan.et", "GenericEntity : \"{AAAAAAAAAAAAAAFF}Prefabs/Gone.et\" {\n}\n");
Write(game, "Assets/a.xob", "binary");
Write(game, "UI/one.layout", "FrameWidgetClass {\n Name \"Root\" Slot FrameWidgetSlot { Anchor 0 0 1 1 } {\n  TextWidgetClass \"{1000000000000004}\" { Name \"T\" }\n }\n}\n");
var store = new PakStore(new Configuration { DataDirectory = Path.Combine(root, "store"), UnpackedDirectories = new() { ["game"] = game } });
await store.Prepare(default);
var tools = new PakTools(store);
JsonObject Node(object value) => JsonSerializer.SerializeToNode(value, ToolOutput.Json)!.AsObject();
string[] Lines(JsonObject o, string name = "lines") => [.. o[name]!.AsArray().Select(l => l!.GetValue<string>())];
async Task<bool> Rejected(Func<Task<object>> action) { try { await action(); return false; } catch (ModelContextProtocol.McpException) { return true; } }

var api = Node(await tools.Api(["SCR_Radio"]))["types"]![0]!;
Check(api["inherits"]![0]!.GetValue<string>() == "BaseRadio" && api["moddedIn"]!.AsArray().Count == 1 &&
    api["members"]![0]!["members"]![0]!.GetValue<string>() == "7: void Tune(int f)", "class lookup lists bases, mods and own members");
var range = Node(await tools.Api(["SCR_Radio"], "range"))["types"]![0]!["members"]!.AsArray();
Check(range.Count == 2 && range[0]!["declaredBy"]!.GetValue<string>() == "BaseRadio" && range[1]!["members"]![0]!.GetValue<string>().Contains("MyRangeBoost"),
    "member filter covers bases and modded declarations");
Check(Node(await tools.Api(members: "proto getrange"))["memberTotal"]!.GetValue<int>() == 1, "member search without a class");
var unknown = Node(await tools.Api(["SCR_Radoi"]))["types"]![0]!;
Check(unknown["error"] is not null && Lines(unknown.AsObject(), "similar").Contains("SCR_Radio"), "unknown class suggests similar names");
Check(await Rejected(() => tools.Api()) && await Rejected(() => tools.Api(["a"], limit: 0)), "invalid lookups are rejected");

var outline = Node(await tools.Resolve("Prefabs/Child.et"));
Check(outline["chain"]!.AsArray().Count == 2 && Lines(outline).SequenceEqual(["GenericEntity", " ID \"2\" «0", " components { «1", "  RigidBody «1", "  SCR_Radio : «1", "  MeshObject «0"]) ||
    Lines(outline).SequenceEqual(["GenericEntity", " ID \"2\" «0", " components { «1", "  RigidBody «1", "  SCR_Radio «1", "  MeshObject «0"]), "outline merges components with their origin");
var body = Lines(Node(await tools.Resolve("{AAAAAAAAAAAAAA05}Prefabs/Child.et", "RigidBody")));
Check(body.Contains("  Mass 7 «0") && body.Contains("  Static 1"), "child value replaces the parent value and keeps the rest");
var radio = Node(await tools.Resolve("Prefabs/Child.et", "SCR_Radio"));
Check(Lines(radio).Contains("  Power 9") && Lines(radio).Contains("  Range 100 «2") && Lines(radio, "templates")[0].StartsWith("«2 "), "component templates supply values under the prefab's own");
Check(Lines(Node(await tools.Resolve("Prefabs/Orphan.et")), "missingParents").Length == 1, "missing parent is reported");
Check(Lines(Node(await tools.Resolve("UI/one.layout", "TextWidget"))).Contains("  Name \"T\""), "single-line layout blocks");
Check(await Rejected(() => tools.Resolve("Prefabs/None.et")), "unknown resource is rejected");

string Meta(string id, string path) => $"MetaFileClass {{\n Name \"{{{id}}}{path}\"\n}}\n";
Write(library, "addon.gproj", "GameProject {\n GUID \"BBBBBBBBBBBBBB01\"\n}\n");
Write(library, "Prefabs/Lib.et", "GenericEntity {\n}\n"); Write(library, "Prefabs/Lib.et.meta", Meta("BBBBBBBBBBBBBB02", "Prefabs/Lib.et"));
Write(library, "scripts/Game/Lib.c", "class LIB_Component : ScriptComponent {}\n");
Write(mod, "addon.gproj", "GameProject {\n GUID \"CCCCCCCCCCCCCC01\"\n Dependencies {\n  \"BBBBBBBBBBBBBB01\"\n }\n}\n");
Write(mod, "Prefabs/Good.et", """
GenericEntity : "{AAAAAAAAAAAAAA02}Prefabs/Base.et" {
 components {
  RigidBody "{1000000000000001}" {
  }
  LIB_Component "{2000000000000001}" {
   Parent "{BBBBBBBBBBBBBB02}Prefabs/Lib.et"
   Label "#MY-Known"
  }
 }
}
""");
Write(mod, "Prefabs/Good.et.meta", Meta("CCCCCCCCCCCCCC02", "Prefabs/Good.et"));
Write(mod, "Language/my.st", "Items {\n Item { Id \"MY-Known\" Target_en_us \"x\" }\n}\n");
var clean = Node(await tools.Check(mod));
Check(clean["problemTotal"]!.GetValue<int>() == 0 && clean["authoredDependencies"]![0]!.GetValue<string>() == "Library", "valid addon has no problems: " + clean.ToJsonString());
Write(mod, "Prefabs/Bad.et", """
GenericEntity : "{AAAAAAAAAAAAAA99}Prefabs/Base.et" {
 components {
  NoSuchComponent "{2000000000000002}" {
   A "{DDDDDDDDDDDDDD01}Prefabs/Nowhere.et"
   B "{BBBBBBBBBBBBBB03}Prefabs/Lib.et"
   C "{CCCCCCCCCCCCCC02}Prefabs/OldName.et"
   Label "#MY-Missing"
  }
 }
}
""");
Write(mod, "Prefabs/Bad.et.meta", Meta("CCCCCCCCCCCCCC02", "Prefabs/Bad.et"));
Write(mod, "UI/broken.layout", "FrameWidgetClass {\n A {\n}\n");
Write(mod, "scripts/Game/My.c", "// \"{DDDDDDDDDDDDDD02}Prefabs/Commented.et\"\nclass MY_X {}\n");
var found = Node(await tools.Check(mod))["problems"]!.AsArray().Select(p => p!["problem"]!.GetValue<string>()).ToArray();
foreach (var expected in new[] { "unconfirmed GUID", "unknown class", "resource not found", "wrong GUID; the file has {BBBBBBBBBBBBBB02}", "path is outdated",
    "text label not in the string table", "GUID already used by another file", "malformed blocks" })
    Check(found.Count(f => f.StartsWith(expected, StringComparison.Ordinal)) == 1, "addon check reports: " + expected);
Check(found.Length == 8, "addon check reports nothing else: " + string.Join("; ", found));
Write(mod, "Prefabs/MixedCase.et", "GenericEntity {\n A \"{DDDDDDDDDDDDDD05}assets/A.XOB\"\n}\n");
Check(Node(await tools.Check(mod))["problems"]!.AsArray().Any(p =>
    p!["problem"]!.GetValue<string>().StartsWith("unconfirmed GUID", StringComparison.Ordinal) &&
    p["value"]!.GetValue<string>() == "{DDDDDDDDDDDDDD05}assets/A.XOB"),
    "unconfirmed GUID distinguishes an installed binary path regardless of case");
Check(await Rejected(() => tools.Check(Path.Combine(root, "mods"))) && await Rejected(() => tools.Check("MyMod")), "folder without a project and relative paths are rejected");

var inspection = ToolOutput.Dialogs(new { state = "observed", processId = 1, scope = "x", disabledEditors = 1, expiresAt = "t", windows = new object[] {
    new { windowId = "w", title = "Ask", isEditor = false, truncated = false, text = new[] { "Save?" }, buttons = new object[] { new { buttonId = "b", text = "Yes", enabled = true }, new { buttonId = (string?)null, text = "Close", enabled = true } }, unsavedTabs = Array.Empty<string>() },
    new { windowId = "e", title = "Editor", isEditor = true, truncated = false, text = Array.Empty<string>(), buttons = Array.Empty<object>(), unsavedTabs = Array.Empty<string>() } } });
Check(inspection["windows"]!.AsArray().Count == 1 && inspection["windows"]![0]!["buttons"]!.AsArray().Count == 1 && inspection["scope"] is null, "dialog report keeps only what an answer needs");
var optional = ToolOutput.Schema(System.Text.Json.JsonSerializer.SerializeToElement(new { type = "object", properties = new Dictionary<string, object?> {
    ["path"] = new { type = new[] { "array", "null" }, items = new { type = new[] { "string", "null" } }, @default = (string?)null }, ["limit"] = new { type = "integer", @default = 5 }, ["type"] = new { type = "string" } }, required = new[] { "type" } })).GetRawText();
Check(optional == """{"type":"object","properties":{"path":{"type":"array","items":{"type":"string"}},"limit":{"type":"integer","default":5},"type":{"type":"string"}},"required":["type"]}""", "schema keeps types, defaults and required names");
var normal = ToolOutput.Native(new { state = "saved", expectedThread = 5, actualThread = 5, completed = 2, queued = 1, allocationsReleased = true, elapsedMs = 9 }, "op").ToString()!;
Check(!normal.Contains("Thread") && !normal.Contains("allocations") && normal.Contains("saved") && normal.Contains("elapsedMs") && normal.Contains("op"), "ordinary dispatch evidence omitted");
var odd = ToolOutput.Native(new { state = "uncertain", expectedThread = 5, actualThread = 6, completed = 1, allocationsReleased = false }).ToString()!;
Check(odd.Contains("actualThread") && odd.Contains("allocationsReleased") && odd.Contains("completed"), "unusual dispatch evidence kept");
var contract = System.Text.Json.JsonDocument.Parse("""{"properties":{"processId":{"type":"integer"},"world":{"type":"string"},"limit":{"type":"integer","default":5}},"required":["processId","world"]}""").RootElement;
Dictionary<string, System.Text.Json.JsonElement> Given(string json) => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(json)!;
Check(ToolOutput.ArgumentProblem(contract, Given("""{"processId":"x","worlds":"a"}""")) == "Missing required: world. processId must be integer. Unknown: worlds.", "missing, mistyped and unknown arguments named");
Check(ToolOutput.ArgumentProblem(contract, Given("""{"processId":5,"world":"a","limit":null}""")) is null && ToolOutput.ArgumentProblem(contract, null) == "Missing required: processId, world.", "valid and absent arguments");
var guided = System.Text.RegularExpressions.Regex.Matches(ServerGuide.Text, @"\b(?:workbench|pak|log|script|addon|capture)_[a-z_]+\b").Select(m => m.Value).Distinct().ToArray();
var offered = typeof(ServerGuide).Assembly.GetTypes().SelectMany(t => t.GetMethods()).SelectMany(m => m.GetCustomAttributes(typeof(ModelContextProtocol.Server.McpServerToolAttribute), false)).Select(a => ((ModelContextProtocol.Server.McpServerToolAttribute)a).Name).ToHashSet();
Check(ServerGuide.Text.Length < 2000 && guided.Length > 15 && guided.All(offered.Contains), "server instructions are short and name only existing tools");
Console.WriteLine("ALL PASSED");
