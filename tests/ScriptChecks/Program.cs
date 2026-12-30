using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ReforgerMcp;

try
{
    await Test(args);
}
catch (Exception e)
{
    Console.Error.WriteLine(e);
    Environment.ExitCode = 1;
}

static async Task Test(string[] args)
{
    using var fixture = new Fixture();
    var configuration = args is [] or ["--logs", _, _]
        ? new Configuration { DataDirectory = fixture.Root, Workbench = new() { Executable = "not-used.exe" } }
        : Configuration.Load(args[1]) with { DataDirectory = fixture.Root };
    var tests = new CheckTests(configuration, fixture);
    await tests.Offline();
    if (args is ["--live" or "--live-warm", _]) await tests.Live(args[0] == "--live-warm");
    else if (args is ["--scale" or "--scale-warm" or "--scale-preview", _, ..] && args.Length is >= 3 and <= 10)
        await Scale.Run(configuration, fixture, args[2..], args[0] == "--scale-warm", args[0] == "--scale-preview");
    else if (args is ["--logs", var good, var bad])
    {
        var snapshot = ScriptSnapshot.Capture(ScriptInput.Create(fixture.Project, null), configuration.Workbench!, default);
        var pass = ScriptValidationLog.Parse(File.ReadAllText(good), 0, "PC", snapshot, 1);
        var fail = ScriptValidationLog.Parse(File.ReadAllText(bad), -1, "PC", snapshot, 1);
        Fixture.Assert(pass.Success && !fail.Success && fail.Errors > 0, "Unexpected recorded verdicts.");
        Console.WriteLine(JsonSerializer.Serialize(new { pass, fail }, ToolOutput.Json));
    }
    else if (args.Length != 0) throw new ArgumentException("Use no arguments, --live <config>, --logs <PC pass> <PC fail>, or --scale <config> <1-8 trusted source projects>.");
    Console.WriteLine("Script check tests passed.");
}

internal sealed class Fixture : IDisposable
{
    internal readonly string Root = Path.Combine(Path.GetTempPath(), "RSTCheck-" + Guid.NewGuid().ToString("N"));
    internal string Project => Path.Combine(Root, "source", "Main", "addon.gproj");
    internal string Library => Path.Combine(Root, "source", "Library", "addon.gproj");
    internal string Body => Path.Combine(Root, "source", "Main", "Scripts", "Game", "Change.c");
    internal string Parent => Path.Combine(Root, "source", "Library", "Scripts", "Game", "Parent.c");
    internal const string Base = "class RST_TestParent { int Read() { return 42; } int Provide() { return 12; } }\n";
    internal const string Code = """
        modded class RST_TestParent
        {
            private int m_iHidden = 2;
            override int Read()
            {
                return super.Read() + 1;
            }
            int Extra() { return 5; }
        }

        """;

    public Fixture()
    {
        Put(Project, "GameProject {\n ID \"RSTChecksMain\"\n GUID \"6CC235EF1DEB3410\"\n Dependencies {\n \"58D0FB3206B6F859\" \"6CC235EF1DEB3411\"\n }\n}\n");
        Put(Library, "GameProject {\n ID \"RSTChecksLib\"\n GUID \"6CC235EF1DEB3411\"\n Dependencies {\n \"58D0FB3206B6F859\"\n }\n}\n");
        Put(Parent, Base);
        Put(Body, Code);
        Put(Path.Combine(Path.GetDirectoryName(Body)!, "Caller.c"), "class RST_TestCaller : RST_TestParent { int Use() { return Provide() + Extra(); } }\n");
    }

    internal static void Put(string file, string data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, data);
    }

    public void Dispose()
    {
        if (Directory.Exists(Root) && Path.GetDirectoryName(Root) == Path.TrimEndingDirectorySeparator(Path.GetTempPath())
            && Path.GetFileName(Root).StartsWith("RSTCheck-", StringComparison.Ordinal)) Directory.Delete(Root, true);
    }

    internal static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    internal static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}

