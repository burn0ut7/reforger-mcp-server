using System.Security.Cryptography;

namespace ReforgerMcp;

internal static partial class NativeWorkbench
{
    // Exact binary profiles. Limited marks the staged 1.9 port; its unported
    // capabilities reject dispatch instead of using the complete legacy profile.
    internal sealed record MaintenanceProfile(bool Limited, string Hash, int Application, int ApplicationVtable,
        int Busy, int AuthorizationSetter, int AuthorizationHandler, int AuthorizationVtable,
        int LeakLatch, int[] LeakCode, int ProjectOwner, int[] ProjectCode, int ResolvePath, int ReleaseString,
        int Reload, int EditorGetter, int EditorName, int EditorVtable, int PlayAction, int PlayCore,
        int SettingsVtable, int EnabledField, int PortField, int Allocate, int NetStart, int NetStop, int SaveSettings, int SerializeSettings,
        int[] SettingsAccessors, int OpenEditor, int OpenResource, int DirtyMask, int ResourceNameConstructor, int ResourceNameDestroy, int ResourceNamePool, int FileSystemOwner)
    {
        internal bool HasModernEditor => Hash == V19042.Hash || Hash == V19047.Hash;
        internal EditorProfile Editor => Hash == V19047.Hash ? EditorProfile.V19047 :
            Hash == V19042.Hash ? EditorProfile.V19042 : !Limited ? EditorProfile.Legacy :
            throw new InvalidOperationException("No editor profile for this binary.");
        internal PickerProfile Picker => Hash == V19047.Hash ? PickerProfile.V19047 :
            Hash == V19042.Hash ? PickerProfile.V19042 : PickerProfile.Current;
        internal ChoicesProfile Choices => Hash == V19047.Hash ? ChoicesProfile.V19047 :
            Hash == V19042.Hash ? ChoicesProfile.V19042 : !Limited ? ChoicesProfile.Legacy :
            throw new InvalidOperationException("No dynamic choices profile for this binary.");
        internal int ReloadBlockedOffset => Limited ? 0x1656 : 0x164e;
        internal ArrayAddProfile Arrays => Hash == V19047.Hash ? ArrayAddProfile.V19047 :
            Hash == V19042.Hash ? ArrayAddProfile.V19042 : Limited ? ArrayAddProfile.Current : ArrayAddProfile.Legacy;
        internal MultiplayerProfile Multiplayer => Hash == V19047.Hash ? MultiplayerProfile.V19047 :
            Hash == V19042.Hash ? MultiplayerProfile.V19042 : Limited ? MultiplayerProfile.Current : MultiplayerProfile.Legacy;
        // Array add additionally uses this exact binary's validated RTTI/owner profile.
        internal bool SupportsUi(string action) => !Limited || action is
            "close" or "invoke" or "menu" or "toggle" or "set_text" or "finish_edit" or
            "select" or "activate" or "expand" or "collapse" or "open_choices" or "choose" or "add_item";
        internal static readonly MaintenanceProfile Legacy = new(false,
            "7dd36ca1f662b0c13669a4f2f7f10e3c461c2906b021e742272d64b3ab7e9798",
            0x3db6598, 0x2b922c8, 0x3db65e5, 0x298d00, 0x2980f0, 0x2bac1c8,
            0x3edf9f0, [0x1a6a881, 0x1a6a8a1, 0x1a6a8bc], 0x1ea3f00,
            [0x1ea3f00, 0x1ea3e70, 0x2061610, 0x2060e60, 0x2060c80, 0x2060d70, 0x1e90630, 0x3a9a10], 0, 0,
            0x222c70, 0x20ea70, 0x2ba4318, 0x2ba8d78, 0x27f050, 0x27f070,
            0x3221a60, 0x3b0dbb0, 0x3b0dbb4, 0x1e32460, 0x22a320, 0x22a710, 0x22c230, 0x22c310,
            [0x57d160, 0x57d1a0], 0x20fec0, 0x2832b0, 0x1a7a900, 0x1e35d50, 0x269dc0, 0x3c7c260, 0x1e90630);
        internal static readonly MaintenanceProfile Current = new(true,
            "456a3e4e3b55f47d89c09e4364df78d9a0b1f7348bdc2354cce3b34e1db70b28",
            0x3e881e8, 0x2c1c2f8, 0x3e88235, 0x2d0420, 0x2cf810, 0x2c3ac08,
            0x3fb2360, [0x1aaa691, 0x1aaa6a7, 0x1aaa6cc], 0x1f07120,
            [0x1f07120, 0x1f07090, 0x20d19c0, 0x20d11e0, 0x20d1060, 0x20d1120,
             0x2019c0, 0x201910, 0x1efd690, 0x1e95e70], 0x2019c0, 0x1e95e70,
            0x22ca80, 0x219cf0, 0x2c2f5c0, 0x2c34418, 0x28a2d0, 0x28a3b0,
            0x32b7828, 0x3bd65c0, 0x3bd65c4, 0x1e953c0, 0x2343e0, 0x234920, 0x236440, 0x236520,
            [0x5956b0, 0x5956f0], 0x21af40, 0x28e660, 0x1aba050, 0x1e98cb0, 0x273f70, 0x3d45a90, 0x1efd690);
        internal static readonly MaintenanceProfile V19042 = new(true,
            "a81dd4ca52ebbca584d56fe4968c4a12f2f80f2ac7a0c0a176b68ea23294c9b6",
            0x3e8f4a8, 0x2c222f8, 0x3e8f4f5, 0x2d05c0, 0x2cf9b0, 0x2c40c08,
            0x3fb9660, [0x1ab09d1, 0x1ab09e7, 0x1ab0a0c], 0x1f0d600,
            [0x1f0d600, 0x1f0d570, 0x20d8130, 0x20d7950, 0x20d77d0, 0x20d7890,
             0x201b60, 0x201ab0, 0x1f03b70, 0x1e9c350], 0x201b60, 0x1e9c350,
            0x22cc20, 0x219e90, 0x2c355c0, 0x2c3a418, 0x28a470, 0x28a550,
            0x32bdda8, 0x3bdd5c0, 0x3bdd5c4, 0x1e9b8a0, 0x234580, 0x234ac0, 0x2365e0, 0x2366c0,
            [0x595780, 0x5957c0], 0x21b0e0, 0x28e800, 0x1ac0390, 0x1e9f190, 0x274110, 0x3d4cad0, 0x1f03b70);
        internal static readonly MaintenanceProfile V19047 = new(true,
            "2e2922dc8f27eeb26f1c02c27ee0670a7b336b85bde6b4708ad17435adc49b5d",
            0x3e903a8, 0x2c242f8, 0x3e903f5, 0x2d0580, 0x2cf970, 0x2c42c08,
            0x3fba3b0, [0x1ab1b61, 0x1ab1b77, 0x1ab1b9c], 0x1f0ec50,
            [0x1f0ec50, 0x1f0ebc0, 0x20d9790, 0x20d8fb0, 0x20d8e30, 0x20d8ef0,
             0x201b20, 0x201a70, 0x1f051c0, 0x1e9d9a0], 0x201b20, 0x1e9d9a0,
            0x22cbe0, 0x219e50, 0x2c375c0, 0x2c3c418, 0x28a430, 0x28a510,
            0x32bfc38, 0x3bde5c0, 0x3bde5c4, 0x1e9cef0, 0x234540, 0x234a80, 0x2365a0, 0x236680,
            [0x595730, 0x595770], 0x21b0a0, 0x28e7c0, 0x1ac1520, 0x1ea07e0, 0x2740d0, 0x3d4da60, 0x1f051c0);
        internal static MaintenanceProfile FromHash(string hash) =>
            hash.Equals(Legacy.Hash, StringComparison.OrdinalIgnoreCase) ? Legacy :
            hash.Equals(Current.Hash, StringComparison.OrdinalIgnoreCase) ? Current :
            hash.Equals(V19042.Hash, StringComparison.OrdinalIgnoreCase) ? V19042 :
            hash.Equals(V19047.Hash, StringComparison.OrdinalIgnoreCase) ? V19047 :
            throw new InvalidOperationException("Unsupported native Workbench binary; no validated maintenance profile for SHA256 " + hash);
    }

    private static MaintenanceProfile Profile(string path, VerificationScope verification)
    {
        // Hold the same no-write/no-delete lease throughout selection and dispatch.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var profile = MaintenanceProfile.FromHash(Convert.ToHexString(SHA256.HashData(file)));
        verification.Verify(path, profile.Hash);
        return profile;
    }
}


