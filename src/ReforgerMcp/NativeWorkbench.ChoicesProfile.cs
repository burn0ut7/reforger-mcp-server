namespace ReforgerMcp;

internal static partial class NativeWorkbench
{
    internal sealed record ChoicesProfile(int Constructor, int Add, int Clear,
        int ComboVtable, int StringMetaObject, int LineEditImport, int HasFocusImport)
    {
        internal static readonly ChoicesProfile Legacy = new(0x472240, 0x478730, 0x47a630,
            0x2d87408, 0x2d95c90, 0x2b59118, 0x2b58310);
        // StringProperty's add/clear signals retain indices 0/1. The similar
        // adjacent meta-object has clear signal 2 and is a different property type.
        internal static readonly ChoicesProfile V19042 = new(0x4a18a0, 0x4a7cf0, 0x4a9bf0,
            0x2e1c830, 0x2e2b550, 0x2be8038, 0x2be72c0);
        internal static readonly ChoicesProfile V19047 = new(0x4a1850, 0x4a7ca0, 0x4a9ba0,
            0x2e1e820, 0x2e2d540, 0x2bea038, 0x2be92c0);
        internal int[] Code => [Constructor, Add, Clear];
    }
}
