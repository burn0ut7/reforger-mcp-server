using System.Diagnostics;
using System.Numerics;
using System.Text.Json;

namespace ReforgerMcp;

internal readonly record struct CameraPose(Vector3 Position, Vector3 Direction)
{
    // JsonApiStruct leaves registered float fields at zero for integer JSON tokens.
    // Keep the round-trip representation for fractions and force a decimal point for whole values.
    internal static JsonElement WireFloat(float value) => float.IsInteger(value)
        ? JsonElement.Parse(FormattableString.Invariant($"{value:F1}"))
        : JsonSerializer.SerializeToElement(value);

    internal static Vector3 Read(float[] values, string name)
    {
        if (values.Length != 3 || values.Any(v => !float.IsFinite(v) || Math.Abs(v) > 10_000_000))
            throw new ArgumentException($"{name} must be three finite coordinates [x,y,z] within ±10000000.");
        return new(values);
    }

    internal CameraPose Resolve(float[]? position, float[]? lookAt, float[]? direction)
    {
        if (direction != null && lookAt != null)
            throw new ArgumentException("Supply lookAt or direction, not both.");
        var eye = position == null ? Position : Read(position, nameof(position));
        var forward = lookAt != null ? Read(lookAt, nameof(lookAt)) - eye :
            direction != null ? Read(direction, nameof(direction)) : Direction;
        if (forward.LengthSquared() < 1e-12f)
            throw new ArgumentException("lookAt must differ from the camera position and direction must be nonzero.");
        return new(eye, Vector3.Normalize(forward));
    }

    internal bool Matches(CameraPose other) =>
        Vector3.Distance(Position, other.Position) <= 0.02f && Vector3.Distance(Direction, other.Direction) <= 0.001f;
}

public sealed partial class WorkbenchSession
{
    internal Task<object> Camera(int processId, float[]? position, float[]? lookAt, float[]? direction, CancellationToken ct) => Run(token =>
    {
        var port = configuration.Workbench?.RuntimePort ?? throw new InvalidOperationException("Configure workbench.runtimePort and install the profile adapter.");
        using var process = SelectProcess();
        if (process.Id != processId) throw new InvalidOperationException("Workbench process changed.");

        JsonElement Exchange(string world = "", CameraPose? target = null)
        {
            token.ThrowIfCancellationRequested();
            RuntimeNet.VerifyListener(port, processId);
            var receipt = Guid.NewGuid().ToString("N");
            var pose = target.GetValueOrDefault();
            var result = RuntimeNet.Call(port, new
            {
                APIFunc = "RST_EditorCamera", token = receipt, build = RuntimeAdapter.Build,
                world, move = target.HasValue,
                px = CameraPose.WireFloat(pose.Position.X), py = CameraPose.WireFloat(pose.Position.Y), pz = CameraPose.WireFloat(pose.Position.Z),
                dx = CameraPose.WireFloat(pose.Direction.X), dy = CameraPose.WireFloat(pose.Direction.Y), dz = CameraPose.WireFloat(pose.Direction.Z)
            });
            if (!result.TryGetProperty("adapterBuild", out var build) || build.GetString() != RuntimeAdapter.Build ||
                !result.TryGetProperty("token", out var echo) || echo.GetString() != receipt)
                throw new InvalidOperationException("Camera adapter identity mismatch. Check workbench_runtime_setup.");
            var state = result.GetProperty("state").GetString();
            if (state != (target.HasValue ? "dispatched" : "observed"))
                throw new InvalidOperationException($"World Editor camera unavailable ({state}). Requires edit mode and an open world.");
            return result;
        }

        static CameraPose Pose(JsonElement result)
        {
            float Value(string key) => result.GetProperty(key).GetSingle();
            return new CameraPose(CameraPose.Read([Value("px"), Value("py"), Value("pz")], "position"),
                CameraPose.Read([Value("dx"), Value("dy"), Value("dz")], "direction")).Resolve(null, null, null);
        }

        var first = Exchange();
        var world = first.GetProperty("world").GetString()!;
        var actual = Pose(first);
        var state = "observed";
        if (position != null || lookAt != null || direction != null)
        {
            var desired = actual.Resolve(position, lookAt, direction);
            Exchange(world, desired);
            // SetCamera updates the perspective view on a frame boundary. Only poll reads.
            var elapsed = Stopwatch.StartNew();
            do
            {
                Thread.Sleep(40);
                var result = Exchange();
                if (result.GetProperty("world").GetString() != world)
                    throw new InvalidOperationException("World changed after camera dispatch. Inspect the current view.");
                actual = Pose(result);
                state = desired.Matches(actual) ? "verified" : "view_mismatch";
            } while (state != "verified" && elapsed.ElapsedMilliseconds < 1200);
        }
        return new
        {
            state, processId, world,
            position = new[] { actual.Position.X, actual.Position.Y, actual.Position.Z },
            direction = new[] { actual.Direction.X, actual.Direction.Y, actual.Direction.Z }
        };
    }, ct);
}
