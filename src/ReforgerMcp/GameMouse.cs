using System.Diagnostics;
using System.Text;

namespace ReforgerMcp;

// Protect only automatic launch. Restore all native imports on selection, including
// activation and window placement. The game then owns pause, resume and Alt+Tab.
// Only the diagnostic client that was started as a background test (-nofocus), which runs without BattlEye. The normal
// game is never opened, read or changed.
internal static class GameMouse
{
    internal const string Executable = "ArmaReforgerSteamDiag";
    internal static readonly string[] Blocked = ["ClipCursor", "SetCursorPos", "SetForegroundWindow", "SetActiveWindow", "BringWindowToTop"];
    // mov eax,1 / ret: the call reports success.
    private static readonly byte[] Stub = [0xb8, 1, 0, 0, 0, 0xc3];

    internal static bool Applies(string processName, string[] arguments) =>
        processName.Equals(Executable, StringComparison.OrdinalIgnoreCase) && arguments.Contains("-nofocus", StringComparer.OrdinalIgnoreCase);

    // Same arguments, but hWndInsertAfter = HWND_BOTTOM and SWP_NOACTIVATE added, then on to the original.
    internal static readonly byte[] Behind = [0xba, 1, 0, 0, 0, 0x83, 0x4c, 0x24, 0x38, 0x10, 0xff, 0x25, 0, 0, 0, 0];
    private const string Show = "SetWindowPos";
    private const int BehindOffset = 64;

    private const int DataOffset = 4096;
    internal static int Offset(string name) => name switch
    {
        "ClipCursor" => NativeWorkbench.FocusStride,
        "SetCursorPos" => 2 * NativeWorkbench.FocusStride,
        Show => BehindOffset,
        _ => 0
    };

    internal static byte[] ClientCode(nint code, int pid, nint show, nint clip, nint move,
        nint foreground, nint windowPid, nint button)
    {
        var bytes = new byte[DataOffset + 80];
        Stub.CopyTo(bytes, 0);
        Behind.CopyTo(bytes, BehindOffset);
        BitConverter.GetBytes((long)show).CopyTo(bytes, BehindOffset + Behind.Length);
        bytes[DataOffset + 8] = 1; // Enabled
        bytes[DataOffset + 11] = 1; // Require a click
        void Cursor(string name, int counter, nint original) =>
            NativeWorkbench.FocusStub(NativeWorkbench.CursorKind + counter, original, code + DataOffset,
                foreground, windowPid, pid, counter, button: button).CopyTo(bytes, Offset(name));
        Cursor("ClipCursor", 0, clip);
        Cursor("SetCursorPos", 1, move);
        return bytes;
    }

    internal enum Policy { Native, Startup, Legacy }

    // Validate the complete layout before changing any slot. The first version used
    // one success stub for five imports and left SetWindowPos native.
    internal static Policy Identify(IReadOnlyDictionary<string, nint> targets, IReadOnlyDictionary<string, nint> originals,
        Func<nint, int, byte[]> read, Func<nint, byte[]> expected)
    {
        if (targets.All(t => originals[t.Key] == t.Value)) return Policy.Native;
        var code = targets["SetActiveWindow"];
        if (code != originals["SetActiveWindow"] && Blocked.All(name => targets[name] == code) &&
            read(code, Stub.Length).SequenceEqual(Stub))
        {
            if (targets[Show] == originals[Show] && read(code, 4096).AsSpan(Stub.Length).IndexOfAnyExcept((byte)0) < 0)
                return Policy.Legacy;
            if (targets[Show] == code + BehindOffset &&
                read(targets[Show], Behind.Length + 8).SequenceEqual(expected(code).Skip(BehindOffset).Take(Behind.Length + 8)))
                return Policy.Legacy;
        }
        if (targets.All(t => t.Value == code + Offset(t.Key)) &&
            read(code, DataOffset).SequenceEqual(expected(code).Take(DataOffset))) return Policy.Startup;
        throw new InvalidOperationException("Unrecognized client focus policy. No imports changed.");
    }

