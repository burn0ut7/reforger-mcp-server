using System.Text.Json;
using ReforgerMcp;

int count = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); count++; Console.WriteLine("PASS " + message); }
var root = Path.Combine(Path.GetTempPath(), "reforger-hooks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(root, "src", "ReforgerMcp"));
try
{
    File.WriteAllText(Path.Combine(root, "src", "ReforgerMcp", "NativeWorkbench.cs"), """
        Call(0x123456); e.Q(image + 0x123456);
        CheckCode(exe, 0x234567); CheckCode(qt, 0x345678);
        foreach (var rva in new[] { 0x456789, 0x56789a }) CheckCode(exe, rva);
        Call(command.Action == "redo" ? 0x6789ab : 0x789abc);
        var flags = 0x10047a; var field = app + 0x164e; // Call(0xabcdef)
        e.Q(widgets + 0x987654);
        private const int ResourceLeakSuppressionRva = 0x89abcd;
        """);
    var hooks = NativeHookUpdate.Inventory(root);
    Check(hooks.Length == 7, "explicit Workbench hooks included; Qt, flags, fields and comments excluded");
    Check(hooks.Select(h => h.Rva).SequenceEqual(new[] { "123456", "234567", "456789", "56789a", "6789ab", "789abc", "89abcd" }), "inventory deterministic numeric order");
    Check(hooks[0].Uses.Length == 1 && hooks[0].Uses[0].Line == 1, "duplicate same-line use deduplicated with source provenance");
    var choicesPath = Path.Combine(root, "src", "ReforgerMcp", "NativeWorkbenchChoices.cs");
    File.WriteAllText(choicesPath, "ImportCall(0x2b59118); QtCall(0x987654); // ImportCall(0xabcdef)");
    var importHooks = NativeHookUpdate.Inventory(root);
    Check(importHooks.Length == 8 && importHooks.Any(h => h.Rva == "2b59118"),
        "Workbench import slot included without matching unrelated call names or comments");
    File.Delete(choicesPath);
    File.WriteAllText(Path.Combine(root, "src", "ReforgerMcp", "NativeWorkbench.Profile.cs"), """
        MaintenanceProfile Legacy = new(false,
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            0x123456, [0x234567], 0, 0);
        MaintenanceProfile Current = new(true,
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            0x111111, [0x222222], 0x333333, 0x444444);
        """);
    Check(NativeHookUpdate.Inventory(root, new string('a',64)).Length == 7, "legacy inventory excludes new profile operands");
    Check(NativeHookUpdate.Inventory(root, new string('b',64)).Select(h=>h.Rva).SequenceEqual(new[]{"111111","222222","333333","444444"}), "limited profile excludes unported legacy addresses");
    File.WriteAllText(Path.Combine(root, "src", "ReforgerMcp", "NativeWorkbench.Multiplayer.cs"), """
        MultiplayerProfile Legacy = new(0x123456, 0x200001ad);
        MultiplayerProfile Current = new(0x555555, 0x200001a6);
        """);
    Check(NativeHookUpdate.Inventory(root, new string('b',64)).Any(h => h.Rva == "555555"), "current multiplayer dependency inventoried");
    Check(!NativeHookUpdate.Inventory(root, new string('a',64)).Any(h => h.Rva == "555555"), "legacy excludes current multiplayer dependency");
    Check(!NativeHookUpdate.Inventory(root, new string('b',64)).Any(h => h.Rva == "200001a6"), "reflected process type ID excluded from addresses");
    var arraysPath = Path.Combine(root, "src", "ReforgerMcp", "NativeWorkbench.PropertyArrays.cs");
    File.WriteAllText(arraysPath, """
        ArrayAddProfile Legacy = new(0x123456, [0x234567]);
        ArrayAddProfile Current = new(0x666666, [0x777777, 0x666666]);
        """);
    var arrayHooks = NativeHookUpdate.Inventory(root, new string('b',64));
    Check(arrayHooks.Any(h => h.Rva == "666666") && arrayHooks.Any(h => h.Rva == "777777"),
        "array profile includes direct and code guard addresses");
    Check(arrayHooks.Single(h => h.Rva == "666666").Uses.All(u => u.File.EndsWith("NativeWorkbench.PropertyArrays.cs")),
        "array profile source provenance retained");
    File.WriteAllText(arraysPath, "ArrayAddProfile Legacy = new(0x123456);");
    try { NativeHookUpdate.Inventory(root, new string('b',64)); throw new Exception("accepted missing array profile"); }
    catch (InvalidDataException) { Check(true, "missing dependent profile fails discovery"); }
    File.Delete(arraysPath);
    try { NativeHookUpdate.Inventory(root, new string('c',64)); throw new Exception("accepted unknown profile"); }
    catch(InvalidDataException) { Check(true, "unknown baseline rejected"); }
    try { NativeHookUpdate.Inventory(root); throw new Exception("accepted unspecified profile"); }
    catch(InvalidDataException) { Check(true, "multi-profile source requires baseline"); }
    using var result = JsonDocument.Parse("""
        {"hooks":[
          {"id":"workbench_123456","state":"candidate","candidateCount":1,"candidateRvas":["234567"]},
          {"id":"workbench_234567","state":"ambiguous","candidateCount":2,"candidateRvas":["345678","456789"]},
          {"id":"workbench_456789","state":"unresolved","candidateCount":0,"candidateRvas":[]}
        ]}
        """);
    var source = NativeHookUpdate.CandidateSource(result.RootElement, new string('a', 64));
    Check(source.Contains("workbench_123456 = 0x234567") && !source.Contains("uint workbench_234567") && !source.Contains("uint workbench_456789"), "only unique candidates emitted");
    Check(source.Contains("Not compiled into the server") && source.Contains(new string('a', 64)), "candidate warning and binary identity retained");
    using var externalCandidate = JsonDocument.Parse("""{"hooks":[{"id":"gc_workbench_123456","state":"candidate","candidateCount":1,"candidateRvas":["234567"]}]}""");
    Check(NativeHookUpdate.CandidateSource(externalCandidate.RootElement, new string('a',64)).Contains("gc_workbench_123456 = 0x234567"),
        "external owner identifiers survive candidate export");
    using var invalid = JsonDocument.Parse("""{"hooks":[{"id":"workbench_123456","state":"candidate","candidateCount":2,"candidateRvas":["abc"]}]}""");
    try { NativeHookUpdate.CandidateSource(invalid.RootElement, new string('a', 64)); throw new Exception("accepted inconsistent result"); }
    catch (InvalidDataException) { Check(true, "inconsistent candidate count rejected"); }
    try { NativeHookUpdate.CandidateSource(result.RootElement, "bad"); throw new Exception("accepted bad identity"); }
    catch (InvalidDataException) { Check(true, "invalid binary identity rejected"); }
    var path = Path.Combine(root, "hash.txt"); File.WriteAllText(path, "one"); var before = NativeHookUpdate.HashFile(path);
    File.WriteAllText(path, "two"); Check(before != NativeHookUpdate.HashFile(path), "changed source bytes invalidate identity");
    using var oldTable = JsonDocument.Parse("""{"entries":[{"slot":0,"fingerprint":"unique"},{"slot":8,"fingerprint":"shared"},{"slot":16,"fingerprint":"removed"},{"slot":24,"state":"unresolved"}]}""");
    using var newTable = JsonDocument.Parse("""{"entries":[{"slot":0,"fingerprint":"shared"},{"slot":8,"fingerprint":"shared"},{"slot":32,"fingerprint":"unique"},{"slot":40,"state":"unresolved"}]}""");
    var tableMatches = JsonSerializer.SerializeToElement(NativeHookUpdate.CompareVtable(oldTable.RootElement, newTable.RootElement));
    Check(tableMatches[0].GetProperty("state").GetString() == "candidate" && tableMatches[0].GetProperty("candidateSlots")[0].GetInt32() == 32,
        "vtable comparison identifies moved structural candidate");
    Check(tableMatches[1].GetProperty("state").GetString() == "ambiguous" && tableMatches[1].GetProperty("candidateSlots").GetArrayLength() == 2,
        "shared vtable implementation retains ambiguity");
    Check(tableMatches[2].GetProperty("state").GetString() == "unresolved" && tableMatches[3].GetProperty("state").GetString() == "unresolved" &&
        tableMatches.EnumerateArray().All(m => !m.GetProperty("runtimeApproved").GetBoolean()), "missing vtable functions remain unresolved and all mappings require review");
    NativeHookUpdate.Hook[] explicitHooks = [new("external_owner", "123456", [new("hash.txt", 1, "two")])];
    Check(NativeHookUpdate.ValidateExplicitInventory(root, explicitHooks, new string('a',64), new string('a',64)).Single() == path,
        "external inventory preserves independent owning source provenance");
    try { NativeHookUpdate.ValidateExplicitInventory(root, explicitHooks, new string('b',64), new string('a',64)); throw new Exception("accepted stale external identity"); }
    catch (InvalidDataException) { Check(true, "external inventory requires matching baseline identity"); }
    File.WriteAllText(path, "changed");
    try { NativeHookUpdate.ValidateExplicitInventory(root, explicitHooks, new string('a',64), new string('a',64)); throw new Exception("accepted stale external source"); }
    catch (InvalidDataException) { Check(true, "external inventory rejects stale source provenance"); }
    NativeHookUpdate.Hook[] escaping = [new("external_owner", "123456", [new("../outside.cpp", 1, "two")])];
    try { NativeHookUpdate.ValidateExplicitInventory(root, escaping, new string('a',64), new string('a',64)); throw new Exception("accepted escaping source"); }
    catch (InvalidDataException) { Check(true, "external inventory rejects source outside owner root"); }
    Console.WriteLine($"Passed {count} checks.");
}
finally { Directory.Delete(root, recursive: true); }

