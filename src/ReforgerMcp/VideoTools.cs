using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

[McpServerToolType]
public sealed class VideoTools(WindowCapture capture, WorkbenchSession workbench)
{
    [McpServerTool(Name = "capture_video", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Record a selected Workbench/game window as silent MP4 with local frame map and HTML player. Use screenshots for static checks. Supply durationMs (250–30000) for live video, or animationSession + processId for every frame of a custom preview (silently seeks to end, leaves paused, poll workbench_operation). fps 1–60, max 1800 intervals. Optional crop [left,top,width,height] in source pixels. maxDimension 320–1920.")]
    public async Task<object> Record(string windowId, int? durationMs = null, int fps = 30, int maxDimension = 1600,
        int[]? crop = null, string? animationSession = null, int? processId = null, CancellationToken cancellationToken = default)
    {
        try
        {
            if (animationSession == null && durationMs.HasValue && !processId.HasValue)
                return await capture.Video(windowId, durationMs.Value, fps, maxDimension, crop, null, cancellationToken);
            if (durationMs.HasValue || processId is not > 0 || !Guid.TryParseExact(animationSession, "N", out _))
                throw new ArgumentException("Supply durationMs for live video, or animationSession and processId for timeline video.");
            return await workbench.AnimationVideo(processId.Value, animationSession, windowId, fps, maxDimension, crop, capture, cancellationToken);
        }
        catch (Exception e) when (e is not (OperationCanceledException or McpException)) { throw new McpException(e.Message); }
    }
}

public sealed partial class WorkbenchSession
{
    internal Task<object> AnimationVideo(int processId, string session, string windowId, int fps, int maxDimension, int[]? crop,
        WindowCapture capture, CancellationToken ct) => Start(token =>
    {
        capture.CheckWorkbenchWindow(windowId, processId);
        var first = ObservePreview(processId, session, token);
        var clip = AnimationClip.Read(configuration.DataDirectory, first.GetProperty("clip").GetString());
        if (first.GetProperty("durationMs").GetInt32() != clip.DurationMs)
            throw new InvalidOperationException("Preview duration differs from stored clip.");
        var timeline = new VideoTimeline(clip, ms => PreviewPoses(SeekPreview(processId, session, ms, token)),
            ms => VerifyPreview(processId, session, ms, token));
        return capture.Video(windowId, clip.DurationMs, fps, maxDimension, crop, timeline, token).GetAwaiter().GetResult();
    }, ct, TimeSpan.FromMinutes(16));
}
