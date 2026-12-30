using System.Diagnostics;
using System.Text;

namespace ReforgerMcp;

// Keep automatic launches behind other windows. Share the embedded Play click policy for
// cursor confinement and recentering, leaving automatic activation blocked throughout.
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

    // The number of calls redirected now; 0 when an earlier pass already did it, null while Windows still loads the client.
    internal static int? Release(Process process)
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
            nint Target(string name) => (nint)targets.Single(t => t.Name == name).Target;
            var show = Target(Show);
            var installed = Read(show, Behind.Length).SequenceEqual(Behind);
            var previous = show - BehindOffset;
            if (installed)
            {
                // The old policy sent all five calls to the same success stub. It did not
                // save the cursor originals. Only migrate that exact layout, using USER32.
                if (!Read(previous, Stub.Length).SequenceEqual(Stub) ||
                    Blocked.Any(name => Offset(name) == 0 && Target(name) != previous))
                    throw new InvalidOperationException("Unrecognized client focus policy.");
                if (Target("ClipCursor") == previous + Offset("ClipCursor") &&
                    Target("SetCursorPos") == previous + Offset("SetCursorPos")) return 0;
                if (Target("ClipCursor") != previous || Target("SetCursorPos") != previous)
                    throw new InvalidOperationException("Incomplete client cursor policy.");
                show = (nint)BitConverter.ToInt64(Read(show + Behind.Length, 8));
            }
            var clip = Export("ClipCursor");
            var move = Export("SetCursorPos");
            var foreground = Export("GetForegroundWindow");
            var windowPid = Export("GetWindowThreadProcessId");
            var button = Export("GetAsyncKeyState");
            if (!installed && (Target("ClipCursor") != clip || Target("SetCursorPos") != move))
                throw new InvalidOperationException("Unexpected client cursor imports.");
            // Keep the shared latch and counters writable, separate from executable code.
            var code = NativeWorkbench.N.VirtualAllocEx(hp, 0, 8192, 0x3000, 4);
            Check(code != 0);
            var stubs = ClientCode(code, process.Id, show, clip, move, foreground, windowPid, button);
            Check(NativeWorkbench.N.WriteProcessMemory(hp, code, stubs, (nuint)stubs.Length, out var size) && size == (nuint)stubs.Length);
            Check(NativeWorkbench.N.VirtualProtectEx(hp, code, DataOffset, 0x20, out _));
            Check(NativeWorkbench.N.FlushInstructionCache(hp, code, DataOffset));
            foreach (var (name, rva, _) in targets.OrderBy(t => t.Name == Show))
            {
                var slot = module.BaseAddress + rva;
                Check(NativeWorkbench.N.VirtualProtectEx(hp, slot, 8, 4, out var old));
                var written = NativeWorkbench.N.WriteProcessMemory(hp, slot, BitConverter.GetBytes((long)code + Offset(name)), 8, out var writtenBytes) && writtenBytes == 8;
                // Slots share pages and the game may still be starting: leave each page as it was.
                Check(NativeWorkbench.N.VirtualProtectEx(hp, slot, 8, old, out _) && written);
            }
            return targets.Length;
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
