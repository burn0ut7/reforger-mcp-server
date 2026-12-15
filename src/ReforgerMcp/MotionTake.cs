using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReforgerMcp;

internal sealed record MotionTake(AnimationClip Clip, float[] Origin, int SourceSamples, int Samples,
    int RequestedFps, int FirstMs, int LastMs, int MaxGapMs, float PositionErrorM, float AngleErrorDeg)
{
    internal const int MaxSamples = 72002;
    internal const int MaxBytes = 16 * 1024 * 1024;

    internal object Save(string root) => new
    {
        animation = Clip.Save(root), origin = Origin, sourceSamples = SourceSamples, samples = Samples,
        retainedKeys = Clip.Spec.Tracks[0].Keys.Length, fromMs = FirstMs, toMs = LastMs, requestedFps = RequestedFps,
        effectiveFps = Math.Round((Samples - 1) * 1000d / (LastMs - FirstMs), 2), maxGapMs = MaxGapMs,
        maxPositionErrorM = PositionErrorM, maxAngleErrorDeg = AngleErrorDeg,
        gapWarning = MaxGapMs > 2200d / RequestedFps,
        impactFrames = Clip.Spec.Tracks[0].Keys.Where(k => k.Drive?.Length == 14).Select(k => k.Ms).ToArray(),
        crew = Clip.Spec.Tracks[0].Crew, vehicle = Clip.Spec.Tracks[0].Vehicle, recordedControls = Clip.Spec.Tracks[0].Keys[0].Drive != null,
        scope = "Pose errors measure key reduction only. Vehicle physics, wheels, RPM, audio and particles are simulated during playback."
    };

    internal static MotionTake Read(string file, string name, string? mesh = null, int fromMs = 0, int? toMs = null,
        float positionTolerance = 0.01f, float angleTolerance = 0.5f, string collision = "both", string? vehicle = null, string? engine = null)
    {
        if (!Path.IsPathFullyQualified(file) || file.StartsWith(@"\\") ||
            !Regex.IsMatch(Path.GetFileName(file), @"\ARST_Motion_[0-9]+_[0-9]+\.txt\z"))
            throw new ArgumentException("Use an absolute local RST_Motion_<time>_<index>.txt path.");
        file = Path.GetFullPath(file);
        RuntimeAdapter.CheckPath(file);
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > MaxBytes) throw new InvalidDataException("Oversized recording.");
        using var reader = new StreamReader(input);
        return Parse(reader, name, mesh, fromMs, toMs, positionTolerance, angleTolerance, collision, vehicle, engine);
    }

    private static int Integer(string s) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;

    private static float Number(string s, float limit)
    {
        if (!float.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var n) || !float.IsFinite(n) || Math.Abs(n) > limit)
            throw new InvalidDataException("Invalid recording coordinate.");
        return n;
    }

    // Pick the closest equivalent Euler triple, including the other side of a pitch pole.
    private static float[] Continuous(float[] prev, float[] r)
    {
        float[] alternative = [r[0] + 180, 180 - r[1], r[2] + 180];
        double Cost(float[] angles)
        {
            double sum = 0;
            for (var i = 0; i < 3; i++)
            {
                angles[i] += 360 * MathF.Round((prev[i] - angles[i]) / 360);
                sum += Math.Pow(angles[i] - prev[i], 2);
            }
            return sum;
        }
        return Cost(r) <= Cost(alternative) ? r : alternative;
    }

    internal static MotionTake Parse(TextReader reader, string name, string? mesh = null, int fromMs = 0,
        int? toMs = null, float positionTolerance = 0.01f, float angleTolerance = 0.5f, string collision = "both", string? vehicle = null, string? engine = null)
    {
        if (fromMs < 0 || toMs <= fromMs || !(positionTolerance >= 0 && positionTolerance <= 10)
            || !(angleTolerance >= 0 && angleTolerance <= 90))
            throw new ArgumentException("Use a positive time range and tolerances of 0-10 metres, 0-90 degrees.");
        var header = reader.ReadLine()?.Split('|');
        if (header is not (["RST1", _, _, _] or ["RST2", _, _, _, _, "car" or "heli"] or ["RST3" or "RST4", _, _, _, _, "car" or "heli", _]) ||
            Integer(header[2]) is < 1 or > 120 || Integer(header[3]) is < 2 or > MaxSamples)
            throw new InvalidDataException("Invalid RST1/RST2/RST3/RST4 header.");
        bool telemetry = header.Length >= 6;
        int intervals = header.Length == 7 ? Integer(header[6]) : 0;
        if (intervals is < 0 or > 128) throw new InvalidDataException("Invalid seat interval count.");
        if (telemetry && !AnimationClip.ResourcePath(header[4], "et")) throw new InvalidDataException("Invalid vehicle prefab.");
        if (telemetry && mesh == null) vehicle ??= header[4];
        if (vehicle != null && mesh != null) throw new ArgumentException("Choose either vehicle or mesh.");
        if (vehicle == null)
        {
            mesh ??= header[1];
            if (mesh is "-" or "") throw new ArgumentException("No root mesh. Supply a GUID-qualified .xob or vehicle .et for playback.");
        }
        int count = Integer(header[3]), prev = -1, first = -1, gap = 0;
        var frames = new List<AnimationKey>();
        float[]? origin = null;
        for (int i = 0; i < count; i++)
        {
            var a = reader.ReadLine()?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (a == null || (header[0] == "RST4" ? a.Length is not (17 or 22) : a.Length != (telemetry ? 16 : 8))) throw new InvalidDataException($"Incomplete sample {i}.");
            int ms = Integer(a[0]);
            if ((i == 0 && ms != 0) || ms <= prev || ms > 660000)
                throw new InvalidDataException("Samples must increase strictly from zero.");
            prev = ms;
            float[] Vector(int k, float limit) => [Number(a[k], limit), Number(a[k + 1], limit), Number(a[k + 2], limit)];
            var p = Vector(1, 1_000_000);
            var r = Vector(4, 360);
            var scale = Number(a[7], 1000);
            if (scale < 0.001f) throw new InvalidDataException("Invalid scale.");
            int[]? drive = null;
            if (telemetry)
            {
                int[] values = new int[a.Length - 8];
                for (int j = 0; j < values.Length; j++)
                    if (!int.TryParse(a[8 + j], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out values[j]))
                        throw new InvalidDataException($"Invalid control at {ms} ms.");
                if (!AnimationClip.ValidDrive(values)) throw new InvalidDataException($"Control out of range at {ms} ms.");
                if (vehicle != null) drive = values;
            }
            if (ms < fromMs || ms > toMs) continue;
            if (origin == null)
            {
                origin = (float[])p.Clone();
                first = ms;
            }
            else
            {
                gap = Math.Max(gap, ms - first - frames[^1].Ms);
                r = Continuous(frames[^1].R!, r);
            }
            for (int j = 0; j < 3; j++) p[j] -= origin[j];
            frames.Add(new(ms - first, p, r, scale, Drive: drive));
        }
        AnimationRider[]? crew = null;
        if (intervals > 0)
        {
            var all = new AnimationRider[intervals];
            for (int i = 0; i < intervals; i++)
            {
                var s = reader.ReadLine()?.Split('|');
                if (s is not ["S", _, _, _, _, _] || (s[4] != "-1" && Integer(s[4]) < 0))
                    throw new InvalidDataException($"Malformed seat interval {i}.");
                all[i] = new(s[1], s[5], Integer(s[2]), Integer(s[3]), Integer(s[4]));
            }
            AnimationClip.ValidateCrew(all, prev);
            if (vehicle != null && frames.Count > 0)
            {
                int last = first + frames[^1].Ms;
                crew = all.Where(r => r.FromMs <= last && (r.UntilMs < 0 || r.UntilMs > first))
                    .Select(r => r with { FromMs = Math.Max(0, r.FromMs - first),
                        UntilMs = r.UntilMs < 0 || r.UntilMs > last ? -1 : r.UntilMs - first }).ToArray();
                if (crew.Length == 0) crew = null;
            }
        }
        if (reader.ReadLine() != null || frames.Count < 2)
            throw new InvalidDataException("Unexpected trailing data or fewer than two selected samples.");

        // Split at the worst violation using the same time-parametrized linear YPR interpolation as TimelineKit.
        var keep = new SortedSet<int> { 0, frames.Count - 1 };
        var pending = new Stack<(int, int)>();
        pending.Push((0, frames.Count - 1));
        float posError = 0, angleError = 0;
        const string capacity = "Trim with fromMs/toMs or increase tolerances. The raw take is unchanged.";
        while (pending.TryPop(out var segment))
        {
            var (left, right) = segment;
            var a = frames[left];
            var b = frames[right];
            int split = -1;
            float worst = 1, maxP = 0, maxR = 0;
            for (int i = left + 1; i < right; i++)
            {
                var k = frames[i];
                float t = (float)(k.Ms - a.Ms) / (b.Ms - a.Ms);
                float distance2 = 0, angle = 0;
                for (int j = 0; j < 3; j++)
                {
                    float offset = k.P[j] - float.Lerp(a.P[j], b.P[j], t);
                    distance2 += offset * offset;
                    angle += Math.Abs(k.R![j] - float.Lerp(a.R![j], b.R![j], t));
                }
                float distance = MathF.Sqrt(distance2);
                maxP = Math.Max(maxP, distance);
                maxR = Math.Max(maxR, angle);
                float score = Math.Max(distance / Math.Max(positionTolerance, 1e-10f),
                    Math.Max(angle / Math.Max(angleTolerance, 1e-10f), Math.Abs(k.Scale - float.Lerp(a.Scale, b.Scale, t)) / 0.0001f));
                if (k.Drive is { } d)
                {
                    // Preserve discrete transitions at the recorded frame. Bound drift on analog inputs.
                    int[] start = a.Drive!, end = b.Drive!;
                    if (d.Length == 14 || d[0] != start[0] || d[5] != start[5] || d[7] != start[7])
                        score = float.PositiveInfinity;
                    for (int channel = 1; channel <= 6; channel++)
                    {
                        if (channel == 5) continue;
                        float residual = Math.Abs(d[channel] - float.Lerp(start[channel], end[channel], t));
                        score = Math.Max(score, residual / (channel == 1 ? 200f : 8f));
                    }
                }
                if (positionTolerance == 0 || angleTolerance == 0) score = float.PositiveInfinity;
                if (score > worst) (worst, split) = (score, i);
            }
            if (split < 0)
            {
                posError = Math.Max(posError, maxP);
                angleError = Math.Max(angleError, maxR);
                continue;
            }
            if (keep.Count >= 512) throw new ArgumentException("More than 512 keys. " + capacity);
            keep.Add(split);
            pending.Push((left, split));
            pending.Push((split, right));
        }
        var spec = new AnimationSpec(name, [new AnimationTrack("Recorded", keep.Select(i => frames[i]).ToArray(), mesh, Vehicle: vehicle, Engine: engine, Crew: crew)], Collision: collision);
        AnimationClip clip;
        try { clip = AnimationClip.Compile(JsonSerializer.Serialize(spec, JsonSerializerOptions.Web)); }
        catch (ArgumentException e) { throw new ArgumentException(e.Message + " " + capacity, e); }
        return new(clip, origin!, count, frames.Count, Integer(header[2]), first, first + clip.DurationMs, gap, posError, angleError);
    }
}