    // Number of imports changed, or null while Windows is resolving imports.
    internal static int? Update(Process process, bool handoff)
    {
        if (!Applies(process.ProcessName, MultiplayerProcess.Arguments(process.Handle).Item1))
            throw new InvalidOperationException("Expected a background diagnostic client.");
        var module = process.MainModule!;
        var hp = NativeWorkbench.N.OpenProcess(0x438, false, process.Id); // query, VM operation, read, write
        if (hp == 0) throw new System.ComponentModel.Win32Exception();
        try
        {
            byte[] Read(nint address, int size)
            {
                var bytes = new byte[size];
                return NativeWorkbench.N.ReadProcessMemory(hp, address, bytes, (nuint)size, out var got) && got == (nuint)size ? bytes : throw new System.ComponentModel.Win32Exception();
            }
            void Check(bool ok) { if (!ok) throw new System.ComponentModel.Win32Exception(); }
            var slots = Slots(rva => Read(module.BaseAddress + rva, 8)).Where(s => s.Name == Show || Blocked.Contains(s.Name)).ToArray();
            if (slots.Length != Blocked.Length + 1 || slots.Select(s => s.Name).Distinct().Count() != slots.Length) throw new InvalidOperationException("The client does not import the expected mouse functions.");
            var targets = slots.Select(s => (s.Name, s.Rva, Target: BitConverter.ToInt64(Read(module.BaseAddress + s.Rva, 8)))).ToArray();
            // Before Windows has resolved the imports, a slot holds an offset into the file.
            if (targets.Any(t => t.Target < uint.MaxValue)) return null;
            nint Export(string name) => NativeWorkbench.RemoteExport(process, "user32.dll", name);
            var originals = targets.ToDictionary(t => t.Name, t => Export(t.Name));
            byte[] Expected(nint address) => ClientCode(address, process.Id, originals[Show],
                originals["ClipCursor"], originals["SetCursorPos"], Export("GetForegroundWindow"),
                Export("GetWindowThreadProcessId"), Export("GetAsyncKeyState"));
            var policy = Identify(targets.ToDictionary(t => t.Name, t => (nint)t.Target), originals, Read, Expected);
            if (policy == (handoff ? Policy.Native : Policy.Startup)) return 0;
            nint code = 0;
            if (!handoff)
            {
                code = NativeWorkbench.N.VirtualAllocEx(hp, 0, 8192, 0x3000, 4);
                Check(code != 0);
                var stubs = Expected(code);
                Check(NativeWorkbench.N.WriteProcessMemory(hp, code, stubs, (nuint)stubs.Length, out var size) && size == (nuint)stubs.Length);
                Check(NativeWorkbench.N.VirtualProtectEx(hp, code, DataOffset, 0x20, out _));
                Check(NativeWorkbench.N.FlushInstructionCache(hp, code, DataOffset));
            }
            // Keep retired code alive for calls already in flight. Restore each page's
            // protection before moving to the next slot, even if verification fails.
            var changed = 0;
            foreach (var (name, rva, target) in targets.OrderBy(t => t.Name == Show))
            {
                var slot = module.BaseAddress + rva;
                var destination = handoff ? originals[name] : code + Offset(name);
                if (target == destination) continue;
                if (BitConverter.ToInt64(Read(slot, 8)) != target) throw new InvalidOperationException("Client import changed during handoff.");
                Check(NativeWorkbench.N.VirtualProtectEx(hp, slot, 8, 4, out var old));
                try
                {
                    Check(NativeWorkbench.N.WriteProcessMemory(hp, slot, BitConverter.GetBytes((long)destination), 8, out var written) && written == 8);
                    if (BitConverter.ToInt64(Read(slot, 8)) != destination) throw new InvalidOperationException("Client focus update was not retained.");
                    changed++;
                }
                finally { Check(NativeWorkbench.N.VirtualProtectEx(hp, slot, 8, old, out _)); }
            }
            return changed;
        }
        finally { NativeWorkbench.N.CloseHandle(hp); }
    }

    // USER32 import slots of a mapped 64-bit image. read returns 8 bytes at an RVA.
    internal static IEnumerable<(string Name, int Rva)> Slots(Func<int, byte[]> read)
    {
        int Int(int rva) => BitConverter.ToInt32(read(rva));
        string Text(int rva)
        {
            var text = new StringBuilder();
            for (; text.Length < 64; rva += 8)
                foreach (var b in read(rva)) { if (b == 0) return text.ToString(); text.Append((char)b); }
            return text.ToString();
        }
        for (var entry = Int(Int(0x3c) + 24 + 120); Int(entry + 12) != 0; entry += 20)
        {
            if (!Text(Int(entry + 12)).Equals("USER32.dll", StringComparison.OrdinalIgnoreCase)) continue;
            int names = Int(entry), slots = Int(entry + 16);
            for (var i = 0; BitConverter.ToInt64(read(names + i * 8)) is not 0 and var name; i++)
                if (name > 0) yield return (Text((int)name + 2), slots + i * 8);
        }
    }
}
