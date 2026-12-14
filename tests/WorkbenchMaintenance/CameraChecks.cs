using System.Numerics;
using ReforgerMcp;

internal static class CameraChecks
{
    internal static void Run()
    {
        foreach (var value in new[] { 6400f, -2f, 0f, 1f, 165.875f, -0.2492977f, 0.000001f })
        {
            var json = System.Text.Json.JsonSerializer.Serialize(CameraPose.WireFloat(value));
            if (float.IsInteger(value) && !json.EndsWith(".0", StringComparison.Ordinal) ||
                float.Parse(json, System.Globalization.CultureInfo.InvariantCulture) != value)
                throw new Exception("Camera float encoding failed for " + json);
        }
        var start = new CameraPose(new(10, 20, 30), Vector3.UnitZ);
        void Expect(CameraPose actual, CameraPose expected)
        {
            if (!expected.Matches(actual))
                throw new Exception($"Camera: expected {expected}, got {actual}.");
        }
        void Reject(float[]? position = null, float[]? lookAt = null, float[]? direction = null)
        {
            try { start.Resolve(position, lookAt, direction); }
            catch (ArgumentException) { return; }
            throw new Exception("Invalid camera request accepted.");
        }

        Expect(start.Resolve(null, null, null), start);
        Expect(start.Resolve([0, 0, 0], null, null), new(Vector3.Zero, Vector3.UnitZ));
        Expect(start.Resolve(null, [10, 23, 34], null), new(start.Position, new(0, 0.6f, 0.8f)));
        var moved = start.Resolve([1, 2, 3], [0, 2, 3], null);
        Expect(moved, new(new(1, 2, 3), -Vector3.UnitX));
        Expect(moved.Resolve([10, 20, 30], null, [0, 0, 8]), start);
        Reject(position: [1, 2]);
        Reject(position: [1, 2, 3, 4]);
        Reject(lookAt: [10, 20, 30]);
        Reject(position: [1, 2, 3], lookAt: [1, 2, 3]);
        Reject(direction: [0, 0, 0]);
        Reject(lookAt: [1, 2, 3], direction: [1, 2, 3]);
        Reject(position: [float.NaN, 0, 0]);
        Reject(direction: [0, float.PositiveInfinity, 0]);
        if (start.Matches(moved) || start.Matches(new(start.Position, Vector3.UnitY)))
            throw new Exception("Camera readback accepted a different view.");
        Console.WriteLine("PASS camera move, aim, restore, invalid inputs and readback");
    }
}
