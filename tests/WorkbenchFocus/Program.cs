using System.Runtime.InteropServices;
using ReforgerMcp;
using Microsoft.Extensions.Logging.Abstractions;

var data = Marshal.AllocHGlobal(4096);
Marshal.Copy(new byte[4096], 0, data, 4096);
var code = Win.VirtualAlloc(0, 4096, 0x3000, 0x40);
if (code == 0) throw new Exception("VirtualAlloc failed");
uint foregroundPid = 999;
var calls = 0;
long[] observed = [];
GetForeground foreground = () => (nint)123;
GetPid pid = (nint hwnd, out uint value) => { value = foregroundPid; return 42; };
One one = value => { calls++; observed = [value]; return 77; };
Two two = (a, b) => { calls++; observed = [a, b]; return 77; };
Seven seven = (a, b, c, d, e, f, g) => { calls++; observed = [a, b, c, d, e, f, g]; return 77; };
Two placement = (a, b) => { calls++; observed = [a, Marshal.ReadInt32(b, 8), Marshal.ReadInt32(b, 40)]; return 77; };
var count = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); count++; Console.WriteLine("PASS " + name); }
T Stub<T>(int index, Delegate original, params Delegate[] window) where T : Delegate
{
    var bytes = NativeWorkbench.FocusStub(index, Marshal.GetFunctionPointerForDelegate(original), data,
        Marshal.GetFunctionPointerForDelegate(foreground), Marshal.GetFunctionPointerForDelegate(pid), 100, null,
        window.Length == 0 ? null : [.. window.Select(Marshal.GetFunctionPointerForDelegate)]);
    Marshal.Copy(bytes, 0, code, bytes.Length);
    if (!Win.FlushInstructionCache(Win.GetCurrentProcess(), code, (nuint)bytes.Length)) throw new Exception("Flush failed");
    calls = 0;
    return Marshal.GetDelegateForFunctionPointer<T>(code);
}
try
{
    for (var i = 0; i < 4; i++)
    {
        var hook = Stub<One>(i, one);
        Marshal.WriteByte(data, 8, 1); foregroundPid = 999;
        Check(hook(456) == (i == 3 ? 1 : 0) && calls == 0, "background activation blocked " + i);
        Check(Marshal.ReadInt64(data, 16 + i * 8) == 1, "counter " + i);
        foregroundPid = 100;
        Check(hook(456) == 77 && calls == 1 && observed[0] == 456, "foreground activation passed " + i);
        Marshal.WriteByte(data, 8, 0); foregroundPid = 999;
        Check(hook(789) == 77 && calls == 2 && observed[0] == 789, "disabled activation passed " + i);
    }
    Marshal.WriteByte(data, 8, 1); foregroundPid = 999;
    var clip = Stub<One>(NativeWorkbench.CursorKind, one);
    Check(clip(456) == 1 && calls == 0, "background cursor confinement blocked");
    Check(clip(0) == 77 && calls == 1 && observed[0] == 0, "background cursor release passed");
    foregroundPid = 100;
    Check(clip(456) == 77 && calls == 2 && observed[0] == 456, "foreground cursor confinement passed");
    Marshal.WriteByte(data, 11, 1);
    Check(clip(456) == 1 && clip(0) == 77 && calls == 3, "test editor never confines the cursor, release passes");
    Marshal.WriteByte(data, 11, 0); foregroundPid = 999;
    var move = Stub<Two>(NativeWorkbench.CursorKind + 1, two);
    Check(move(0, 5) == 1 && calls == 0, "background cursor move blocked, also to x=0");
    foregroundPid = 100;
    Check(move(3, 5) == 77 && calls == 1, "foreground cursor move passed");
    foregroundPid = 999;
    // CreateProcessA has ten arguments; the flags are the sixth.
    var process = Stub<Seven>(NativeWorkbench.ServerKind, seven);
    long Flags(string command)
    {
        var line = Marshal.StringToHGlobalAnsi(command);
        try { process(0, line, 0, 0, 1, 4, 5); return observed[1] == line && observed[4] == 1 && observed[6] == 5 ? observed[5] : -1; }
        finally { Marshal.FreeHGlobal(line); }
    }
    Check(Flags("\"C:/Arma Reforger Server/ArmaReforgerServerDiag.exe\" -server") == 0x8000004, "server starts without a console window");
    Check(Flags("C:/Arma Reforger/ArmaReforgerSteamDiag.exe -client") == 4 && Flags("") == 4 && Flags("r") == 4 && Flags("rS") == 4, "other programs start unchanged");
    process(0, 0, 0, 0, 1, 4, 5);
    Check(observed[5] == 4, "missing command line passed");
    // An editor that a chat opened: loading windows stay hidden, other new windows open behind the rest.
    {
        var visible = 0; var title = ""; var type = ""; var style = 0; var width = 0; var narrowest = 136; long[] placed = [];
        One isVisible = _ => visible;
        int Copy(string value, nint buffer, int size)
        {
            var part = value[..Math.Min(value.Length, size - 1)];
            Marshal.Copy((part + "\0").ToCharArray(), 0, buffer, part.Length + 1);
            return part.Length;
        }
        Text text = (_, buffer, size) => Copy(title, buffer, size), className = (_, buffer, size) => Copy(type, buffer, size);
        One metric = index => index == 28 ? narrowest : 0;
        Two windowStyle = (_, index) => (int)index == -16 ? style : 0;
        Two rectangle = (_, r) => { Marshal.Copy(new[] { 100, 100, 100 + width, 300 }, 0, r, 4); return 1; };
        Seven place = (a, b, c, d, e, f, g) => { placed = [a, b, c, d, e, f, g]; return 1; };
        var window = Stub<Two>(6, two, isVisible, text, windowStyle, rectangle, place, className, metric);
        const int caption = 0x16cc0000, borderless = 0x16000000;
        foregroundPid = 999;
        bool Hidden(string name, int s, int w) { (title, style, width, placed, calls) = (name, s, w, [], 0); return window(456, 5) == 0 && calls == 0 && placed.Length == 0; }
        bool Behind(string name, int s, int w) { (title, style, width, placed, calls) = (name, s, w, [], 0); return window(456, 5) == 77 && observed.SequenceEqual(new long[] { 456, 8 }) && placed.SequenceEqual(new long[] { 456, 1, 0, 0, 0, 0, 0x213 }); }
        Marshal.WriteByte(data, 8, 1); Marshal.WriteByte(data, 11, 0); Marshal.WriteByte(data, 12, 0);
        Check(window(456, 5) == 77 && observed.SequenceEqual(new long[] { 456, 8 }) && placed.Length == 0, "the user's own editor shows its windows as before");
        Marshal.WriteByte(data, 11, 1);
        Check(Hidden("Arma Reforger Workbench", borderless, 812), "splash screen hidden");
        Check(Behind("Enfusion Workbench - Sample", caption, 2572), "main window opens behind the others");
        type = "Qt683QWindowPopupSaveBits";
        Check(Behind("Arma Reforger Workbench", borderless, 254), "menu is shown");
        type = "Qt683QWindowToolTipSaveBits";
        Check(Behind("Arma Reforger Workbench", borderless, 254), "tip is shown");
        type = "Qt683QWindowToolSaveBits";
        Check(Hidden("Arma Reforger Workbench", borderless, 254), "notice hidden");
        Check(Hidden("Virtual machine exception", caption, 700), "script exception hidden");
        Check(Behind("Virtualization", caption, 700), "similar title is shown");
        narrowest = 198;
        Check(Hidden("Arma Reforger Workbench", caption, 198) && Behind("Arma Reforger Workbench", caption, 300), "progress companion is found on a scaled display");
        narrowest = 136;
        Check(Hidden("Form", caption, 735) && Hidden("Arma Reforger Workbench", caption, 136), "script reload progress hidden");
        Check(Behind("Formation", caption, 735) && Behind("Arma Reforger Workbench", caption, 500) && Behind("", caption, 500), "other windows are shown");
        foregroundPid = 100;
        Check(Hidden("Form", caption, 735), "script reload progress hidden while the editor is in front");
        (title, placed, calls) = ("Options", [], 0);
        Check(window(456, 5) == 77 && observed.SequenceEqual(new long[] { 456, 5 }) && placed.Length == 0, "windows of an editor in front open normally");
        foregroundPid = 999; visible = 1; (title, placed, calls) = ("Form", [], 0);
        Check(window(456, 5) == 77 && placed.Length == 0, "visible window keeps its place");
        visible = 0; (title, placed, calls) = ("Form", [], 0);
        Check(window(456, 0) == 77 && observed.SequenceEqual(new long[] { 456, 0 }) && placed.Length == 0, "hiding passes");
        Marshal.WriteByte(data, 8, 0);
        Check(window(456, 5) == 77 && observed.SequenceEqual(new long[] { 456, 5 }) && placed.Length == 0, "disabled policy shows everything");
        Marshal.WriteByte(data, 8, 1); Marshal.WriteByte(data, 11, 0); Marshal.WriteByte(data, 12, 0);
        GC.KeepAlive(isVisible); GC.KeepAlive(text); GC.KeepAlive(className); GC.KeepAlive(metric); GC.KeepAlive(windowStyle); GC.KeepAlive(rectangle); GC.KeepAlive(place);
    }
    var show = Stub<Two>(6, two);
    foreach (var command in new[] { 1, 3, 5, 9, 10 })
        Check(show(456, command) == 77 && observed.SequenceEqual(new long[] { 456, 8 }), "preserve size without activation on show " + command);
    foreach (var command in new[] { 2, 6, 11 })
        Check(show(456, command) == 77 && observed[1] == 7, "nonactivating minimize " + command);
    foreach (var command in new[] { 0, 4, 7, 8 })
        Check(show(456, command) == 77 && observed[1] == command, "preserve show " + command);
    var position = Stub<Seven>(7, seven);
    Check(position(1, 2, 3, 4, 5, 6, 0x40) == 77 && observed.SequenceEqual(new long[] { 1, 2, 3, 4, 5, 6, 0x54 }), "position geometry preserved, no activation/z-order");
    foregroundPid = 100;
    Check(position(1, 2, 3, 4, 5, 6, 0x40) == 77 && observed[6] == 0x40, "foreground position unchanged");
    var buffer = Marshal.AllocHGlobal(48);
    try
    {
        Marshal.Copy(new byte[48], 0, buffer, 48);
        Marshal.WriteInt32(buffer, 0, 44); Marshal.WriteInt32(buffer, 8, 3); Marshal.WriteInt32(buffer, 40, 1234);
        foregroundPid = 999;
        var place = Stub<Two>(4, placement);
        Check(place(456, buffer) == 77 && observed.SequenceEqual(new long[] { 456, 8, 1234 }), "placement copied with current-size show and intact rectangle");
        Check(Marshal.ReadInt32(buffer, 8) == 3, "caller placement untouched");
        var flash = Stub<One>(5, one);
        Marshal.WriteInt32(buffer, 16, 2);
        Check(flash(buffer) == 0 && calls == 0, "background flash suppressed");
        foregroundPid = 100;
        Check(flash(buffer) == 0 && calls == 0, "foreground flash suppressed");
        Marshal.WriteInt32(buffer, 16, 0);
        Check(flash(buffer) == 77 && calls == 1, "flash stop passed");
        Marshal.WriteByte(data, 8, 0); Marshal.WriteInt32(buffer, 16, 2);
        Check(flash(buffer) == 77 && calls == 2, "disabled flash passed");
    }
    finally { Marshal.FreeHGlobal(buffer); }
    Console.WriteLine($"Passed {count} native stub checks.");
}
finally
{
    GC.KeepAlive(foreground); GC.KeepAlive(pid); GC.KeepAlive(one); GC.KeepAlive(two); GC.KeepAlive(seven); GC.KeepAlive(placement);
    Win.VirtualFree(code, 0, 0x8000); Marshal.FreeHGlobal(data);
}
var config = new Configuration
{
    DataDirectory = Path.GetTempPath(),
    Workbench = new WorkbenchConfiguration
    {
        Executable = "C:/missing-workbench.exe", ProcessId = int.MaxValue, ProcessStartedUtc = DateTimeOffset.UtcNow
    }
};
using (var monitor = new WorkbenchFocusMonitor(config, new WorkbenchInstances(config), NullLogger<WorkbenchFocusMonitor>.Instance))
{
    await monitor.StartAsync(CancellationToken.None);
    await Task.Delay(1500); // Covers two discovery passes.
    Check(monitor.ExecuteTask is { IsCompleted: false }, "missing pinned process does not stop focus monitor");
    await monitor.StopAsync(CancellationToken.None);
}
[UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate nint GetForeground();
[UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate uint GetPid(nint hwnd, out uint pid);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate nint One(nint a);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate nint Two(nint a, nint b);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int Text(nint window, nint buffer, int size);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate nint Seven(nint a, nint b, int c, int d, int e, int f, uint g);
static class Win
{
    [DllImport("kernel32")] internal static extern nint VirtualAlloc(nint address, nuint size, uint type, uint protection);
    [DllImport("kernel32")] internal static extern bool VirtualFree(nint address, nuint size, uint type);
    [DllImport("kernel32")] internal static extern bool FlushInstructionCache(nint process, nint address, nuint size);
    [DllImport("kernel32")] internal static extern nint GetCurrentProcess();
}