internal sealed class CheckTests(Configuration config, Fixture f)
{
    private static void Assert(bool condition, string message) => Fixture.Assert(condition, message);
    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);

    internal async Task Offline()
    {
        var original = Fixture.Code;
        var edit = original.Replace("+ 1;", "+ 27; /* { */");
        var change = ScriptMethod.Change(Bytes(original), Bytes(edit));
        Assert(change is { Method: { Owner: "RST_TestParent", Name: "Read", Modded: true } } &&
            change.Value.Candidate.Contains("super.Read() + 27") && !change.Value.Candidate.Contains("override") &&
            !change.Value.Candidate.Contains("Extra"), "Projection failed.");
        foreach (var invalid in new[]
        {
            original, edit.Replace("Extra", "Moved"), edit.Replace("override", "private"), edit.Replace("super.Read", "super.Extra"),
            edit.Replace("+ 27;", "+ super.Extra();"), edit.Replace("+ 27;", "+ 1; } int Evil() { return 3;"),
            original.Replace("+ 1;", "+ 1; /*"), edit.Replace("+ 27;", "+ 1; \"unterminated"),
            edit.Replace("+ 27;", "+ 1;\n#ifdef TEST\n#endif"), edit + "\n", edit.Replace("+ 27;", "+ 1; }")
        }) Assert(ScriptMethod.Change(Bytes(original), Bytes(invalid)) is null, "Unsafe preview: " + invalid);
        foreach (var unsupported in new[] { "static", "private", "proto", "native", "sealed", "event" })
            Assert(!ScriptMethod.Find("class Test { " + unsupported + " int Read() { return 3; } }").Any(), unsupported);
        Assert(!ScriptMethod.Find("class Test { void Test() {} void ~Test() {} }").Any(), "Constructor or destructor.");
        Assert(ScriptMethod.Change(Bytes(original), Bytes(original.Replace("+ 1;", "+ 2; string x = \"{#}\"; // }"))) is not null, "Quoted braces.");
        var input = ScriptInput.Create(f.Project, null);
        ScriptSnapshot Capture(ScriptChanges? changes = null) => ScriptSnapshot.Capture(input, config.Workbench!, default, changes, f.Body);
        var baseline = Capture();
        Assert(baseline.Count == 3 && baseline.Projects.Length == 2, "Source graph.");
        Assert(ScriptSnapshot.Capture(ScriptInput.Create(f.Project, [f.Library]), config.Workbench!, default).Revision == baseline.Revision, "Pinned dependency.");
        var isolated = Path.Combine(f.Root, "mounts");
        baseline.Stage(isolated, null);
        Assert(File.ReadAllText(baseline.Main(isolated)) == File.ReadAllText(f.Project), "Manifest copy.");
        var stock = Path.Combine(f.Root, "stock");
        string Row(string path, string guid) => $"ENGINE : gproj: '{path}' guid: '{guid}'\n";
        var entries = Row(Path.Combine(stock, "core", "core.gproj"), ScriptSnapshot.Core)
            + Row(Path.Combine(stock, "data", "ArmaReforger.gproj"), ScriptSnapshot.Game)
            + string.Concat(baseline.Projects.Select(p => Row(Path.Combine(isolated, p.Guid, "addon.gproj"), p.Guid)));
        var log = "Available addons:\n" + entries + "Loaded addons:\n" + entries;
        ScriptWorker.VerifyMounts(log, baseline, isolated, stock);
        foreach (var bad in new[] { "Available addons:\n" + entries, log.Replace(isolated, f.Root), log + entries, log + "Loaded addons:\n" })
            Fixture.Throws<InvalidDataException>(() => ScriptWorker.VerifyMounts(bad, baseline, isolated, stock));
        var error = new { fileAbs = baseline.Files.Single(s => ScriptInput.Paths.Equals(s.Path, f.Body)).Destination(isolated), line = 12, error = "test" };
        var reply = JsonSerializer.SerializeToElement(new { Success = false, Errors = new[] { error }, Warnings = new[] { error } });
        var parsed = ScriptWorker.ParseValidation(reply, baseline, isolated, 1);
        Assert(!parsed.Success && parsed.Errors == 1 && parsed.Warnings == 1 && parsed.Diagnostics.Single().Path == f.Body, "Diagnostic mapping.");
        var badReply = JsonSerializer.SerializeToElement(new { Success = true, Errors = new[] { error }, Warnings = new[] { error } });
        Fixture.Throws<InvalidDataException>(() => ScriptWorker.ParseValidation(badReply, baseline, isolated, 1));

        const string begin = "18:00:00.123 SCRIPT : Validating script for configuration PC...\n";
        const string end = "18:00:01.456 SCRIPT : Script validation successful.\n";
        const string warning = "18:00:00.700 SCRIPT (W): Scripts/Game/Change.c(3): warning: legal\n";
        const string syntax = "18:00:01.123 SCRIPT (E): Scripts/Game/Change.c(6): error: broken\n";
        const string failed = "18:00:01.456 SCRIPT : Script validation failed.\n";
        Validation Parse(string text, int exit = 0) => ScriptValidationLog.Parse(text, exit, "PC", baseline, 1);
        Assert(Parse(syntax + begin + warning + end + syntax) is { Success: true, Warnings: 1, Errors: 0 }, "Validation boundaries.");
        var logged = Parse(begin + warning + syntax + failed, -1);
        Assert(!logged.Success && logged.Diagnostics.Single() is { Severity: "error", Line: 6, Message: "broken" } diagnostic &&
            ScriptInput.Paths.Equals(f.Body, diagnostic.Path), "Prioritize original source errors.");
        foreach (var invalid in new[] { "", begin, end, begin + end + end, begin + end + begin, begin + failed,
            begin + syntax + end, begin.Replace("PC", "WORKBENCH") + end })
            Fixture.Throws<InvalidDataException>(() => Parse(invalid));
        Fixture.Throws<InvalidDataException>(() => Parse(begin + end, -1));

        using (var changes = new ScriptChanges(baseline))
        {
            var warm = Capture(changes);
            var sibling = baseline.Files.Single(s => ScriptInput.Paths.Equals(s.Path, f.Parent));
            Assert(warm.Shape == baseline.Shape && warm.Revision == baseline.Revision &&
                warm.Files.Any(s => ReferenceEquals(s, sibling)), "Unchanged baseline reuse.");
            Assert(!warm.Files.Any(s => ScriptInput.Paths.Equals(s.Path, f.Body) && baseline.Files.Any(b => ReferenceEquals(b, s))),
                "The edited file must be read on every scan.");
            var mainText = File.ReadAllText(f.Project);
            File.WriteAllText(f.Project, mainText.Replace("6CC235EF1DEB3410", "6CC235EF1DEB3412"));
            var alternate = Capture(changes);
            Assert(alternate.Shape != baseline.Shape && alternate.Revision == Capture().Revision &&
                alternate.Files.All(file => file.Guid != "6CC235EF1DEB3410"), "Cached path retained an older addon identity.");
            File.WriteAllText(f.Project, mainText);
            var date = File.GetLastWriteTimeUtc(f.Parent);
            File.WriteAllText(f.Parent, Fixture.Base.Replace("42", "24"));
            File.SetLastWriteTimeUtc(f.Parent, date);
            for (int i = 0; i < 50 && Capture(changes).Revision == baseline.Revision; i++) await Task.Delay(10);
            Assert(Capture(changes).Revision != baseline.Revision, "Same-size restored timestamp edit.");
            File.WriteAllText(f.Parent, Fixture.Base);
            Assert(Capture(changes).Revision == baseline.Revision, "Restored dependency.");
            var added = Path.Combine(Path.GetDirectoryName(f.Body)!, "New.c");
            File.WriteAllText(added, "class RST_Added {}");
            Assert(Capture(changes).Shape != baseline.Shape, "Added script.");
            File.Delete(added);
            Assert(Capture(changes).Revision == baseline.Revision, "Removed script.");
            var nested = Path.Combine(Path.GetDirectoryName(f.Body)!, "Nested", "MixedCase.C");
            Fixture.Put(nested, "class RST_Nested {}");
            File.SetAttributes(nested, File.GetAttributes(nested) | FileAttributes.Hidden);
            var withHidden = Capture(changes);
            Assert(withHidden.Count == baseline.Count + 1 && withHidden.Revision == Capture().Revision &&
                withHidden.Files.Any(s => s.Path == nested), "Hidden or mixed-case script omitted.");
            File.Delete(nested);
            var unsupported = Path.Combine(Path.GetDirectoryName(f.Project)!, "Scripts", "Other", "Wrong.c");
            Fixture.Put(unsupported, "class RST_Unsupported {}");
            Fixture.Throws<InvalidDataException>(() => Capture(changes));
            File.Delete(unsupported);
        }
        var duplicate = Path.Combine(f.Root, "source", "Other", "addon.gproj");
        Fixture.Put(duplicate, File.ReadAllText(f.Library));
        Fixture.Throws<InvalidDataException>(() => Capture());
        Assert(ScriptSnapshot.Capture(ScriptInput.Create(f.Project, [f.Library]), config.Workbench!, default).Count == 3, "Explicit conflict resolution.");
        File.Delete(duplicate);

        Assert(ScriptWorkerPool.RemainingPeak(true, null) == (704UL, 896UL), "Preview reservation.");
        Assert(ScriptWorkerPool.RemainingPeak(false, new(1, 500L << 20, 1200L << 20, 0)) == (652UL, 464UL), "Double-counted running worker.");
        Assert(ScriptWorkerPool.RemainingPeak(true, new(1, 800L << 20, 1500L << 20, 0)) == (0UL, 0UL), "Peak overshoot.");
        using var service = new ScriptChecks(config);
        var held = Enumerable.Range(0, 8).Select(i => service.Pool.Rent(ScriptInput.Create(
            Path.Combine(f.Root, "checkout" + i, "addon.gproj"), null), true)!).ToArray();
        Fixture.Throws<ScriptCheckException>(() => service.Pool.Rent(input, true));
        foreach (var lease in held) lease.Dispose();
        using (var first = service.Pool.Rent(input, false))
        using (var other = service.Pool.Rent(input, true))
        {
            Assert(service.Pool.Status().Workers.Length == 2, "Separate slots.");
            Fixture.Throws<ScriptCheckException>(() => service.Pool.Rent(input, false));
            Assert((await service.Check(f.Project, "full", null, "PC", null, null, 1, default)).State == "busy", "No queue.");
        }
        Assert((await service.Check(f.Project, "full", null, "PC", null, "old", 1, default)).State == "stale", "Stale revision.");
        Assert((await service.Check(f.Project, "prepare", null, "WORKBENCH", null, null, 1, default)).State == "invalid", "Invalid mode.");
        Assert((await service.Check(f.Project, "auto", "Missing.c", "PC", null, null, 1, default)).State == "invalid", "Wrong source path.");
        Assert((await service.Check(f.Project, "preview", f.Body, "PC", null, null, 1, default)).State == "needs_full", "Unexpected cold worker.");
        var compact = JsonSerializer.SerializeToElement(new ScriptResult("passed", "ok") { Validation = Parse(begin + warning + end) }.Compact(), ToolOutput.Json);
        Assert(!compact.GetProperty("validation").TryGetProperty("diagnostics", out _) &&
            compact.GetProperty("validation").GetProperty("warnings").GetInt32() == 1, "Compact warnings leaked or missing count.");
        var quick = JsonSerializer.SerializeToElement(new ScriptResult("preview", "advisory")
        {
            Method = "Probe.Update", Revision = "saved", WorkerId = "worker", Projects = [f.Project]
        }.Compact(), ToolOutput.Json);
        Assert(quick.GetProperty("requiresFullCheck").GetBoolean() && quick.GetProperty("method").GetString() == "Probe.Update" &&
            !quick.TryGetProperty("workerId", out _) && !quick.TryGetProperty("projects", out _) && !quick.TryGetProperty("revision", out _),
            "A compact preview must stay advisory and omit repeated worker details.");
        var rejected = JsonSerializer.SerializeToElement(new ScriptResult("needs_full", "confirm")
        {
            PreviewDiagnostic = new("preview", f.Body, 6, null, "unknown method")
        }.Compact(), ToolOutput.Json);
        Assert(rejected.GetProperty("requiresFullCheck").GetBoolean() &&
            rejected.GetProperty("previewDiagnostic").GetProperty("line").GetInt32() == 6 &&
            rejected.GetProperty("reason").GetString() == "confirm", "Missing compact advisory diagnostic.");
        Assert(ServerGuide.Text.Length < 2000 && ServerGuide.Text.Contains("script_check") && ServerGuide.Text.Contains("script_workers") &&
            ServerGuide.Text.Contains("workbench_reload_scripts"), "Missing client guidance for script validation and Reload.");
        Assert(service.Pool.Status().Workers.Length == 0 && service.Pool.Release("foreign") == "not_found", "Empty pool.");
        Console.WriteLine("Offline checks passed.");
    }

    internal async Task Live(bool warm)
    {
        using var service = new ScriptChecks(config);
        await service.StartAsync(default);
        var tools = new ScriptCheckTools(service);
        async Task<ScriptResult> Run(string mode, string state, string target = "PC", string? file = null, string? revision = null)
        {
            var result = (ScriptResult)await tools.Check(f.Project, mode, mode is "auto" or "preview" ? file ?? f.Body : null, target,
                expectedRevision: revision, warmFull: warm, details: true);
            Console.WriteLine($"{mode} {target} {result.State} {result.ElapsedMs} ms, engine {result.CompilerMs} ms, {result.Reason}");
            Assert(result.State == state, JsonSerializer.Serialize(result, ToolOutput.Json));
            Assert(result.RequiresFullCheck == (state is not ("passed" or "failed")), "Incorrect validation authority.");
            return result;
        }

        await Run("preview", "needs_full");
        Assert(service.Pool.Status().Workers.Length == 0, "An unprepared preview started a worker.");
        File.WriteAllText(f.Body, Fixture.Code.Replace("+ 1", "+ RST_MissingOnBoot()"));
        var cold = await Run("full", "failed");
        Assert(cold.Validation!.Diagnostics.Any(d => d.Message.Contains("RST_MissingOnBoot")), "Broken initial edit was omitted.");
        File.WriteAllText(f.Body, Fixture.Code);
        var full = await Run("full", "passed");
        Assert(warm ? full.WorkerId is not null && full.WorkerId == cold.WorkerId :
            full.Memory is { Exited: true } && full.WorkerId is null && service.Pool.Status().Workers.Length == 0, "Worker lifecycle.");
        var prepared = await Run("prepare", "prepared");
        Assert(prepared.Revision == full.Revision && prepared.WorkerId != full.WorkerId, "Baseline revision.");
        void Edit(string value) => File.WriteAllText(f.Body, Fixture.Code.Replace("+ 1", "+ " + value));
        Edit("8");
        var first = await Run("auto", "preview");
        Assert(first.Modded == true && first.WorkerId == prepared.WorkerId && first.BaselineRevision == full.Revision && first.Validation is null, "Modded preview.");
        Edit("15");
        await Run("auto", "stale", revision: first.Revision);
        var second = await Run("auto", "preview");
        await Run("full", "passed", revision: second.Revision);
        Edit("RST_UndefinedMethod()");
        var advisory = await Run("preview", "needs_full");
        Assert(advisory.PreviewDiagnostic is { Line: 6 } d && d.Message.Contains("RST_UndefinedMethod"), "Missing fast diagnostic.");
        var fault = await Run("auto", "failed");
        Assert(fault.Validation!.Diagnostics.Any(d => d.Message.Contains("RST_UndefinedMethod") && ScriptInput.Paths.Equals(d.Path, f.Body)), "False preview result or wrong path.");
        Edit("m_iHidden");
        await Run("auto", "passed");
        Edit("super.Extra()");
        await Run("preview", "needs_full");
        await Run("auto", "failed");
        Edit("29");
        File.WriteAllText(f.Parent, Fixture.Base.Replace("Provide", "Renamed"));
        var caller = await Run("auto", "failed");
        Assert(caller.Validation!.Diagnostics.Any(d => d.Path?.EndsWith("Caller.c", StringComparison.OrdinalIgnoreCase) == true), "Unchanged caller was omitted.");
        File.WriteAllText(f.Parent, Fixture.Base.Replace("Read", "Renamed"));
        var missing = await Run("auto", "failed", file: f.Parent);
        Assert(missing.Validation!.Diagnostics.Any(d => d.Message.Contains("override")), "Lost override diagnostic.");
        File.WriteAllText(f.Parent, Fixture.Base);
        await Run("auto", "preview");
        var editor = Path.Combine(Path.GetDirectoryName(f.Project)!, "Scripts", "WorkbenchGame", "Editor.c");
        Fixture.Put(editor, "class RST_EditorProbe { int Use() { return RST_EditorOnlyError(); } }\n");
        var pc = await Run("full", "passed");
        Assert(pc.Memory?.ProcessId != full.Memory?.ProcessId, "New source shape must replace full worker.");
        var wb = await Run("auto", "failed", "WORKBENCH", editor);
        Assert(wb.Validation!.Diagnostics.Any(d => d.Message.Contains("RST_EditorOnlyError")), "Workbench-only error was omitted.");
        File.Delete(editor);
        var repaired = await Run("full", "passed", "WORKBENCH");
        Assert(repaired.Memory?.ProcessId != pc.Memory?.ProcessId, "Removed source must retire full worker.");

        var checking = tools.Check(f.Project, warmFull: warm, details: true);
        Assert(!checking.IsCompleted && service.Pool.Release(service.Pool.Status().Workers.Single(w => w.Kind == "full").WorkerId!) == "busy", "Released an active worker.");
        await Run("full", "busy");
        Edit("30");
        Assert(((ScriptResult)await checking).State == "stale", "Concurrent save was not detected.");
        using var cancel = new CancellationTokenSource();
        var running = tools.Check(f.Project, warmFull: warm, details: true, cancellationToken: cancel.Token);
        cancel.Cancel();
        try { await running; throw new Exception("Cancellation ignored."); } catch (OperationCanceledException) { }
        Assert(service.Pool.Status().Workers.All(x => x.Kind != "full"), "Canceled worker reused.");
        Assert(service.Pool.Release(prepared.WorkerId!) == "released", "Preview release.");
        Assert(service.Pool.Release(prepared.WorkerId!) == "not_found", "Double release.");
        await service.StopAsync(default);
        Assert(service.Pool.Status().Workers.Length == 0, "Worker leak.");
        Console.WriteLine("Native routing, inheritance, stale, cancellation and lifecycle checks passed.");
    }
}
