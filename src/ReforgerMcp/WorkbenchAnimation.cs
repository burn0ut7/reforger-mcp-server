using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol.Protocol;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

[McpServerToolType]
public sealed class WorkbenchAnimationTools(Configuration configuration, WorkbenchInstances instances, WindowCapture capture)
{
    [McpServerTool(Name = "workbench_animation", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("create saves an immutable clip, Game scripts and an editable .conf with .meta. Reuse player and definition once per addon, then select the resource per anchor. read returns its spec. Embedded Play: check compiles the generated clip with the Game module, status returns camera and live poses. play or seek with clip starts one local visual preview. Use its session for pause/resume/seek/replay/stop (restores targets, removes meshes). Silent seek takes ms. Or supply scene for native CinematicEntity status/play/pause/stop, which can run authored game events.")]
    public async Task<object> Animation(string action, int? processId = null, string? clip = null, string? session = null,
        [Description("create only: {name,collision?,tracks:[{target,mesh?,vehicle?,engine?,crew?:[{seat,character,index?,fromMs?,untilMs?}],collision?,keys:[{ms,p,r?,scale?,ease?,drive?}]}],cues?:[{ms,name,fx?:{p,target?,particle?,size?,sound?,event?,lifetimeMs?}}]}. vehicle=.et car or helicopter local cinematic replica with native simulation, engine auto|on|off. Crew uses exact compartment names, character .et, duplicate-name index 0, inclusive start 0 and exclusive end -1 (keep). Do not use a mesh alongside vehicle. Mesh collision defaults to both (moving then static). Choose both|moving|settled|off per clip or override per track. Named world targets stay visual. Legacy track solidAtEnd=true means settled, false means off. fx.p offsets the origin or target at emission. Use GUID-qualified .ptc particles or .acp sound with event. Real-time playback only. target=exact unparented nonphysical nonreplicated entity name, or label with GUID-qualified .xob mesh. p=[x,y,z] metres, r=[yaw,pitch,roll] degrees (default zero), scale=1, outgoing ease=linear|smooth|in|out|hold. Optional spec.patterns=[{name,seed,startMs,count,minGapMs,maxGapMs,choices:[fx,...]}] bake varied ambient cues with the same name. Up to 32 tracks, 512 keys, 64 total cues. Use tracks=[] for effects only.")] JsonElement? spec = null,
        int? ms = null, [Description("Optional [x,y,z] translation at preview creation.")] float[]? origin = null,
        string? scene = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var root = configuration.DataDirectory;
            if (action is "create" or "read")
            {
                if (session != null || scene != null || ms != null || origin != null || processId != null)
                    throw new ArgumentException("create takes only spec. read takes only clip.");
                if (action == "create" && spec.HasValue && clip == null)
                    return AnimationClip.Compile(spec.Value.GetRawText()).Save(root);
                if (action == "read" && !spec.HasValue)
                    return JsonElement.Parse(AnimationClip.Read(root, clip).EditableJson);
                throw new ArgumentException("Supply spec for create or clip for read.");
            }
            if (spec.HasValue || processId is null or <= 0)
                throw new ArgumentException("Live actions require processId. Use create for spec.");
            var command = AnimationCommand.Validate(action, clip, session, ms, origin, scene);
            var data = clip == null ? null : AnimationClip.Read(root, clip);
            if (data != null && ms > data.DurationMs) throw new ArgumentException("Seek exceeds clip duration.");
            return await instances.Session(processId.Value).Animation(processId.Value, command, data, cancellationToken);
        }
        catch (Exception e) when (e is not (OperationCanceledException or McpException)) { throw new McpException(e.Message); }
    }

