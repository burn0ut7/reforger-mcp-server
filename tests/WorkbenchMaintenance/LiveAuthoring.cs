using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ReforgerMcp;

// Explicitly opt-in, disposable update fixture only. Never select a user's world.
internal static class LiveAuthoring
{
    internal static async Task<int> Run(string[] args)
    {
        if (args.Length != 5)
            throw new ArgumentException("--authoring-live <configuration.json> <Workbench PID> <probe entity ID> <new evidence directory>");
        const string world = "$RSTUpdateAcceptance:Worlds/Acceptance.ent";
        int pid = int.Parse(args[2]);
        string entityId = args[3], output = Path.GetFullPath(args[4]);
        if (Directory.Exists(output)) throw new IOException("Use a new evidence directory.");
        Directory.CreateDirectory(output);
        var checks = new List<object>();
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        int sequence = 0;
        bool passed = false;
        string? failure = null;
        string token = "";
        void Save(string name, object value) => File.WriteAllText(Path.Combine(output, name), JsonSerializer.Serialize(value, options));
        void Check(bool condition, string name)
        {
            checks.Add(new { name, passed = condition });
            if (!condition) throw new InvalidOperationException(name);
            Console.WriteLine("PASS " + name);
        }
        try
        {
            var config = Configuration.Load(args[1]);
            var http = config.LocalHttp ?? throw new InvalidOperationException("Shared HTTP server required.");
            token = File.ReadAllText(http.TokenFile).Trim();
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://127.0.0.1:{http.Port}/mcp"),
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
            }), cancellationToken: deadline.Token);
            async Task<JsonElement> Call(string tool, object arguments)
            {
                var map = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(arguments))!;
                while (true)
                {
                    var reply = await client.CallToolAsync(tool, map, cancellationToken: deadline.Token);
                    string text = string.Join("\n", reply.Content.OfType<TextContentBlock>().Select(c => c.Text));
                    Save($"{++sequence:000}-{tool}.json", new { arguments = map, reply.IsError, text });
                    if (reply.IsError == true) throw new InvalidOperationException(text);
                    var result = JsonDocument.Parse(text).RootElement.Clone();
                    if (result.TryGetProperty("operationCompleted", out var done) && !done.GetBoolean())
                    {
                        // Poll the original operation, never replay a mutation. Full details
                        // avoid mistaking an unchanged revision for terminal completion.
                        tool = "workbench_operation";
                        map = new() { ["operationId"] = result.GetProperty("operationId").GetString(), ["details"] = true };
                        await Task.Delay(200, deadline.Token);
                        continue;
                    }
                    return result;
                }
            }
            string State(JsonElement value) => value.GetProperty("state").GetString()!;
            JsonElement Item(JsonElement value, string key) => value.GetProperty("items").EnumerateArray().Single(p => p.GetProperty("name").GetString() == key);
            string Value(JsonElement value, string key) => Item(value, key).GetProperty("resolvedValue").GetString()!;
            Task<JsonElement> Properties() => Call("workbench_inspect_entity", new { processId = pid, expectedWorld = world, entityId, component = 0, section = "properties" });
            async Task Edit(JsonElement observed, string action, string key, object? value = null, int index = -1)
            {
                var result = await Call("workbench_edit_entity", new { editToken = observed.GetProperty("editToken").GetString(), action, key, value, index });
                Check(State(result) == "updated", action + " " + key);
            }
            async Task History(string action)
            {
                var result = await Call("workbench_history", new { processId = pid, expectedWorld = world, action });
                Check(State(result) == "updated", "history " + action);
            }
            // Native property inspection also checks exact world, stopped Play,
            // active subscene and token freshness before any subsequent mutation.
            var initial = await Properties();
            Check(State(initial) == "observed" && initial.GetProperty("inActiveSubscene").GetBoolean(), "fixture properties observed in active subscene");
            var query = await Call("workbench_query_entities", new { processId = pid, expectedWorld = world, nameContains = "RST_UpdateProbe" });
            Check(query.GetProperty("entities").EnumerateArray().Any(e => e.GetProperty("entityId").GetString() == entityId && e.GetProperty("name").GetString() == "RST_UpdateProbe"), "fixture entity identity");
            string beforeScalar = Value(initial, "m_iEditable");
            int changedScalar = int.Parse(beforeScalar) == 19 ? 20 : 19;
            string beforeArray = Value(initial, "m_aNumbers");
            int beforeCount = Item(initial, "m_aNumbers").GetProperty("arrayCount").GetInt32();
            await Edit(initial, "set", "m_iEditable", changedScalar);
            Check(Value(await Properties(), "m_iEditable") == changedScalar.ToString(), "scalar independent readback");
            await History("undo");
            Check(Value(await Properties(), "m_iEditable") == beforeScalar, "scalar undo readback");
            await History("redo");
            Check(Value(await Properties(), "m_iEditable") == changedScalar.ToString(), "scalar redo readback");
            await History("undo");
            var restored = await Properties();
            Check(Value(restored, "m_iEditable") == beforeScalar && Item(restored, "m_iEditable").GetProperty("localOverride").GetBoolean() == Item(initial, "m_iEditable").GetProperty("localOverride").GetBoolean(), "scalar restored including local presence");
            await Edit(restored, "set", "m_aNumbers", new[] { 5, 6 });
            var array = await Properties();
            Check(Value(array, "m_aNumbers") == "5,6", "array set readback");
            await Edit(array, "insert_value", "m_aNumbers", 7, 1);
            array = await Properties();
            Check(Value(array, "m_aNumbers") == "5,7,6", "array insertion readback");
            await Edit(array, "remove_value", "m_aNumbers", index: 0);
            array = await Properties();
            Check(Value(array, "m_aNumbers") == "7,6", "array removal readback");
            await History("undo");
            Check(Value(await Properties(), "m_aNumbers") == "5,7,6", "array removal undo");
            await History("undo");
            Check(Value(await Properties(), "m_aNumbers") == "5,6", "array insertion undo");
            await History("undo");
            restored = await Properties();
            Check(Value(restored, "m_aNumbers") == beforeArray && Item(restored, "m_aNumbers").GetProperty("arrayCount").GetInt32() == beforeCount && Item(restored, "m_aNumbers").GetProperty("localOverride").GetBoolean() == Item(initial, "m_aNumbers").GetProperty("localOverride").GetBoolean(), "array restored including local presence");
            Check(State(await Call("workbench_save_world", new { processId = pid, expectedWorld = world })) == "saved", "fixture saved");
            Check(State(await Call("workbench_open_world", new { processId = pid, resourceName = world })) == "opened", "fixture reopened");
            restored = await Properties();
            Check(Value(restored, "m_iEditable") == beforeScalar && Value(restored, "m_aNumbers") == beforeArray, "saved values independently persisted");
            passed = true;
        }
        catch (Exception error)
        {
            failure = token.Length == 0 ? error.Message : error.Message.Replace(token, "[redacted]", StringComparison.Ordinal);
            Console.Error.WriteLine(failure);
        }
        finally
        {
            Save("report.json", new { passed, failure, processId = pid, world, entityId, checks,
                scope = "Scalar/value-array edits, independent readback, native history and save/reopen in the explicit disposable fixture. Not full-tool certification.",
                failurePolicy = "On failure, preserve evidence and current fixture state. Do not guess an undo count or replay an uncertain write." });
        }
        return passed ? 0 : 1;
    }
}
