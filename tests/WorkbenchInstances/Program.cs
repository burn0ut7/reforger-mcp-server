using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using ReforgerMcp;

// This executable stands in for Workbench: the test process is the main editor,
// and copies started with --idle are the named instances.
if (args is ["--idle"]) { Thread.Sleep(TimeSpan.FromSeconds(60)); return; }

if (args is ["--console-probe", "two words", "trailing\\", "a\"b"])
{
    Environment.ExitCode = Console.IsOutputRedirected || Console.IsErrorRedirected ||
        Environment.GetEnvironmentVariable("RST_CONSOLE_PROBE") != "ready" ? 1 : 0;
    Thread.Sleep(300);
    return;
}
if (args.Contains("--console-probe")) { Environment.ExitCode = 2; return; }

var count = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL " + name); count++; Console.WriteLine("PASS " + name); }
void Reject<T>(Action action, string expected, string name) where T : Exception
{
    try { action(); }
    catch (T ex) { Check(ex.Message.Contains(expected, StringComparison.OrdinalIgnoreCase), name + " (" + ex.Message + ")"); return; }
    throw new Exception("FAIL expected rejection: " + name);
}

var root = Path.Combine(Path.GetTempPath(), "workbench-instances-" + Guid.NewGuid().ToString("N"));
var started = new List<Process>();
var registryPath = @"Software\ReforgerMcpTests\" + Guid.NewGuid().ToString("N");
try
{
    // Settings file.
    Check(WorkbenchInstanceFiles.Quote("a\"b\\c") == "\"a\\\"b\\\\c\"", "quotes and backslashes escaped");
    Check(WorkbenchInstanceFiles.Quote("@ByteArray(\0\x01" + "3\u00ffG)") == "\"@ByteArray(\\x0\\x1\\x33\\xffG)\"", "hex escapes do not swallow following digits");
    Check(WorkbenchInstanceFiles.EscapeKey("World Editor") == "World%20Editor", "section name escaped");
    var settings = WorkbenchInstanceFiles.WithNetApi("[General]\nQtVersion=1\n\n[Workbench]\r\nNetAPI_Enabled=0\nNetAPI_Port=5776\nLSP_Enabled=1\nother=x\n\n[World%20Editor]\nNetAPI_Port=1\n", 5801);
    Check(settings == "[General]\nQtVersion=1\n\n[Workbench]\nNetAPI_Enabled=1\nNetAPI_Port=5801\nLSP_Enabled=0\nother=x\n\n[World%20Editor]\nNetAPI_Port=1\n", "only the Workbench section's endpoint changes");
    Check(WorkbenchInstanceFiles.WithNetApi(settings, 5801) == settings, "endpoint update is idempotent");
    Check(WorkbenchInstanceFiles.WithNetApi("", 5801) == "[Workbench]\nNetAPI_Enabled=1\nNetAPI_Port=5801\n", "settings created when absent");
    using (var key = Registry.CurrentUser.CreateSubKey(registryPath))
    {
        key.SetValue("QtVersion", "6.8.3");
        key.SetValue("lastSessionFilePath", "old");
        using var editor = key.CreateSubKey(@"World Editor\Tools");
        editor.SetValue("size", 7, RegistryValueKind.DWord);
        editor.SetValue("list", new[] { "a,b", "c" });
        editor.SetValue("state", Encoding.Unicode.GetBytes("@ByteArray(\0a)"), RegistryValueKind.Binary);
        using var recent = key.CreateSubKey(@"World Editor\RecentFiles");
        recent.SetValue("file0", "x");
        Check(WorkbenchInstanceFiles.ImportSettings(key) ==
            "[General]\nQtVersion=\"6.8.3\"\n\n[World%20Editor]\nTools\\size=7\nTools\\list=\"a,b\", \"c\"\nTools\\state=\"@ByteArray(\\x0\\x61)\"\n",
            "registry settings converted without session history");
    }

    // Profile scripts.
    var shared = Path.Combine(root, "shared");
    var profile = Path.Combine(root, "profile");
    void Write(string relative, string text)
    {
        var path = Path.Combine(shared, "scripts", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text);
    }
    string Copied(string relative) => Path.Combine(profile, "scripts", relative);
    Write("Game/A.c", "a1"); Write("Game/B.c", "b"); Write("WorkbenchGame/ReforgerMcp/RST_Runtime.c", "old adapter");
    WorkbenchInstanceFiles.CopyScripts(shared, profile);
    File.WriteAllText(Copied("Game/Own.c"), "own");
    Write("Game/A.c", "a2"); File.Delete(Path.Combine(shared, "scripts", "Game", "B.c"));
    WorkbenchInstanceFiles.CopyScripts(shared, profile);
    Check(File.ReadAllText(Copied("Game/A.c")) == "a2" && !File.Exists(Copied("Game/B.c")), "profile scripts mirrored");
    Check(File.Exists(Copied("Game/Own.c")), "instance's own scripts preserved");
    Check(!File.Exists(Copied("WorkbenchGame/ReforgerMcp/RST_Runtime.c")), "another build's adapter not copied");
    RuntimeAdapter.Install(profile);
    WorkbenchInstanceFiles.CopyScripts(shared, profile);
    Check(RuntimeAdapter.Hash(RuntimeAdapter.PathIn(profile)) == RuntimeAdapter.InstalledHash, "installed adapter survives a script refresh");

    var earlier = Directory.CreateDirectory(Path.Combine(root, "earlier")).FullName;
    var adapterFile = RuntimeAdapter.PathIn(earlier);
    Directory.CreateDirectory(Path.GetDirectoryName(adapterFile)!);
    File.WriteAllBytes(adapterFile, RuntimeAdapter.BeforeImport.InstalledSource);
    Check(RuntimeAdapter.ForProfile(earlier) == RuntimeAdapter.BeforeImport && RuntimeAdapter.ForProfile(profile) == RuntimeAdapter.Current,
        "running editors select their own verified adapter build");
    File.AppendAllText(adapterFile, "changed");
    Check(RuntimeAdapter.ForProfile(earlier) != RuntimeAdapter.BeforeImport, "modified scripts cannot claim the previous build");

    // Launch arguments.
    var addons = Directory.CreateDirectory(Path.Combine(root, "addons one")).FullName;
    var configuration = new Configuration
    {
        DataDirectory = Path.Combine(root, "data"),
        LocalHttp = new() { Port = 5791, TokenFile = "unused" },
        LogDirectories = new() { ["workbench"] = Path.Combine(root, "logs") },
        Workbench = new() { Executable = Environment.ProcessPath!, RuntimePort = 5790, AddonDirectories = [addons] }
    };
    var sample = new ManagedInstance("a", 1, default, 5800, "C:/a.gproj", [], "C:/i", default);
    Check(Workbench.StartInfo(configuration.Workbench, "C:/a.gproj", ["X"]).ArgumentList.SequenceEqual(
        ["-gproj", "C:/a.gproj", "-scriptAuthorizeAll", "-addons", "X", "-addonsDir", addons]), "shared launch arguments");
    var search = new WorkbenchConfiguration { Executable = "C:/w.exe", AddonDirectories = ["C:/mods", "D:/game/addons"] };
    Check(Workbench.AddonSearch(search, "C:/copies/topic/MyAddon/addon.gproj").SequenceEqual(["C:/copies/topic", "C:/mods", "D:/game/addons"]) &&
        Workbench.AddonSearch(search, "c:/MODS/MyAddon/addon.gproj").Length == 2 && Workbench.AddonSearch(search, "C:/mods/group/MyAddon/addon.gproj").Length == 2 &&
        Workbench.AddonSearch(search, "C:/mods2/MyAddon/addon.gproj")[0] == "C:/mods2", "folder of a working copy is searched before the originals");
    var isolated = Workbench.StartInfo(configuration.Workbench, "C:/a.gproj", [], sample);
    Check(isolated.FileName == Environment.ProcessPath && isolated.ArgumentList.Skip(5).SequenceEqual(
        ["-forcesettings", sample.SettingsFile, "-profile", "C:/i"]), "instance launches the executable directly with private settings and profile");

    // Test servers.
    var serverFolder = Directory.CreateDirectory(Path.Combine(root, "Arma Reforger Server")).FullName;
    var testConfig = configuration.Workbench with { Executable = Path.Combine(root, "Arma Reforger Tools", "Workbench", "w.exe") };
    Reject<InvalidOperationException>(() => TestServer.Executable(testConfig), "Diagnostic server not found", "missing test server reported");
    var serverFile = Path.Combine(serverFolder, "ArmaReforgerServerDiag.exe");
    File.WriteAllText(serverFile, "");
    Check(TestServer.Executable(testConfig) == serverFile && TestServer.Executable(testConfig with { ServerExecutable = Environment.ProcessPath }) == Environment.ProcessPath, "test server found beside the tools or from configuration");
    var testArguments = TestServer.StartInfo(testConfig, "C:/copies/topic/MyAddon/addon.gproj", TestServer.DefaultWorld, ["-myTest", "-maxFPS", "30"], 2301, "C:/p").ArgumentList.ToArray();
    Check(MultiplayerProcess.Option(testArguments, "addonsDir")!.StartsWith(Path.Combine(serverFolder, "addons") + ",C:/copies/topic,") && testArguments.Contains("-nothrow") && testArguments.Contains("-myTest") &&
        MultiplayerProcess.Option(testArguments, "maxFPS") == "30" && MultiplayerProcess.Option(testArguments, "addr") == "127.0.0.1:2301" && GameProcesses.Role("ArmaReforgerServerDiag", testArguments) == "server",
        "test server uses its own game data, then copies, and caller arguments win over defaults");

    var consoleProbe = new ProcessStartInfo(Environment.ProcessPath!) { WorkingDirectory = root, UseShellExecute = false };
    consoleProbe.Environment["RST_CONSOLE_PROBE"] = "ready";
    foreach (var part in new[] { "--console-probe", "two words", "trailing\\", "a\"b" }) consoleProbe.ArgumentList.Add(part);
    using (var child = VisibleServer.Start(consoleProbe))
        Check(child.WaitForExit(5000) && child.ExitCode == 0, "separate console has live outputs and preserves arguments and environment");
    consoleProbe.CreateNoWindow = true;
    Reject<InvalidOperationException>(() => VisibleServer.Start(consoleProbe), "visible", "refuse hidden server startup");
    Reject<ArgumentException>(() => GameIsolation.Quiet("-foo -HEADLESS", true), "visible", "reject headless peer");
    Reject<ArgumentException>(() => GameIsolation.Apply("-silent", sample, "server", null, 2301), "visible", "reject silent multiplayer server");
    Reject<ArgumentException>(() => TestServer.StartInfo(testConfig, "C:/a.gproj", TestServer.DefaultWorld, ["-noConsole"], 2301, "C:/p"), "visible", "reject console suppression");
    // Reports of finished tests.
    LogEvent Printed(string text, string category = "SCRIPT", string severity = "info") => new(1, category, severity, $"10:00:00.000 {category} {(severity == "error" ? "(E)" : "")}: {text}");
    Check(TestReports.Verdict("MYTEST", Printed("MYTEST PASS hits=3")) == "PASS" && TestReports.Verdict("MYTEST", Printed("MYTEST FAIL no spawn")) == "FAIL" &&
        TestReports.Verdict("MYTEST", Printed("MYTEST PASSED")) is null && TestReports.Verdict("MYTEST", Printed("MYTEST2 PASS")) is null && TestReports.Verdict("MYTEST", Printed("MYTEST PASS", "ENGINE")) is null &&
        TestReports.Line("MYTEST", Printed("MYTEST speed=4")) == "MYTEST speed=4", "only the test's own script lines give a verdict");
    Check(TestReports.Create(1, "MYTEST", null, "exited", 5, [], []) is var none && (string?)none["result"] == "no_result" && (string?)none["end"] == "exited" &&
        (string?)TestReports.Create(1, "MYTEST", "PASS", "exited", 5, ["MYTEST PASS"], [Printed("broken", severity: "error")])["result"] == "pass", "a test that ends without a verdict is not a pass");
    var many = TestReports.Create(1, "MYTEST", "FAIL", "exited", 5, [.. Enumerable.Range(0, 30).Select(i => "MYTEST " + i)], [Printed("broken", severity: "error")]);
    Check(many["lines"]!.AsArray().Count == 20 && (int)many["omittedLines"]! == 10 && (string)many["lines"]![19]! == "MYTEST 29" && many["scriptErrors"]!.AsArray().Count == 1, "report is bounded and keeps the newest lines and script errors");
    TestReports.Clear(configuration, 999_990);
    foreach (var (id, editor) in new (int, int?)[] { (999_990, 7), (999_991, 8), (999_992, null) }) TestReports.Write(configuration, TestReports.Create(id, "MYTEST", "PASS", "exited", 1, [], []), editor);
    Check(TestReports.Unread(configuration, 7).Count == 1 && TestReports.Unread(configuration, 7).Count == 0 && TestReports.Unread(configuration, 9).Count == 0, "a result is announced once, and only to the editor it was started for");
    Check(TestReports.Read(configuration, 999_990, true) is null && TestReports.Read(configuration, 999_990) is not null && TestReports.Read(configuration, 999_992, true) is not null, "an announced result can still be read on request");
    TestReports.Clear(configuration, 999_990);
    Check(TestReports.Read(configuration, 999_990) is null && TestReports.Read(configuration, 999_991) is not null, "a reused process ID does not return an old result");
    var printed = new StringWriter();
    Check(await TestReports.WaitCommand(configuration, [999_991, 999_992], printed) == 0 && printed.ToString().Trim().Split('\n').Length == 2, "wait command prints one line per test and succeeds when all pass");
    TestReports.Write(configuration, TestReports.Create(999_993, "MYTEST", "FAIL", "exited", 1, [], []), null);
    Check(await TestReports.WaitCommand(configuration, [999_993], TextWriter.Null) == 2, "wait command reports a failed test in its exit code");
    using (var ending = Process.Start(new ProcessStartInfo("ping", "-n 5 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!)
    {
        TestReports.Clear(configuration, ending.Id);
        var waiting = new TestServer(configuration, null!).Wait([ending.Id], TimeSpan.FromSeconds(20), default);
        await ending.WaitForExitAsync();
        await Task.Delay(700);
        TestReports.Write(configuration, TestReports.Create(ending.Id, "MYTEST", "PASS", "exited", 4, [], []), null);
        Check((string?)((System.Text.Json.Nodes.JsonObject)await waiting)["state"] == "finished", "waiting includes the moment between the end of a server and its report");
    }
    Check(GameIsolation.Quiet("", false) == "-nothrow" && GameIsolation.Quiet("-x 1", false) == "-x 1 -nothrow" && GameIsolation.Quiet("-NoThrow -x", false) == "-NoThrow -x" && GameIsolation.Quiet("-noFocus", true) == "-noFocus -nothrow -window -forceupdate", "error dialogs and focus switched off once, other parameters kept");

    // Names and ports.
    foreach (var bad in new[] { "", "A", "../x", "-a", "a b", "a\n", new string('a', 33) })
        Reject<ArgumentException>(() => WorkbenchInstances.ValidateName(bad), "instance must be", "name rejected");
    Check(WorkbenchInstances.SelectPort(5790, new HashSet<int> { 5790, 5791 }, "NET API") == 5792, "reserved ports skipped");
    Reject<InvalidOperationException>(() => WorkbenchInstances.SelectPort(5790, Enumerable.Range(5790, 100).ToHashSet(), "NET API"), "No free", "port exhaustion reported");

    // Waiting for log events.
    var waitRoot = Path.Combine(root, "wait-logs");
    var waitFile = Path.Combine(Directory.CreateDirectory(Path.Combine(waitRoot, "logs_2026-12-28_10-00-00")).FullName, "console.log");
    void Append(string text) => File.AppendAllText(waitFile, text);
    Append("first\n12:00:00.000 SCRIPT (E): old error\n12:00:00.001 SCRIPT : unfinished");
    var waitLogs = new ConsoleLogs(new Configuration { DataDirectory = root, LogDirectories = new() { ["wait"] = waitRoot } });
    Task<System.Text.Json.Nodes.JsonObject> Wait(string? query, int? startLine = null, bool stop = true, int seconds = 5, bool regex = false) =>
        waitLogs.Wait("wait", null, query, regex, null, startLine, stop, TimeSpan.FromSeconds(seconds), CancellationToken.None);
    var follower = new LogFollower(waitFile);
    Check(follower.NextLine == 3 && follower.Drain().Count == 0, "follower starts after the last complete line");
    Append(" now done\n    continuation\n");
    var drained = follower.Drain();
    Check(drained.Count == 2 && drained[0] is { Line: 3, Category: "SCRIPT" } && drained[0].Text.EndsWith("unfinished now done") && drained[1] is { Line: 4, Category: "SCRIPT" } && follower.NextLine == 5, "split line returned once and whole");
    var past = await Wait("OLD ERROR", 1);
    Check(past["state"]!.ToString() == "matched" && past["lines"]![0]!.ToString() == "2: 12:00:00.000 SCRIPT (E): old error" && past["nextLine"]!.GetValue<int>() == 5, "startLine finds a line written before the wait");
    var live = Wait("ready=\\d+", regex: true);
    await Task.Delay(300);
    Check(!live.IsCompleted, "old lines do not end a new wait");
    Append("12:00:01.000 DEFAULT : ready=12\n");
    var appended = Stopwatch.StartNew();
    Check((await live)["lines"]![0]!.ToString().StartsWith("5: ") && appended.ElapsedMilliseconds < 1500, "new matching line ends the wait");
    var failing = Wait("never");
    await Task.Delay(200);
    Append("12:00:02.000 SCRIPT (E): Virtual Machine Exception\n12:00:02.001 RESOURCES (E): unrelated\n");
    var failure = await failing;
    Check(failure["state"]!.ToString() == "script_error" && failure["scriptErrors"]!.AsArray().Count == 1, "script error ends the wait, other errors do not count");
    Check((await Wait("never", 1, stop: false, seconds: 1))["state"]!.ToString() == "timeout", "timeout is reported");
    try { await Wait("x", 99); Check(false, "startLine past the end rejected"); } catch (ArgumentException) { Check(true, "startLine past the end rejected"); }
    var crash = Enumerable.Range(0, 3).SelectMany(i => new LogEvent[] { new(10 + i * 4, "SCRIPT", "error", "12:00:0" + i + ".000 SCRIPT (E): Virtual Machine Exception"),
        new(11 + i * 4, "SCRIPT", "error", ""), new(12 + i * 4, "SCRIPT", "error", "Reason: NULL"), new(13 + i * 4, "SCRIPT", "error", "Function: 'F'") });
    Check(new LogEvent(1, "ENGINE", "error", "09:00:00.000 ENGINE    (E): Addon 'Sample' not found").ScriptError && !new LogEvent(1, "ENGINE", "error", "09:00:00.000 ENGINE    (E): File not found").ScriptError, "missing addon is reported with the script errors");
    var noon = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    double Idle(int call, int kept, int files, int logs) => WorkbenchUse.Idle(noon, noon.AddMinutes(-call), noon.AddMinutes(kept), noon.AddMinutes(-files), noon.AddMinutes(-logs)).TotalMinutes;
    Check(Idle(90, -1, 500, 500) == 90 && Idle(90, 5, 500, 500) == 0 && Idle(90, -1, 20, 500) == 20, "an editor is in use while kept open or while files of its addon change");
    Check(Idle(90, -1, 500, 1) == 1 && Idle(200, -1, 500, 1) == 200, "a running test counts as use, a forgotten server does not");
    var use = new WorkbenchUse();
    use.Begin(); var during = use.Read().Last; Thread.Sleep(20);
    Check(use.Read().Last > during, "a call in progress counts as use until it returns");
    use.End(); use.Kept = "unsaved"; use.Seen(DateTime.UtcNow.AddHours(-1));
    Check(use.Kept == "unsaved", "older file changes do not count"); use.Touch();
    Check(use.Kept is null, "a new call ends the unused state");
    var work = Path.Combine(root, "work"); string Addon(string folder, string guid, string needs) { var d = Path.Combine(work, folder); Directory.CreateDirectory(d); var f = Path.Combine(d, "addon.gproj"); File.WriteAllText(f, $"GameProject {{\n ID \"{Path.GetFileName(folder)}\"\n GUID \"{guid}\"\n Dependencies {{\n  \"{needs}\"\n }}\n}}\n"); return f; }
    var main = Addon("addons/Main", "AAAAAAAAAAAAAAA1", "AAAAAAAAAAAAAAA2"); Addon("addons/Library", "AAAAAAAAAAAAAAA2", "58D0FB3206B6F859"); Addon("addons/Other", "AAAAAAAAAAAAAAA3", "58D0FB3206B6F859");
    var copy = Addon("copies/topic/Main", "AAAAAAAAAAAAAAA1", "58D0FB3206B6F859");
    var places = new WorkbenchConfiguration { Executable = "C:/x.exe", AddonDirectories = [Path.Combine(work, "addons")] };
    Check(WorkbenchClosing.WorkFolders(places, main).Select(Path.GetFileName).SequenceEqual(["Main", "Library"]), "a project's own folder and its dependencies count as its work");
    Check(WorkbenchClosing.WorkFolders(places, copy).Select(Path.GetFileName).SequenceEqual(["Main", "topic"]), "copies beside a copied project count as its work");
    Check(WorkbenchClosing.NewestFile([Path.Combine(work, "addons")], DateTime.UtcNow.AddMinutes(-5)) != default && WorkbenchClosing.NewestFile([Path.Combine(work, "addons")], DateTime.UtcNow.AddMinutes(5)) == default, "recent file change found");
    // A small program: one code section with lea rdx,"nothrow" and the switch, and one data section with the text.
    var program = new byte[0x600];
    void Put(int at, params byte[] bytes) => bytes.CopyTo(program, at);
    void Number(int at, int value) => BitConverter.GetBytes(value).CopyTo(program, at);
    Number(0x3c, 0x40); Put(0x46, 2, 0); Put(0x54, 0, 0);
    foreach (var (at, rva, size, raw) in new[] { (0x58, 0x1000, 0x200, 0x200), (0x80, 0x2000, 0x200, 0x400) }) { Number(at + 12, rva); Number(at + 16, size); Number(at + 20, raw); }
    Put(0x400 + 0x10, [0, .. "nothrow"u8, 0]);
    Put(0x210, 0x48, 0x8d, 0x15); Number(0x213, 0x2011 - 0x1017);
    Put(0x221, 0xc6, 0x05, 0, 0, 0, 0, 1); Number(0x223, 0x3456 - 0x1028);
    Check(EarlyNoThrow.Find(program) == 0x3456, "place of the no-dialog switch found from the program itself");
    Put(0x260, 0x48, 0x8d, 0x15); Number(0x263, 0x2011 - 0x1067); Put(0x271, 0xc6, 0x05, 0, 0, 0, 0, 1);
    Check(EarlyNoThrow.Find(program) is null, "an unclear program is left alone");
    Check(EarlyNoThrow.IsGame("ArmaReforgerServerDiag") && EarlyNoThrow.IsGame("ArmaReforgerSteamDiag") &&
        !EarlyNoThrow.IsGame("ArmaReforgerSteam") && !EarlyNoThrow.IsGame("ArmaReforger_BE") && !EarlyNoThrow.IsGame("ArmaReforgerWorkbenchSteamDiag"), "only diagnostic servers and clients are changed, never the normal game or Workbench");
    Check(LogEvent.ScriptErrors(crash) is { Count: 1 } once && once[0]!.ToString() == "10 (x3): Virtual Machine Exception | Reason: NULL | Function: 'F'", "repeated crash reported once with its count");
    LogEvent[] build = [new(1, "SCRIPT", "", "x SCRIPT : Compiling Game scripts"), new(2, "SCRIPT", "error", "Bad type"), new(3, "SCRIPT", "error", "Can't compile \"Game\" script module!"), new(4, "PROFILING", "", "Compiling Game scripts took: 9 ms")];
    Check(ConsoleLogs.FailedCompilation(build) is ["2: Bad type", _] && ConsoleLogs.FailedCompilation([.. build, new(5, "SCRIPT", "", "Compiling Game scripts")]) is null && ConsoleLogs.FailedCompilation(build[..2]) is null, "failed compilation reported until the next one starts");
    File.WriteAllText(waitFile, "short\n");
    try { follower.Drain(); Check(false, "replaced log rejected"); } catch (InvalidOperationException) { Check(true, "replaced log rejected"); }

    // Task captions do not rename the project or become a routing key.
    Check(WorkbenchTitles.FromName("radio-range-check") == "Radio Range Check" &&
        WorkbenchTitles.FromName("a--b-c-d-e") == "A B C D", "short labels for earlier named instances");
    Check(WorkbenchTitles.Validate("  GC   AI Test ") == "GC AI Test", "title spacing and acronym case");
    foreach (var bad in new[] { "", "  ", "a\nb", "Test *", "a b c d e", new string('a', 41) })
        Reject<ArgumentException>(() => WorkbenchTitles.Validate(bad), "title", "unsafe or long title rejected");
    Check(WorkbenchTitles.Caption("GC AI", false, "Enfusion Workbench - Sample") == "GC AI" &&
        WorkbenchTitles.Caption("GC AI", true, "World Editor - level.ent*") == "GC AI · World *" &&
        WorkbenchTitles.Caption("GC AI", true, "World Editor - saved.ent") == "GC AI · World", "task first, distinct world, dirty marker preserved");
    Check(WorkbenchTitles.IsMain(0, "Enfusion Workbench - Sample") && WorkbenchTitles.IsWorld(0, "World Editor - level.ent") &&
        !WorkbenchTitles.IsWorld(0, "World Editor Settings") && !WorkbenchTitles.IsMain(0, "Enfusion Workbench Help"), "unchanged windows and unrelated dialogs");

    // Addressing.
    var instances = new WorkbenchInstances(configuration);
    ManagedInstance Launch(WorkbenchInstances owner, string name, string project) => owner.Launch(name, project, [], _ =>
    {
        var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--idle") { UseShellExecute = false })!;
        started.Add(Process.GetProcessById(process.Id));
        return process;
    });
    var own = instances.Resolve(null);
    Check(own.ProcessId == Environment.ProcessId && own.Managed is null && own.Configuration.Workbench!.RuntimePort == 5790, "single editor needs no processId and keeps the configured port");
    Reject<InvalidOperationException>(() => instances.Retitle(own.ProcessId, "Radio"), "Only named", "user editor protected");
    var a = Launch(instances, "a", "C:/a.gproj");
    var b = Launch(instances, "b", "C:/b.gproj");
    Check(new[] { a.Port, b.Port }.Distinct().Count() == 2 && a.Port > 5791 && b.Port > 5791, "each instance gets its own port, avoiding the main editor and the MCP server");
    // Windows cannot read the module of a process that started milliseconds ago.
    for (var wait = Stopwatch.StartNew(); instances.Live().Length < 3 && wait.ElapsedMilliseconds < 5000;) await Task.Delay(20);
    Check(instances.Live().Length == 3, "main editor and both instances observed");
    Reject<InvalidOperationException>(() => instances.Resolve(null), "instance 'b'", "ambiguous selection rejected with candidates");
    Reject<InvalidOperationException>(() => instances.Resolve(int.MaxValue), "No controllable", "unknown process rejected");
    Reject<InvalidOperationException>(() => Launch(instances, "a", "C:/c.gproj"), "already running", "running name rejected");
    Reject<InvalidOperationException>(() => Launch(instances, "c", "c:/A.gproj"), "already has this project", "same project rejected");
    // Same saved PID and time, but a different executable name. Never try to launch a real editor here.
    var otherEditors = new WorkbenchInstances(configuration with
    {
        Workbench = configuration.Workbench! with { Executable = Path.Combine(root, "DifferentEditor.exe") }
    });
    Reject<InvalidOperationException>(() => otherEditors.Launch("a", "C:/a.gproj", [],
        _ => throw new InvalidOperationException("launch probe reached")), "launch probe reached",
        "old instance records for unrelated processes do not reserve names or projects");
    var contextA = instances.Resolve(a.ProcessId);
    var contextB = instances.Resolve(b.ProcessId);
    Check(contextA.Configuration.Workbench is { } wa && wa.RuntimePort == a.Port && wa.ProcessId == a.ProcessId &&
        contextB.Configuration.Workbench!.RuntimePort == b.Port, "calls bind to the instance's own process and port");
    Check(!ReferenceEquals(contextA.Session, contextB.Session) && ReferenceEquals(contextA, instances.Resolve(a.ProcessId)), "state is per process and stable");
    Check(contextA.Configuration.LogDirectories.Single().Value == a.LogDirectory && own.Configuration.LogDirectories.ContainsKey("workbench"), "reload diagnostics read the instance's own logs");
    Check(ReferenceEquals(instances.ForId(WorkbenchInstances.NewId(b.ProcessId)), contextB), "ID-only calls route to their editor");
    Reject<ArgumentException>(() => instances.ForId(Guid.NewGuid().ToString("N")), "Unknown or expired ID", "foreign ID rejected");
    Directory.CreateDirectory(Path.Combine(a.LogDirectory, "logs_2026-01-01_00-00-00"));
    File.WriteAllText(Path.Combine(a.LogDirectory, "logs_2026-01-01_00-00-00", "console.log"), "hello from a\n");
    var logs = new ConsoleLogs(configuration, instances);
    Check(logs.Read(a.LogSource, null, "session", 0, null, null, null, false, 1, 10, null, default).Entries[0].Text == "hello from a", "instance log readable by label");

    // Game servers and clients.
    Check(a.GamePort >= 2101 && b.GamePort >= 2101 && a.GamePort != b.GamePort, "instances have separate game server ports");
    var server = GameIsolation.Apply("-scrDefine X -addr 0.0.0.0:2001", a, "server", "addr", a.GamePort);
    Check(server.StartsWith("-scrDefine X ") && server.EndsWith($" -addr 127.0.0.1:{a.GamePort}") && server.Contains($"-profile \"{a.Directory.Replace('\\', '/')}/server\""), "server keeps own parameters and gets the instance port and profile last");
    Check(server.Contains(" -nothrow ") && GameIsolation.Apply(server.Replace(" -nothrow", ""), a, "server", "addr", a.GamePort) == server, "parameters from an earlier version are upgraded in place");
    Check(GameIsolation.Apply(server, a, "server", "addr", 2199) == server.Replace($":{a.GamePort}", ":2199"), "reapplying replaces only the managed part");
    var folders = GameIsolation.Apply("-addonsDir \"C:/my addons,C:/new project\" -x", a, "server", "addr", a.GamePort, "C:/Program Files (x86)/game/addons,C:/new project");
    Check(folders.Contains(" -addonsDir \"C:/Program Files (x86)/game/addons,C:/new project,C:/my addons\" -profile ") &&
        GameIsolation.Apply(folders, a, "server", "addr", a.GamePort, "C:/Program Files (x86)/game/addons,C:/new project") == folders &&
        GameIsolation.Apply("", a, "server", "addr", a.GamePort, "C:/a b") == GameIsolation.Apply("", a, "server", "addr", a.GamePort).Replace(" -profile", " -addonsDir \"C:/a b\" -profile"), "server and clients get the editor's addon folders in quotes, together with saved ones");
    var background = GameIsolation.Apply("-noSound", a, "client1", "client", 2101);
    Check(background.Contains(" -window -nofocus -forceupdate ") && !server.Contains("-nofocus") && GameIsolation.Apply(background, a, "client1", "client", 2101) == background &&
        GameIsolation.Apply(background.Replace(" -window -nofocus -forceupdate", ""), a, "client1", "client", 2101) == background, "clients open as inactive windows, added once");
    Check(GameIsolation.Apply(GameIsolation.Apply("", a, "client1", "client", 2101), a, "client1", null, 0).IndexOf("-client", StringComparison.Ordinal) < 0, "address removed when it does not apply");
    string[] client = ["game.exe", "-client", "-rpl-reconnect", "-profile", "PeerPlugin1", "-reforgerMcp", "a", "-profile", "C:/i/client1", "-client", "127.0.0.1:2105"];
    Check(GameProcesses.Role("ArmaReforgerSteamDiag", client) == "client" && GameProcesses.TargetPort(client) == 2105 && GameProcesses.TargetPort(["x", "-client", "-nofocus"]) == 2001, "client target port from last option, stock default otherwise");
    Check(MultiplayerProcess.LogRoot(client) == Path.Combine("C:/i/client1", "logs"), "client log directory from last profile");
    Check(GameProcesses.Role("ArmaReforgerServerDiag", ["x", "-server", "w.ent"]) == "server" && !GameProcesses.IsGame("ArmaReforgerWorkbenchSteamDiag") && !GameProcesses.IsGame("ArmaReforger_BE") && !GameProcesses.IsGame("ArmaReforgerSteam"), "servers classified, editors and launchers excluded");
    Check(GameMouse.Applies("ArmaReforgerSteamDiag", ["x", "-client", "-nofocus"]) && !GameMouse.Applies("ArmaReforgerSteamDiag", ["x"]) &&
        !GameMouse.Applies("ArmaReforgerSteam", ["x", "-nofocus"]) && !GameMouse.Applies("ArmaReforger_BE", ["x", "-nofocus"]), "mouse is taken only from background test clients, never the normal game");
    using (var socket = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
        Check(GameProcesses.UdpPorts()[Environment.ProcessId].Contains(((System.Net.IPEndPoint)socket.Client.LocalEndPoint!).Port), "UDP port owner observed");
    Directory.CreateDirectory(Path.Combine(a.Directory, "client1", "logs"));
    Check(instances.LogSources().ContainsKey("instance-a/client1") && !instances.LogSources().ContainsKey("instance-a/profile"), "client logs listed with their instance");

    // Import sources.
    var addon = Directory.CreateDirectory(Path.Combine(root, "addon", "Assets")).FullName;
    var gproj = Path.Combine(root, "addon", "addon.gproj");
    File.WriteAllText(gproj, ""); File.WriteAllText(Path.Combine(addon, "a.fbx"), ""); File.WriteAllText(Path.Combine(addon, "a.wav"), ""); File.WriteAllText(Path.Combine(addon, "a.xob"), ""); File.WriteAllText(Path.Combine(root, "x.wav"), "");
    var model = ImportFiles.Resolve("Assets/a.fbx", gproj);
    Check(model.File == "Assets/a.fbx" && model.Root.EndsWith("/addon/") && model.Output!.EndsWith("a.xob") && !model.Registered, "import source resolved to its addon and output");
    File.WriteAllText(Path.Combine(addon, "a.xob.meta"), "");
    Check(ImportFiles.Resolve(Path.Combine(addon, "a.fbx"), null).Registered && ImportFiles.Resolve(Path.Combine(addon, "a.wav"), null) is { Output: null, Registered: false }, "registration found beside the output");
    Reject<ArgumentException>(() => ImportFiles.Resolve("Assets/a.xob", gproj), "source file", "import result is not a source");
    Reject<ArgumentException>(() => ImportFiles.Resolve("Assets/none.fbx", gproj), "not found", "missing source named");
    Reject<ArgumentException>(() => ImportFiles.Resolve(Path.Combine(root, "x.wav"), null), ".gproj", "source outside an addon refused");

    // Plain runtime arguments.
    static string Type(object value) => RuntimeCall.Typed(System.Text.Json.JsonSerializer.SerializeToElement(value)).GetProperty("type").GetString()!;
    Check(Type(5) == "int" && Type(1.5) == "float" && Type(true) == "bool" && Type("a") == "string" && Type(new[] { 1, 2, 3 }) == "vector" && Type(new { type = "float", value = 2 }) == "float", "plain argument types");

    Reject<ArgumentException>(() => new Workbench(configuration, instances).OpenProject(gproj, default, title: "Radio"), "named instance", "title requires private instance");

    // Recovery.
    instances.Retitle(b.ProcessId, "Radio Range");
    Check(b.Caption == "Radio Range" && b.Name == "b" && b.ProjectPath == "C:/b.gproj" && a.Caption == "A", "caption scoped to its process, profile and addon unchanged");
    var restarted = new WorkbenchInstances(configuration);
    Check(restarted.Resolve(b.ProcessId).Managed!.Caption == "Radio Range", "task caption survives server restart");
    Check(restarted.Resolve(b.ProcessId) is { Managed.Name: "b" } recovered && recovered.Configuration.Workbench!.RuntimePort == b.Port, "server restart keeps instance identity and port");
    started[0].Kill(); started[0].WaitForExit();
    Reject<InvalidOperationException>(() => instances.Resolve(a.ProcessId), "No controllable", "closed editor is not replaced by another");
    Check(ReferenceEquals(instances.ForId(WorkbenchInstances.NewId(a.ProcessId)), contextA), "results of a closed editor stay pollable");
    var again = Launch(instances, "a", "C:/a.gproj");
    Check(again.ProcessId != a.ProcessId && again.Directory == a.Directory, "closed instance can be reopened by name");
    Reject<InvalidOperationException>(() => new Workbench(configuration, instances).OpenProject(Project(), default), "instance=<name>", "shared launch still refuses and points to named instances");
    Console.WriteLine($"Passed {count} instance checks.");
}
finally
{
    foreach (var process in started) { try { process.Kill(); } catch (InvalidOperationException) { } process.Dispose(); }
    Registry.CurrentUser.DeleteSubKeyTree(registryPath, false);
    if (Directory.Exists(root)) Directory.Delete(root, true);
}

string Project()
{
    var path = Path.Combine(root, "p.gproj");
    File.WriteAllText(path, "");
    return path;
}