    [McpServerTool(Name = "workbench_animation_review", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Silent seek through 1–6 times (milliseconds) in an active preview. Returns ordered World Editor PNGs with pose, terrain and world bounds readback. Leaves preview paused at last seek, including on capture failure. Requires capture_windows windowId for that editor. No cue delivery.")]
    public async Task<CallToolResult> Review(int processId, string session, string windowId, int[] times,
        int maxDimension = 960, CancellationToken cancellationToken = default)
    {
        try
        {
            if (times is not { Length: >= 1 and <= 6 } || times.Any(t => t is < 0 or > 3600000) ||
                maxDimension is < 320 or > 1600 || !Guid.TryParseExact(session, "N", out _))
                throw new ArgumentException("Use the active session, 1–6 valid times in ms and maxDimension 320–1600.");
            return (CallToolResult)await instances.Session(processId).ReviewAnimation(processId, session, windowId, times, maxDimension, capture, cancellationToken);
        }
        catch (Exception e) when (e is not (OperationCanceledException or McpException)) { throw new McpException(e.Message); }
    }
}

internal sealed record AnimationCommand(string Action, string? Session, int Ms, float[] Origin, string? Scene)
{
    internal static AnimationCommand Validate(string action, string? clip, string? session, int? ms, float[]? origin, string? scene)
    {
        if (scene != null)
        {
            if (string.IsNullOrWhiteSpace(scene) || scene.Length > 128 || scene.Any(char.IsControl) ||
                clip != null || session != null || origin != null || ms != null || action is not ("play" or "pause" or "stop" or "status"))
                throw new ArgumentException("Native scene takes only play, pause, stop or status with an exact scene name.");
        }
        else
        {
            if ((action == "seek") != ms.HasValue || ms is < 0 or > 3_600_000)
                throw new ArgumentException("Only seek takes a required ms in 0–3600000.");
            if (action == "check")
            {
                if (clip == null || session != null || origin != null)
                    throw new ArgumentException("Use check with only processId and clip.");
            }
            else if (action == "play" || action == "seek" && session == null)
            {
                if (session != null || clip == null) throw new ArgumentException("Start with clip and optional origin.");
                if (origin != null) CameraPose.Read(origin, "origin");
            }
            else if (clip != null || origin != null || (action switch
            {
                "status" => session != null,
                "seek" or "stop" or "resume" or "pause" or "replay" => !Guid.TryParseExact(session, "N", out _),
                _ => true
            })) throw new ArgumentException("Use status with processId only, or pause/resume/seek/replay/stop with the active session.");
        }
        return new(action, session, ms ?? 0, origin ?? [0, 0, 0], scene);
    }
}

public sealed partial class WorkbenchSession
{
    internal Task<object> Animation(int processId, AnimationCommand command, AnimationClip? clip, CancellationToken ct) =>
        Run(token => ExchangeAnimation(processId, command, clip, token), ct);

    private JsonElement ExchangeAnimation(int processId, AnimationCommand command, AnimationClip? clip, CancellationToken token)
    {
        var port = configuration.Workbench?.RuntimePort ?? throw new InvalidOperationException("Configure runtimePort and install the profile adapter.");
        using var process = SelectProcess();
        if (process.Id != processId) throw new InvalidOperationException("Workbench process changed.");
        RuntimeNet.VerifyListener(port, processId);
        var receipt = Guid.NewGuid().ToString("N");
        token.ThrowIfCancellationRequested();
        var result = RuntimeNet.Call(port, new
        {
            APIFunc = "RST_Animation", build = Adapter.Build, token = receipt, action = command.Action,
            clip = clip?.Id ?? "", session = command.Session ?? "", scene = command.Scene ?? "", ms = command.Ms,
            origin = command.Origin.Select(CameraPose.WireFloat), records = clip == null ? "" :
                command.Action == "check" ? AnimationClip.PlayerSource() + "\n" + clip.Export() : string.Join(';', clip.Records)
        });
        if (!result.TryGetProperty("adapterBuild", out var build) || build.GetString() != Adapter.Build ||
            !result.TryGetProperty("token", out var echo) || echo.GetString() != receipt ||
            !result.TryGetProperty("state", out var state) || string.IsNullOrEmpty(state.GetString()))
            throw new InvalidOperationException("Animation response identity mismatch. Check runtime setup and status before further actions.");
        return result;
    }

    // JsonApiStruct omits empty arrays, including the poses of a cue-only timeline.
    internal static JsonElement PreviewPoses(JsonElement view) =>
        view.TryGetProperty("poses", out var poses) ? poses : JsonElement.Parse("[]");

    private JsonElement ObservePreview(int processId, string session, CancellationToken token)
    {
        var view = ExchangeAnimation(processId, new("status", null, 0, [0, 0, 0], null), null, token);
        if (view.GetProperty("session").GetString() != session ||
            view.GetProperty("state").GetString() is not ("paused" or "playing" or "finished"))
            throw new InvalidOperationException("Preview unavailable or session changed. Check animation status.");
        return view;
    }

    private JsonElement VerifyPreview(int processId, string session, int ms, CancellationToken token)
    {
        var view = ObservePreview(processId, session, token);
        if (view.GetProperty("state").GetString() != "paused" || view.GetProperty("ms").GetInt32() != ms)
            throw new InvalidOperationException("Preview changed during capture. Check animation status.");
        return view;
    }

    private JsonElement SeekPreview(int processId, string session, int ms, CancellationToken token)
    {
        var start = ExchangeAnimation(processId, new("seek", session, ms, [0, 0, 0], null), null, token);
        if (start.GetProperty("state").GetString() != "paused")
            throw new InvalidOperationException($"Seek failed at {ms} ms. Inspect animation status.");
        var watch = Stopwatch.StartNew();
        JsonElement view;
        do
        {
            Thread.Sleep(16);
            view = VerifyPreview(processId, session, ms, token);
            if (watch.ElapsedMilliseconds > 2500)
                throw new InvalidOperationException("Preview did not advance two world frames. Inspect rendering and status.");
        } while (view.GetProperty("frame").GetInt32() - start.GetProperty("frame").GetInt32() < 2);
        return view;
    }

    internal Task<object> ReviewAnimation(int processId, string session, string windowId, int[] times, int maxDimension,
        WindowCapture capture, CancellationToken ct) => Run(token =>
    {
        capture.CheckWorkbenchWindow(windowId, processId);
        var first = ObservePreview(processId, session, token);
        if (times.Max() > first.GetProperty("durationMs").GetInt32())
            throw new ArgumentException("Seek exceeds clip duration.");
        var output = new CallToolResult { Content = [] };
        foreach (int ms in times)
        {
            SeekPreview(processId, session, ms, token);
            var shot = capture.Screenshot(windowId, maxDimension, token).GetAwaiter().GetResult();
            var after = VerifyPreview(processId, session, ms, token);
            output.Content.Add(new TextContentBlock { Text = JsonSerializer.Serialize(new
            {
                ms, world = after.GetProperty("world"), poses = PreviewPoses(after),
                capturedAt = JsonSerializer.SerializeToElement(shot.Metadata).GetProperty("capturedAt")
            }) });
            output.Content.Add(ImageContentBlock.FromBytes(shot.Png, "image/png"));
        }
        return output;
    }, ct);
}
