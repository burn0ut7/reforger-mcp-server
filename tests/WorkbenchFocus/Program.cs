using System.Runtime.InteropServices;
using ReforgerMcp;
using Microsoft.Extensions.Logging.Abstractions;

// Optional live check after deployment. Read only the diagnostic client's policy,
// without moving the mouse, changing foreground or installing anything.
if (args is ["--verify-client", var clientId])
{
    using var client = System.Diagnostics.Process.GetProcessById(int.Parse(clientId));
    if (!client.ProcessName.Equals(GameMouse.Executable, StringComparison.OrdinalIgnoreCase) ||
        !GameMouse.Applies(client.ProcessName, MultiplayerProcess.Arguments(client.Handle).Item1))
        throw new InvalidOperationException("Expected a -nofocus diagnostic client.");
    var image = client.MainModule!.BaseAddress;
    byte[] Read(nint address, int size)
    {
        var result = new byte[size];
        if (!NativeWorkbench.N.ReadProcessMemory(client.Handle, address, result, (nuint)size, out var got) || got != (nuint)size)
            throw new Exception("Cannot read diagnostic policy");
        return result;
    }
    var slots = GameMouse.Slots(rva => Read(image + rva, 8))
        .Where(s => s.Name == "SetWindowPos" || GameMouse.Blocked.Contains(s.Name))
        .ToDictionary(s => s.Name, s => (nint)BitConverter.ToInt64(Read(image + s.Rva, 8)));
    nint User(string name) => NativeWorkbench.RemoteExport(client, "user32.dll", name);
    var originals = slots.Keys.ToDictionary(name => name, User);
    byte[] Expected(nint code) => GameMouse.ClientCode(code, client.Id, User("SetWindowPos"), User("ClipCursor"),
        User("SetCursorPos"), User("GetForegroundWindow"), User("GetWindowThreadProcessId"), User("GetAsyncKeyState"));
    if (slots.Count != 6) throw new Exception("Missing client imports.");
    var state = GameMouse.Identify(slots, originals, Read, Expected);
    Console.WriteLine($"Client {client.Id}: {state}, {slots.Count(s => s.Value == originals[s.Key])}/6 native mouse and focus calls.");
    return;
}

