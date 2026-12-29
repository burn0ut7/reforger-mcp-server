using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ReforgerMcp;

// Sets the switch behind -nothrow in every diagnostic server and client as soon as the process exists. Without it a script
// that fails on every frame opens a dialog on every frame, whoever started the game. With the option alone, a missing
// addon still opened a topmost "Missing Addon" dialog, because the engine checks its addons before it reads options.
// The engine writes each error to the log either way. The normal game is never opened, read or changed.
internal static class EarlyNoThrow
{
    private static readonly string[] Executables = [GameMouse.Executable, "ArmaReforgerServerDiag"];
    private static readonly ConcurrentDictionary<(string Path, DateTime Written), int?> switches = new();

    internal static bool IsGame(string processName) => Executables.Contains(processName, StringComparer.OrdinalIgnoreCase);

    // The place of the switch in this version of the program. Takes 40 ms once, so the server looks it up before a launch.
    internal static int? Locate(string path) => switches.GetOrAdd((path.ToLowerInvariant(), File.GetLastWriteTimeUtc(path)), _ => Find(File.ReadAllBytes(path)));

    internal static bool Set(Process process)
    {
        var path = new StringBuilder(32768); var length = path.Capacity;
        if (!QueryFullProcessImageName(process.Handle, 0, path, ref length)) throw new Win32Exception();
        if (Locate(path.ToString()) is not { } place) return false;
        var info = new nint[6];
        if (NtQueryInformationProcess(process.Handle, 0, info, info.Length * nint.Size, out _) != 0) return false;
        var hp = NativeWorkbench.N.OpenProcess(0x438, false, process.Id); // query, VM operation, read, write
        if (hp == 0) throw new Win32Exception();
        try
        {
            var image = new byte[8]; // PEB.ImageBaseAddress, known before the process runs
            if (!NativeWorkbench.N.ReadProcessMemory(hp, info[1] + 0x10, image, 8, out _)) throw new Win32Exception();
            return NativeWorkbench.N.WriteProcessMemory(hp, (nint)BitConverter.ToInt64(image) + place, [1], 1, out _) ? true : throw new Win32Exception();
        }
        finally { NativeWorkbench.N.CloseHandle(hp); }
    }

    // Startup code: lea rdx,"nothrow" / call FindOption / test / je / mov byte [switch],1. Null unless exactly one such place exists.
    internal static int? Find(ReadOnlySpan<byte> file)
    {
        var header = BitConverter.ToInt32(file[0x3c..]);
        var table = header + 24 + BitConverter.ToUInt16(file[(header + 20)..]);
        var sections = Enumerable.Range(0, BitConverter.ToUInt16(file[(header + 6)..])).Select(i => table + i * 40).ToArray();
        var found = new HashSet<int>();
        var names = new HashSet<int>();
        foreach (var section in sections)
        {
            var body = Section(file, section, out var rva);
            for (int at = 0, next; (next = body[at..].IndexOf("\0nothrow\0"u8)) >= 0; at += next + 1) names.Add(rva + at + next + 1);
        }
        var code = Section(file, sections[0], out var start);
        for (int at = 0, next; (next = code[at..].IndexOf((ReadOnlySpan<byte>)[0x48, 0x8d, 0x15])) >= 0; at += next + 1)
        {
            var lea = at + next;
            if (lea + 64 > code.Length || !names.Contains(start + lea + 7 + BitConverter.ToInt32(code[(lea + 3)..]))) continue;
            var move = code.Slice(lea + 7, 40).IndexOf((ReadOnlySpan<byte>)[0xc6, 0x05]);
            if (move >= 0 && code[lea + 7 + move + 6] == 1) found.Add(start + lea + 7 + move + 7 + BitConverter.ToInt32(code[(lea + 7 + move + 2)..]));
        }
        return found.Count == 1 ? found.Single() : null;

        static ReadOnlySpan<byte> Section(ReadOnlySpan<byte> file, int at, out int rva)
        {
            rva = BitConverter.ToInt32(file[(at + 12)..]);
            return file.Slice(BitConverter.ToInt32(file[(at + 20)..]), BitConverter.ToInt32(file[(at + 16)..]));
        }
    }

    [DllImport("ntdll")] private static extern int NtQueryInformationProcess(nint process, int infoClass, [Out] nint[] buffer, int length, out int returned);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(nint process, int flags, StringBuilder path, ref int length);
}
