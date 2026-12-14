using ReforgerMcp;

internal static class VideoChecks
{
    internal static void Run()
    {
        static void Require(bool ok)
        {
            if (!ok) throw new Exception("Video schedule or region regression");
        }
        static void Reject(Action action)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            throw new Exception("Invalid recording accepted");
        }
        var region = VideoRegion.Resolve(3840, 1705, [660, 200, 2600, 1000], 1920);
        Require(region == new VideoRegion(660, 200, 2600, 1000, 1920, 738));
        Require(VideoRegion.Resolve(641, 481, null, 1280) == new VideoRegion(0, 0, 640, 480, 640, 480));
        Reject(() => VideoRegion.Resolve(640, 480, [0, 0, 0, 100], 640));
        Reject(() => VideoRegion.Resolve(640, 480, [int.MaxValue, 0, 100, 100], 640));
        Reject(() => VideoRegion.Resolve(640, 480, [0, 0, 100, 481], 640));
        Reject(() => VideoRegion.Resolve(640, 480, [-1, 0, 640, 480], 640));
        Reject(() => VideoRegion.Resolve(640, 480, [0, 0, 32], 640));
        Reject(() => VideoRegion.Resolve(640, 480, null, 2000));
        Require(VideoRegion.Times(2980, 30, true) is { Length: 91 } times &&
            times[0] == 0 && times[^2] == 2967 && times[^1] == 2980);
        Require(VideoRegion.Times(3400, 30, false).Length == 102);
        Require(VideoRegion.Times(1, 30, true).SequenceEqual([0, 1]));
        Require(VideoRegion.Times(30000, 60, false).Length == 1800);
        foreach (int fps in new[] { 1, 12, 24, 25, 30, 60 })
        {
            var schedule = VideoRegion.Times(1001, fps, true);
            Require(schedule[0] == 0 && schedule[^1] == 1001 && schedule.Zip(schedule.Skip(1)).All(x => x.Second > x.First));
        }
        Reject(() => VideoRegion.Times(0, 30, true));
        Reject(() => VideoRegion.Times(249, 30, false));
        Reject(() => VideoRegion.Times(30001, 30, false));
        Reject(() => VideoRegion.Times(30001, 60, true));
        Reject(() => VideoRegion.Times(1000, 0, false));
        Reject(() => VideoRegion.Times(1000, 61, true));
        using var stream = typeof(WindowCapture).Assembly.GetManifestResourceStream("ReforgerMcp.VideoReview")!;
        using var reader = new StreamReader(stream);
        var page = reader.ReadToEnd();
        Require(page.Split("__FRAME_MAP__").Length == 2 && page.Contains("playback.mp4") && page.Contains("frames.json"));
        Console.WriteLine("PASS live and timeline video schedules, crop bounds, even scaling and offline review template");
    }
}
