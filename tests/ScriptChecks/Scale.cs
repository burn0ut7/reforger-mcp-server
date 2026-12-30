using System.Diagnostics;
using System.Text.Json;
using ReforgerMcp;

// Optional live test. Never edit an argument project. Each lane gets an independent
// source checkout with the same relative probe name, but a different expected symbol.
internal static class Scale
{
    private sealed record Checkout(string Project, string Probe, string Base, string Label, int Files, int Lane);

    internal static async Task Run(Configuration config, Fixture fixture, string[] paths, bool warm, bool previewOnly)
    {
        var projects = paths.Select((path, i) =>
        {
            var source = ScriptSnapshot.Capture(ScriptInput.Create(path, null), config.Workbench!, default);
            string root = Path.Combine(fixture.Root, "lane-" + i);
            source.Stage(root, null);
            string project = source.Main(root);
            string probe = Path.Combine(Path.GetDirectoryName(project)!, "Scripts", "Game", "RST_Probe.c");
            if (File.Exists(probe)) throw new InvalidDataException("Test probe name is already in use.");
            string code = "class RST_Provider { int Provide" + i + "() { return 42; } }\n" +
                "modded class RST_Provider { override int Provide" + i + "() { return super.Provide" + i + "() + 1; } }\n";
            Fixture.Put(probe, code);
            var caller = Path.Combine(Path.GetDirectoryName(probe)!, "RST_Caller.c");
            if (File.Exists(caller)) throw new InvalidDataException("Test caller name is already in use.");
            Fixture.Put(caller, "class RST_Caller : RST_Provider { int Read() { return Provide" + i + "(); } }\n");
            return new Checkout(project, probe, code, source.Projects[0].Id, source.Count, i);
        }).ToArray();

        using var service = new ScriptChecks(config);
        await service.StartAsync(default);
        var tools = new ScriptCheckTools(service);
        static void Log(object value) => Console.WriteLine(JsonSerializer.Serialize(value, ToolOutput.Json));
        static void Check(ScriptResult result, string state)
        {
            if (result.State != state)
                throw new InvalidOperationException($"Expected {state}, got {result.State} for {result.ProjectPath}: {result.Reason} " +
                    result.Validation?.Diagnostics.FirstOrDefault()?.Message);
        }

        async Task<ScriptResult> RunOne(Checkout c, string mode, string state)
        {
            var reply = (ScriptResult)await tools.Check(c.Project, mode, mode == "auto" ? c.Probe : null, maxDiagnostics: 100, warmFull: warm, details: true);
            Check(reply, state);
            return reply;
        }

        async Task Batch(string label, string mode, string state)
        {
            var start = Stopwatch.StartNew();
            var rows = await Task.WhenAll(projects.Select(c => Task.Run(async () =>
            {
                var begin = start.ElapsedMilliseconds;
                var result = await RunOne(c, mode, state);
                if (label == "fault")
                    Fixture.Assert(result.Validation!.Diagnostics.Any(d => d.Message.Contains("RST_Missing" + c.Lane + "(") ||
                        d.Message.Contains("RST_Missing" + c.Lane + "'")), "Wrong project's failure.");
                if (label == "caller")
                    Fixture.Assert(result.Validation!.Diagnostics.Any(d => d.Path?.EndsWith("RST_Caller.c", StringComparison.OrdinalIgnoreCase) == true &&
                        d.Message.Contains("Provide" + c.Lane)), "Did not validate unchanged caller.");
                return new { c.Label, c.Files, startMs = begin, endMs = start.ElapsedMilliseconds,
                    result.State, result.ElapsedMs, result.StartupMs, result.CompilerMs, result.Memory };
            })));
            var status = service.Pool.Status();
            var overlap = rows.Min(x => x.endMs) - rows.Max(x => x.startMs);
            Fixture.Assert(overlap > 0 && rows.Select(r => r.Memory!.ProcessId).Distinct().Count() == rows.Length, "Expected independent processes.");
            Log(new { label, elapsedMs = start.ElapsedMilliseconds, overlapMs = overlap, status.WorkingSetBytes,
                status.PrivateBytes, status.AvailablePhysicalBytes, status.AvailableCommitBytes, rows });
        }

        if (!previewOnly)
        {
            await Batch("cold", "full", "passed");
            await Batch(warm ? "warm" : "repeat", "full", "passed");
            foreach (var c in projects) File.WriteAllText(c.Probe, c.Base.Replace("+ 1;", $"+ RST_Missing{c.Lane}();"));
            await Batch("fault", "full", "failed");
            foreach (var c in projects) File.WriteAllText(c.Probe, c.Base.Replace("Provide" + c.Lane, "Renamed" + c.Lane));
            await Batch("caller", "full", "failed");
            foreach (var c in projects) File.WriteAllText(c.Probe, c.Base);
            await Batch("repair", "full", "passed");
            foreach (var w in service.Pool.Status().Workers)
                Fixture.Assert(service.Pool.Release(w.WorkerId!) == "released", "Full worker release.");
        }

        await Batch("prepare", "prepare", "prepared");
        var total = Stopwatch.StartNew();
        var results = await Task.WhenAll(projects.Select(c => Task.Run(async () =>
        {
            var ms = new List<long>();
            for (int i = 2; i < 34; i++)
            {
                File.WriteAllText(c.Probe, c.Base.Replace("+ 1;", $"+ {i};"));
                var result = await RunOne(c, "auto", "preview");
                Fixture.Assert(result is { Modded: true, RequiresFullCheck: true, Validation: null }, "Invalid preview authority.");
                ms.Add(result.ElapsedMs);
            }
            return new { c.Label, ms };
        })));
        var times = results.SelectMany(r => r.ms).Order().ToArray();
        var workers = service.Pool.Status();
        Log(new { label = "previews", elapsedMs = total.ElapsedMilliseconds, count = times.Length, p50 = times[times.Length / 2],
            p95 = times[(int)(times.Length * .95)], max = times[^1], below100 = times.Count(t => t < 100),
            workers.WorkingSetBytes, workers.PrivateBytes, results });
        await service.StopAsync(default);
        Fixture.Assert(service.Pool.Status().Workers.Length == 0, "Workers leaked at shutdown.");
    }
}
