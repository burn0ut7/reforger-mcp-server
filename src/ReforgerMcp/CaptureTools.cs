using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

[McpServerToolType]
public sealed class CaptureTools(WindowCapture capture)
{
    [McpServerTool(Name = "capture_windows", ReadOnly = true, OpenWorld = false)]
    [Description("List configured Workbench/game windows; windowId expires after 5 minutes, another listing or server restart. Minimized windows cannot be captured.")]
    public object Windows()
    {
        try { return ToolOutput.Captures(capture.List()); }
        catch (Exception ex) when (ex is not McpException) { throw new McpException(ex.Message); }
    }

    [McpServerTool(Name = "capture_audio", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Save 1-30 seconds of playback from the selected capture_windows process and its descendants to a local stereo WAV. May include received speech. No microphone or desktop capture. Returns path, packet counts and 100 ms RMS and peak levels. Requires Windows build 20348+ x64.")]
    public async Task<object> Audio(string windowId, int seconds = 5, CancellationToken cancellationToken = default)
    {
        try { return await capture.Audio(windowId, seconds, cancellationToken); }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException)) { throw new McpException(ex.Message); }
    }

    [McpServerTool(Name = "capture_screenshot", ReadOnly = true, OpenWorld = false)]
    [Description("PNG of a window. With processId of a Workbench or client, no capture_windows is needed: it shows only the game picture (the viewport of World Editor), or view=window for the whole window with its panels. windowId from capture_windows selects any other window. A dialog is a window of its own; a picture can be older than the last change by a frame.")]
    public async Task<CallToolResult> Screenshot(string? windowId = null,
        [Description("Maximum image width/height, preserving aspect ratio without upscaling; 320-3840.")] int maxDimension = 1600,
        int? processId = null, [Description("game or window")] string? view = null,
        [Description("[left,top,width,height] in window pixels, for detail at full resolution.")] int[]? crop = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await capture.Screenshot(windowId, maxDimension, cancellationToken, processId, view, crop);
            return new CallToolResult
            {
                Content =
                [
                    new TextContentBlock { Text = ToolOutput.Compact(result.Metadata).ToJsonString() },
                    ImageContentBlock.FromBytes(result.Png, "image/png")
                ]
            };
        }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException)) { throw new McpException(ex.Message); }
    }

    [McpServerTool(Name = "capture_sequence", ReadOnly = true, OpenWorld = false)]
    [Description("Capture windowId as ordered PNG frames with native timestamps; cadence may skip frames. One capture at a time; 256 MiB/10-second budget.")]
    public async Task<CallToolResult> Sequence(string windowId,
        [Description("Number of frames, 2-16.")] int frameCount = 8,
        [Description("Maximum image width/height, 320-3840, without upscaling.")] int maxDimension = 1280,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (frameCount is < 2 or > 16) throw new ArgumentException("frameCount must be 2-16.");
            var frames = await capture.Sequence(windowId, maxDimension, frameCount, cancellationToken);
            var result = new CallToolResult { Content = [] };
            foreach (var frame in frames)
            {
                result.Content.Add(new TextContentBlock { Text = JsonSerializer.Serialize(frame.Metadata, Configuration.Json) });
                result.Content.Add(ImageContentBlock.FromBytes(frame.Png, "image/png"));
            }
            return result;
        }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException)) { throw new McpException(ex.Message); }
    }
}
