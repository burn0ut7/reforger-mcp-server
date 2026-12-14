namespace ReforgerMcp;

internal static partial class NativeWorkbench
{
    // Editor-specific owners and layouts are separate from the maintenance ABI.
    internal sealed record EditorProfile(bool Modern, int ApiVtable, int ActiveSubsceneField,
        int ResourceNameEquals, int NormalizePath, int WaitForFile, int SaveWorld,
        int HistoryPosition, int StateOwner, int Undo, int Redo, int LayerLocked,
        int SavePrefab, int ComponentCount, int ComponentAt, int ComponentsField,
        int GetName, int FindMember, int FindObjectByName, int ContainerPathResolve,
        int ContainerPathDispose, int ContainerPathGetTail, int ContainerPathAppend,
        int CreateInherited, int ReleaseString)
    {
        internal static readonly EditorProfile Legacy = new(false, 0x2d83608, 100028,
            0x1e36fd0, 0x1f6600, 0x31a780, 0x281310,
            0x1adad20, 0x60ffa0, 0x1a7a760, 0x1a7a680, 0x1a74310,
            0x27a0a0, 0x1e6a060, 0x1e69fe0, 0x3ca125c,
            0x1e370e0, 0x1e39810, 0x1a93450, 0x1ad6860,
            0x273cd0, 0x1ad60d0, 0x1ad7760, 0x1e6ac0, 0x1e32f10);
        internal static readonly EditorProfile V19042 = new(true, 0x2e18328, 100028,
            0x1ea0410, 0x201e60, 0x3417d0, 0x28c7e0,
            0x1b3e460, 0x62d350, 0x1ac01a0, 0x1ac00c0, 0x1ab9fd0,
            0x2857a0, 0x1ed3550, 0x1ed34d0, 0x3d71fac,
            0x1ea0520, 0x1ea2c50, 0x1ad9e60, 0x1b39f50,
            0x27f120, 0x1b397c0, 0x1b3ae50, 0x1eb0c0, 0x1e9c350);
        internal static readonly EditorProfile V19047 = new(true, 0x2e1a318, 100028,
            0x1ea1a60, 0x201e20, 0x341790, 0x28c7a0,
            0x1b3f620, 0x62d310, 0x1ac1330, 0x1ac1250, 0x1abb160,
            0x285760, 0x1ed4ba0, 0x1ed4b20, 0x3d72f3c,
            0x1ea1b70, 0x1ea42a0, 0x1adb020, 0x1b3b110,
            0x27f0e0, 0x1b3a980, 0x1b3c010, 0x1eb080, 0x1e9d9a0);

        internal int Slot(int legacySlot) => !Modern ? legacySlot : legacySlot switch
        {
            0x38 or 0x40 or 0x48 or 0x80 or 0x98 or 0xa0 or 0xa8 or 0xb0 or 0x148 or 0x150 => legacySlot,
            0x1c8 => 0x1d0, 0x1d8 => 0x1e0, 0x238 => 0x240,
            0x318 => 0x320, 0x320 => 0x330, 0x328 => 0x338, 0x478 => 0x498,
            _ => throw new InvalidOperationException("Unreviewed World Editor API slot: " + legacySlot.ToString("x"))
        };
        internal int[] Code => [ResourceNameEquals, NormalizePath, WaitForFile, SaveWorld,
            HistoryPosition, StateOwner, Undo, Redo, LayerLocked, SavePrefab, ComponentCount,
            ComponentAt, GetName, FindMember, FindObjectByName, ContainerPathResolve,
            ContainerPathDispose, ContainerPathGetTail, ContainerPathAppend, CreateInherited, ReleaseString];
    }
}
