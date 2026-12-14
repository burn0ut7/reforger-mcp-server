using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage.Streams;

namespace ReforgerMcp;

internal readonly record struct VideoRegion(int X, int Y, int Width, int Height, int OutputWidth, int OutputHeight)
{
    internal static VideoRegion Resolve(int width, int height, int[]? crop, int maxDimension)
    {
        if (maxDimension is < 320 or > 1920 || width <= 0 || height <= 0 || (long)width * height > 33_177_600)
            throw new ArgumentException("Use maxDimension 320–1920 and a window up to 33177600 pixels.");
        crop ??= [0, 0, width, height];
        if (crop.Length != 4 || crop[0] < 0 || crop[1] < 0 || crop[2] < 64 || crop[3] < 64 ||
            crop[0] > width - crop[2] || crop[1] > height - crop[3])
            throw new ArgumentException($"crop must be [left,top,width,height] in the {width}×{height} source window (minimum 64×64).");
        var w = crop[2] & ~1;
        var h = crop[3] & ~1;
        var scale = Math.Min(1d, maxDimension / (double)Math.Max(w, h));
        int Even(int value) => (int)Math.Round(value * scale / 2) * 2;
        if (Even(w) < 32 || Even(h) < 32) throw new ArgumentException("Video region is too narrow.");
        return new(crop[0], crop[1], w, h, Even(w), Even(h));
    }

    internal static int[] Times(int durationMs, int fps, bool timeline)
    {
        if (fps is < 1 or > 60 || durationMs < 1 || (!timeline && durationMs is < 250 or > 30000))
            throw new ArgumentException("Use 1–60 fps and a live recording of 250–30000 ms.");
        var count = (int)Math.Ceiling(durationMs * (double)fps / 1000);
        if (count > 1800) throw new ArgumentException("Animation exceeds 1800 frame intervals. Lower fps or split the clip.");
        // Include an explicit terminal frame even when the duration falls between video frames.
        var times = Enumerable.Range(0, count).Select(i => Math.Min(durationMs - 1, (int)Math.Round(i * 1000d / fps))).ToList();
        if (timeline) times.Add(durationMs);
        return times.ToArray();
    }
}

internal sealed record VideoTimeline(AnimationClip Clip, Func<int, JsonElement> Seek, Action<int> Verify);
internal sealed record VideoFrame(int Frame, int Ms, long CaptureTicks, bool Held, JsonElement? Poses);

