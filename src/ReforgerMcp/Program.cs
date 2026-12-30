using System.Text.Json;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ReforgerMcp;

try
{
    if (args.Length == 2 && args[0] == "--check-config")
    {
        var check = Configuration.Check(args[1]);
        Console.WriteLine(JsonSerializer.Serialize(check, Configuration.Json));
        return check.Success ? 0 : 1;
    }
    if (args.Length == 4 && args[0] == "--config" && args[2] == "--hook-update")
    {
        var result = await NativeHookUpdate.Run(Configuration.Load(args[1]), args[3], CancellationToken.None);
        Console.WriteLine(JsonSerializer.Serialize(result, Configuration.Json));
        return 0; // Discovery completed; run.json explicitly requires review, never runtime approval.
    }
    // ReforgerMcp --config <json> --watch-log <processId> [--match <regex>] [--start-line <n>] [--once]
    if (args.Length >= 4 && args[0] == "--config" && args[2] == "--watch-log")
    {
        string? Value(string name) => Array.IndexOf(args, name) is > 3 and var i && i + 1 < args.Length ? args[i + 1] : null;
        var watched = Configuration.Load(args[1]);
        return await new ConsoleLogs(watched, new WorkbenchInstances(watched)).Watch(int.Parse(args[3]), Value("--match"), args.Contains("--once"),
            Value("--start-line") is { } line ? int.Parse(line) : null, Console.Out, CancellationToken.None);
    }
    // ReforgerMcp --config <json> --wait-test <processId> [<processId> ...]
    if (args.Length >= 4 && args[0] == "--config" && args[2] == "--wait-test")
        return await TestReports.WaitCommand(Configuration.Load(args[1]), [.. args[3..].Select(int.Parse)], Console.Out);
    var serveHttp = args.Length == 3 && args[2] == "--serve-http";
    if (args.Length < 2 || args[0] != "--config" || (args.Length != 2 && !serveHttp && !(args.Length == 4 && args[2] is "--prepare" or "--setup-runtime")))
        throw new ArgumentException("Usage: ReforgerMcp --config <json-path> [--serve-http | --setup-runtime <status|install|enable> | --prepare <target|all> | --hook-update <request.json>] | --check-config <json-path>");
    var config = Configuration.Load(args[1]);
    using var activityLifetime = new ActivityLifetime();
    WebApplicationBuilder? webBuilder = null;
    byte[]? tokenHash = null;
    if (serveHttp)
    {
        var http = config.LocalHttp ?? throw new InvalidDataException("--serve-http requires localHttp.port and localHttp.tokenFile.");
        var token = File.ReadAllText(http.TokenFile).Trim();
        if (token.Length < 32 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new InvalidDataException("localHttp.tokenFile must contain a random token of at least 32 URL-safe characters.");
        tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + token));
        webBuilder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        // Only our explicit transport configuration may create listeners.
        webBuilder.Configuration.Sources.Clear();
        webBuilder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, http.Port));
    }
    IHostApplicationBuilder builder = webBuilder is not null ? webBuilder : Host.CreateApplicationBuilder();
    builder.Logging.ClearProviders();
    builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    builder.Services.AddSingleton(config);
    builder.Services.AddSingleton<GhidraProcess>();
    builder.Services.AddSingleton<NativeEngine>();
    builder.Services.AddSingleton<PakStore>();
    builder.Services.AddSingleton<Workbench>();
    builder.Services.AddSingleton<WindowCapture>();
    builder.Services.AddSingleton<WorkbenchInstances>();
    builder.Services.AddSingleton<ProjectContext>();
    builder.Services.AddSingleton<ConsoleLogs>();
    builder.Services.AddSingleton<TestServer>();
    builder.Services.AddSingleton<ScriptChecks>();
    if (args.Length == 2 || serveHttp) builder.Services.AddHostedService(sp => sp.GetRequiredService<ScriptChecks>());
    builder.Services.AddSingleton<WorkbenchChoices>();
    if (args.Length == 2 || serveHttp) builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkbenchChoices>());
    if (args.Length == 2 || serveHttp) builder.Services.AddHostedService<WorkbenchAssertionMonitor>();
    if (args.Length == 2 || serveHttp) builder.Services.AddHostedService<WorkbenchFocusMonitor>();
    if (args.Length == 2 || serveHttp) builder.Services.AddHostedService<GameWindows>();
    builder.Services.AddSingleton<WorkbenchClosing>();
    if (args.Length == 2 || serveHttp) builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkbenchClosing>());
    if (args.Length == 2 || serveHttp)
    {
        var mcp = builder.Services.AddMcpServer(options => options.ServerInstructions = ServerGuide.Text)
            .WithTools<ScriptCheckTools>(ToolOutput.Json)
            .WithTools<EngineTools>(ToolOutput.Json).WithTools<PakTools>(ToolOutput.Json).WithTools<WorkbenchTools>(ToolOutput.Json).WithTools<WorkbenchClosingTools>(ToolOutput.Json).WithTools<WorkbenchImportTools>(ToolOutput.Json).WithTools<CaptureTools>(ToolOutput.Json).WithTools<VideoTools>(ToolOutput.Json).WithTools<WorkbenchScriptTools>(ToolOutput.Json).WithTools<WorkbenchEntityTools>(ToolOutput.Json).WithTools<WorkbenchTargetTools>(ToolOutput.Json).WithTools<WorkbenchPrefabTools>(ToolOutput.Json).WithTools<WorkbenchAnimationTools>(ToolOutput.Json).WithTools<MotionTools>(ToolOutput.Json).WithTools<WorkbenchRuntimeTools>(ToolOutput.Json).WithTools<WorkbenchRuntimeSetupTools>(ToolOutput.Json).WithTools<WorkbenchHistoryTools>(ToolOutput.Json).WithTools<WorkbenchMultiplayerTools>(ToolOutput.Json).WithTools<WorkbenchWindowTools>(ToolOutput.Json).WithTools<LogTools>(ToolOutput.Json).WithTools<TestServerTools>(ToolOutput.Json).WithTools<ProjectTools>(ToolOutput.Json).WithTools<WorkbenchChoicesTools>(ToolOutput.Json).WithTools<WorkbenchExtensionTools>(ToolOutput.Json);
        if (serveHttp) mcp.WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless);
        else mcp.WithStdioServerTransport();
        mcp.WithRequestFilters(filters => filters.AddCallToolFilter(next =>
            async (request, token) =>
            {
                using var use = request.Services?.GetService<WorkbenchInstances>()?.Using(request.Params?.Arguments);
                return await activityLifetime.Log!.Invoke(request, async (inner, innerToken) =>
                TestReports.Announce(config, inner.Params, await ToolOutput.ExplainArguments(next)(inner, innerToken)), token);
            })
            // A stable order keeps the client's cached prompt valid across server restarts.
            .AddListToolsFilter(next => async (request, token) =>
            {
                var listed = await next(request, token);
                listed.Tools = [.. listed.Tools.OrderBy(t => t.Name, StringComparer.Ordinal)];
                return listed;
            }));
        builder.Services.AddOptions<ModelContextProtocol.Server.McpServerOptions>().PostConfigure(options =>
        {
            foreach (var tool in options.ToolCollection ?? []) tool.ProtocolTool.InputSchema = ToolOutput.Schema(tool.ProtocolTool.InputSchema);
        });
    }
    using IHost host = webBuilder is not null ? webBuilder.Build() : ((HostApplicationBuilder)builder).Build();
    if (host is WebApplication web)
    {
        // A local endpoint is still reachable by browsers. Require an explicit token,
        // reject browser origins, and bind the Host header to the configured address.
        web.Use(async (context, next) =>
        {
            if (context.Request.Host.Value != $"127.0.0.1:{config.LocalHttp!.Port}" || context.Request.Headers.ContainsKey("Origin"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            var supplied = SHA256.HashData(Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString()));
            if (!CryptographicOperations.FixedTimeEquals(tokenHash!, supplied))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            await next(context);
        });
        web.MapMcp("/mcp");
    }
    var engine = host.Services.GetRequiredService<NativeEngine>();
    if (args.Length == 2 || serveHttp)
        activityLifetime.Log = new ToolActivityLog(Path.Combine(config.DataDirectory, "tool-activity"), serveHttp ? "http-stateless" : "stdio");
    try
    {
        if (args.Length == 4 && args[2] == "--setup-runtime")
        {
            var context = host.Services.GetRequiredService<WorkbenchInstances>().Resolve(null);
            var session = context.Session;
            var result = JsonSerializer.SerializeToElement(await session.RuntimeSetup(args[3], context.ProcessId, CancellationToken.None), Configuration.Json);
            while (result.TryGetProperty("state", out var state) && state.GetString() == "pending")
            {
                Console.Error.WriteLine(JsonSerializer.Serialize(result, Configuration.Json));
                await Task.Delay(500);
                result = JsonSerializer.SerializeToElement(await session.Operation(result.GetProperty("operationId").GetString()!, CancellationToken.None), Configuration.Json);
            }
            Console.WriteLine(JsonSerializer.Serialize(result, Configuration.Json));
            return result.TryGetProperty("state", out var finalState) && finalState.GetString() == "ready" ? 0 : 1;
        }
        else if (args.Length == 4)
        {
            await host.StartAsync();
            var token = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
            var targets = args[3] == "all" ? config.Targets.Keys.ToArray() : [args[3]];
            foreach (var target in targets)
            {
                var job = await engine.Prepare(target,token);
                while (job.State is "queued" or "running")
                {
                    Console.WriteLine(JsonSerializer.Serialize(job,Configuration.Json));
                    await Task.Delay(TimeSpan.FromSeconds(15),token);
                    job = engine.JobStatus(job.Id,false);
                }
                Console.WriteLine(JsonSerializer.Serialize(job,Configuration.Json));
                if (job.State != "ready") throw new InvalidOperationException("Preparation did not complete: " + job.Error);
            }
            await host.StopAsync();
        }
        else
        {
            await host.StartAsync();
            await host.WaitForShutdownAsync();
        }
    }
    finally
    {
        activityLifetime.Dispose();
        await engine.DisposeAsync();
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

// Created only after the exclusive data owner is acquired; disposed after the host stops.
file sealed class ActivityLifetime : IDisposable
{
    public ToolActivityLog? Log { get; set; }
    public void Dispose() => Log?.Dispose();
}
