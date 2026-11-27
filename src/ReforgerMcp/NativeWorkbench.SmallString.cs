namespace ReforgerMcp;

internal static partial class NativeWorkbench
{
    // Copies and releases the filesystem's SmallString<281>. Its entire 304-byte
    // object and a one-byte overflow flag must be reserved in caller scratch.
    private static void EmitSmallStringPath(E e, nint image, int source, int destination,
        int release, string tag, string failure, string? emptyFailure = null)
    {
        void I(int value) => e.B(BitConverter.GetBytes(value));
        e.B(0x48, 0x8b, 0x93); I(source); e.B(0x48, 0x85, 0xd2); e.J(0x84, emptyFailure ?? failure);
        e.B(0x8b, 0x4a, 0xf8, 0x81, 0xf9); I(240); e.J(0x87, tag + "Overflow");
        e.B(0x45, 0x31, 0xc9);
        e.Label(tag + "Copy"); e.B(0x44, 0x39, 0xc9); e.J(0x84, tag + "Terminate");
        e.B(0x42, 0x8a, 0x04, 0x0a, 0x42, 0x88, 0x84, 0x0b); I(destination);
        e.B(0x41, 0xff, 0xc1); e.J(0x84, tag + "Copy", true);
        e.Label(tag + "Terminate"); e.B(0x42, 0xc6, 0x84, 0x0b); I(destination); e.B(0);
        e.J(0x84, tag + "Release", true);
        e.Label(tag + "Overflow"); e.B(0xc6, 0x83); I(source + 304); e.B(1);
        e.Label(tag + "Release");
        e.B(0x48, 0x89, 0xd1, 0xf0, 0xff, 0x49, 0xfc); e.J(0x85, tag + "Released");
        e.B(0x48, 0x8d, 0x83); I(source + 20); e.B(0x48, 0x39, 0xc1); e.J(0x84, tag + "Inline");
        e.B(0x48, 0x83, 0xe9, 12, 0x31, 0xd2, 0x48, 0xb8); e.Q(image + release); e.B(0xff, 0xd0);
        e.J(0x84, tag + "Released", true);
        e.Label(tag + "Inline"); e.B(0xc6, 0x83); I(source + 301); e.B(0);
        e.Label(tag + "Released"); e.B(0x48, 0xc7, 0x83); I(source); I(0);
        e.B(0x80, 0xbb); I(source + 304); e.B(0); e.J(0x85, failure);
    }
}