public sealed partial class WindowCapture
{
    internal async Task<object> Video(string windowId, int durationMs, int fps, int maxDimension, int[]? crop,
        VideoTimeline? timeline, CancellationToken ct)
    {
        var times = VideoRegion.Times(durationMs, fps, timeline != null);
        if (!await captureGate.WaitAsync(0, ct)) throw new InvalidOperationException("Window capture is busy.");
        try
        {
            Selection selection;
            lock (gate)
                selection = selections.GetValueOrDefault(windowId) ?? throw new ArgumentException("Unknown windowId. Select from capture_windows.");
            Validate(selection);
            var size = selection.Item.Size;
            var region = VideoRegion.Resolve(size.Width, size.Height, crop, maxDimension);
            var folder = Path.Combine(configuration.DataDirectory, "videos", Guid.NewGuid().ToString("N"));
            var video = Path.Combine(folder, "playback.mp4");
            var metadata = Path.Combine(folder, "frames.json");
            var review = Path.Combine(folder, "review.html");
            RuntimeAdapter.CheckPath(video);
            Directory.CreateDirectory(folder);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(timeline == null ? durationMs / 1000d + 20 : 15 + times.Length * 0.5));
            var token = deadline.Token;
            using var device = CaptureNative.CreateDevice();
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
            using var session = pool.CreateCaptureSession(selection.Item);
            session.IsCursorCaptureEnabled = false;
            byte[] surface = new byte[checked(size.Width * size.Height * 4)];
            IBuffer staging = surface.AsBuffer();
            var frames = new List<VideoFrame>(times.Length);
            var clock = new Stopwatch();
            IBuffer? previous = null;
            long lastTicks = 0;

            IBuffer Sample(int index)
            {
                token.ThrowIfCancellationRequested();
                if (selection.Closed) throw new InvalidOperationException("Window selection invalidated during recording.");
                // Start only when the encoder is ready. Otherwise its setup latency becomes a stale first frame.
                if (index == 0) session.StartCapture();
                var ms = times[index];
                var pose = timeline?.Seek(ms);
                var earliest = timeline != null ? Stopwatch.GetElapsedTime(0).Ticks : 0;
                if (timeline == null && index > 0)
                {
                    var wait = ms - (int)clock.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep(wait);
                }
                var held = false;
                // Drain queued frames. A timeline sample must be newer than the verified engine pose.
                var timer = Stopwatch.StartNew();
                Direct3D11CaptureFrame? latest = null;
                try
                {
                    // When the encoder is behind, hold the preceding frame until the wall clock catches up.
                    // This keeps live recordings at their original speed and reports missed samples explicitly.
                    held = timeline == null && previous != null && clock.Elapsed.TotalMilliseconds - ms >= 1000d / fps;
                    while (latest == null && !held)
                    {
                        token.ThrowIfCancellationRequested();
                        for (int i = 0; i < 3; i++)
                        {
                            var frame = pool.TryGetNextFrame();
                            if (frame == null) break;
                            if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
                            {
                                frame.Dispose();
                                throw new InvalidOperationException("Window resized during video capture.");
                            }
                            if (frame.SystemRelativeTime.Ticks < earliest || frame.SystemRelativeTime.Ticks <= lastTicks)
                            {
                                frame.Dispose();
                                continue;
                            }
                            latest?.Dispose();
                            latest = frame;
                        }
                        if (latest != null) break;
                        if (timeline == null && previous != null)
                        {
                            held = true;
                            break;
                        }
                        if (timer.ElapsedMilliseconds > 3000) throw new TimeoutException("No fresh capture frame. Inspect rendering.");
                        Thread.Sleep(2);
                    }
                    if (latest != null)
                    {
                        lastTicks = latest.SystemRelativeTime.Ticks;
                        if (index == 0) clock.Start();
                        using var bitmap = SoftwareBitmap.CreateCopyFromSurfaceAsync(latest.Surface).AsTask(token).GetAwaiter().GetResult();
                        bitmap.CopyToBuffer(staging);
                        var bytes = GC.AllocateUninitializedArray<byte>(region.Width * region.Height * 4);
                        // Media Foundation interprets uncompressed RGB buffers bottom-up. WGC supplies top-down rows.
                        for (int y = 0; y < region.Height; y++)
                            System.Buffer.BlockCopy(surface, ((region.Y + y) * size.Width + region.X) * 4,
                                bytes, (region.Height - 1 - y) * region.Width * 4, region.Width * 4);
                        previous = bytes.AsBuffer();
                    }
                }
                finally { latest?.Dispose(); }
                timeline?.Verify(ms);
                frames.Add(new(index, ms, lastTicks, held, pose));
                return previous!;
            }

            var temporary = video + ".partial";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (var stream = file.AsRandomAccessStream())
                    await Encode(stream, region, fps, times.Length, Sample, token);
                Validate(selection);
                var bytes = new FileInfo(temporary).Length;
                if (frames.Count != times.Length || bytes < 256) throw new InvalidDataException("Incomplete video recording.");
                var info = new
                {
                    fps, durationMs, encodedDurationMs = Math.Round(frames.Count * 1000d / fps, 3),
                    region, sourceWidth = size.Width, sourceHeight = size.Height, frames,
                    clip = timeline?.Clip.Id, spec = timeline?.Clip.Spec,
                    mode = timeline == null ? "live" : "timeline", processId = selection.ProcessId
                };
                var json = JsonSerializer.Serialize(info, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                using var resource = typeof(WindowCapture).Assembly.GetManifestResourceStream("ReforgerMcp.VideoReview")!;
                using var reader = new StreamReader(resource);
                File.WriteAllText(metadata, json);
                File.WriteAllText(review, reader.ReadToEnd().Replace("__FRAME_MAP__", json, StringComparison.Ordinal));
                File.Move(temporary, video);
                return new { state = "recorded", video, metadata, review, fps, durationMs, info.encodedDurationMs, frameCount = frames.Count,
                    heldFrames = frames.Count(f => f.Held), bytes, width = region.OutputWidth, height = region.OutputHeight,
                    info.mode, info.clip, elapsedMs = clock.ElapsedMilliseconds, audio = false };
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { captureGate.Release(); }
    }

    private static async Task Encode(IRandomAccessStream destination, VideoRegion region, int fps, int count,
        Func<int, IBuffer> sample, CancellationToken token)
    {
        var input = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)region.Width, (uint)region.Height);
        input.FrameRate.Numerator = (uint)fps;
        input.FrameRate.Denominator = 1;
        var source = new MediaStreamSource(new VideoStreamDescriptor(input)) { BufferTime = TimeSpan.Zero };
        source.Starting += (_, args) => args.Request.SetActualStartPosition(TimeSpan.Zero);
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        profile.Audio = null;
        profile.Video.Width = (uint)region.OutputWidth;
        profile.Video.Height = (uint)region.OutputHeight;
        profile.Video.FrameRate.Numerator = (uint)fps;
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.Bitrate = (uint)Math.Clamp(region.OutputWidth * region.OutputHeight * (double)fps * 0.2, 1_500_000, 25_000_000);
        int next = 0;
        Exception? failure = null;
        var gate = new object();
        TimeSpan At(int frame) => TimeSpan.FromTicks(frame * TimeSpan.TicksPerSecond / fps);
        void Supply(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            lock (gate)
            {
                if (failure != null || next >= count) return;
                try
                {
                    var value = MediaStreamSample.CreateFromBuffer(sample(next), At(next));
                    value.Duration = At(next + 1) - At(next);
                    args.Request.Sample = value;
                    next++;
                }
                catch (Exception e) { failure = e; }
            }
        }
        source.SampleRequested += Supply;
        try
        {
            var encoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
            var prepared = await encoder.PrepareMediaStreamSourceTranscodeAsync(source, destination, profile).AsTask(token);
            if (!prepared.CanTranscode) throw new InvalidOperationException("Windows H.264 encoding unavailable: " + prepared.FailureReason);
            await prepared.TranscodeAsync().AsTask(token);
        }
        finally
        {
            source.SampleRequested -= Supply;
            lock (gate)
                if (failure != null) throw new InvalidOperationException("Video frame failed: " + failure.Message, failure);
        }
    }
}