var data = Marshal.AllocHGlobal(4096);
Marshal.Copy(new byte[4096], 0, data, 4096);
var code = Win.VirtualAlloc(0, 8192, 0x3000, 0x40);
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
var pressed = 0;
One button = key => key == pressed ? 0x8000 : 0;
var count = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); count++; Console.WriteLine("PASS " + name); }
T Stub<T>(int index, Delegate original, params Delegate[] window) where T : Delegate
{
    var bytes = NativeWorkbench.FocusStub(index, Marshal.GetFunctionPointerForDelegate(original), data,
        Marshal.GetFunctionPointerForDelegate(foreground), Marshal.GetFunctionPointerForDelegate(pid), 100, null,
        window.Length == 0 ? null : [.. window.Select(Marshal.GetFunctionPointerForDelegate)], Marshal.GetFunctionPointerForDelegate(button));
    Marshal.Copy(bytes, 0, code, bytes.Length);
    if (!Win.FlushInstructionCache(Win.GetCurrentProcess(), code, (nuint)bytes.Length)) throw new Exception("Flush failed");
    calls = 0;
    return Marshal.GetDelegateForFunctionPointer<T>(code);
}
try
{
    {
        nint Address(Delegate d) => Marshal.GetFunctionPointerForDelegate(d);
        var client = GameMouse.ClientCode(code, 100, Address(seven), Address(one), Address(two),
            Address(foreground), Address(pid), Address(button));
        var originals = GameMouse.Blocked.Append("SetWindowPos").ToDictionary(name => name,
            name => name == "SetWindowPos" ? Address(seven) : name == "SetCursorPos" ? Address(two) : Address(one));
        var targets = originals.Keys.ToDictionary(name => name, name => code + GameMouse.Offset(name));
        var layout = client;
        GameMouse.Policy Identify() => GameMouse.Identify(targets, originals,
            (address, size) => layout.AsSpan((int)(address - code), size).ToArray(), _ => client);
        Check(Identify() == GameMouse.Policy.Startup, "verified client startup policy");
        foreach (var name in GameMouse.Blocked) targets[name] = code;
        Check(Identify() == GameMouse.Policy.Legacy, "six-import legacy client recognized");
        targets["SetWindowPos"] = originals["SetWindowPos"];
        layout = new byte[4096];
        Array.Copy(client, layout, 6);
        Check(Identify() == GameMouse.Policy.Legacy, "five-import legacy client recognized");
        layout[14] = 1;
        try { Identify(); throw new Exception("unknown policy accepted"); }
        catch (InvalidOperationException) { Check(true, "unrelated mouse handling untouched"); }
        targets = new(originals);
        Check(Identify() == GameMouse.Policy.Native, "native client after handoff");
        var launch = new GameWindows.ClientLaunch();
        Check(!launch.Selected(true, false), "initial automatic foreground is not a handoff");
        Check(!launch.Selected(false, true) && launch.Selected(true, false), "selecting a background client even in a menu ends startup");
        launch.Complete();
        Check(launch.Manual && !launch.Selected(false, false) && !launch.Selected(true, true), "pause and task switching never rearm startup");
        var second = new GameWindows.ClientLaunch();
        Check(!second.Manual && second.Selected(true, true), "direct click hands off independently");
        Marshal.Copy(client, 0, code, client.Length);
        if (!Win.FlushInstructionCache(Win.GetCurrentProcess(), code, (nuint)client.Length)) throw new Exception("Flush failed");
        T Client<T>(string api) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(code + GameMouse.Offset(api));
        var confine = Client<One>("ClipCursor");
        var center = Client<Two>("SetCursorPos");
        var showClient = Client<Seven>("SetWindowPos");
        Check(showClient(123, 42, 3, 4, 5, 6, 2) == 77 && observed.SequenceEqual(new long[] { 123, 1, 3, 4, 5, 6, 18 }), "client opens behind without activation");
        calls = 0;
        pressed = 1;
        Check(confine(456) == 1 && center(1, 2) == 1 && calls == 0, "background client ignores clicks elsewhere");
        foregroundPid = 100; pressed = 0;
        Check(confine(456) == 1 && center(3, 4) == 1 && calls == 0, "automatic client activation stays free");
        pressed = 1;
        Check(confine(456) == 77 && calls == 1, "click gives client mouse control");
        pressed = 0;
        Check(center(12, 34) == 77 && observed.SequenceEqual(new long[] { 12, 34 }), "client can recenter after button up");
        Check(confine(0) == 77 && center(1, 2) == 1 && calls == 3, "pre-handoff release keeps startup protection");
        pressed = 2;
        Check(center(0, 0) == 77 && confine(456) == 77, "client recenter can initiate manual control");
        foregroundPid = 999;
        Check(confine(456) == 1 && center(0, 0) == 1 && confine(0) == 77 && calls == 6, "client background blocks capture and still permits release");
        pressed = 0;
        // After handoff the actual calls bypass every startup stub, including positioning.
        confine = Marshal.GetDelegateForFunctionPointer<One>(originals["ClipCursor"]);
        center = Marshal.GetDelegateForFunctionPointer<Two>(originals["SetCursorPos"]);
        showClient = Marshal.GetDelegateForFunctionPointer<Seven>(originals["SetWindowPos"]);
        Check(confine(0) == 77 && confine(456) == 77 && center(12, 34) == 77,
            "menu release and resume need no new button press");
        Check(showClient(123, 42, 3, 4, 5, 6, 2) == 77 && observed[1] == 42 && observed[6] == 2,
            "restored client window is not pushed behind others");
    }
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
    Check(clip(456) == 1 && calls == 2, "automatic foreground Play stays free");
    pressed = 1; foregroundPid = 999;
    Check(clip(456) == 1 && calls == 2, "background click cannot arm capture");
    foregroundPid = 100; pressed = 0;
    Check(clip(456) == 1 && calls == 2, "foreground alone cannot arm capture");
    pressed = 1;
    Check(clip(456) == 77 && calls == 3, "left click passes first capture");
    pressed = 0;
    Check(clip(456) == 77 && calls == 4, "capture survives button up");
    Check(clip(0) == 77 && clip(456) == 1 && calls == 5, "release passes and resets manual capture");
    pressed = 2;
    Check(clip(456) == 77 && calls == 6, "right click arms manual capture");
    pressed = 0;
    var manualMove = Stub<Two>(NativeWorkbench.CursorKind + 1, two);
    Check(manualMove(0, 5) == 77 && calls == 1, "manual capture permits recentering");
    foregroundPid = 999;
    Check(manualMove(0, 5) == 1 && calls == 1, "background movement disarms manual capture");
    foregroundPid = 100;
    Check(manualMove(0, 5) == 1 && calls == 1, "automatic foreground movement blocked");
    Marshal.WriteByte(data, 11, 0); foregroundPid = 999;
    var move = Stub<Two>(NativeWorkbench.CursorKind + 1, two);
    Check(move(0, 5) == 1 && calls == 0, "background cursor move blocked, also to x=0");
    foregroundPid = 100;
    Check(move(3, 5) == 77 && calls == 1, "foreground cursor move passed");
    foregroundPid = 999;
    Check(NativeWorkbench.CursorImports.All(item => item.Name != "CreateProcessA"),
        "Workbench leaves dedicated server console creation alone");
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
    GC.KeepAlive(button); GC.KeepAlive(foreground); GC.KeepAlive(pid); GC.KeepAlive(one); GC.KeepAlive(two); GC.KeepAlive(seven); GC.KeepAlive(placement);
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
