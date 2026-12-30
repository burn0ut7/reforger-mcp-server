using System.Diagnostics;
using System.Text;

namespace ReforgerMcp;

internal static partial class NativeWorkbench
{
    // Qt 6.8.3 Windows platform's owning Win32 imports. No system DLL is patched.
    private static readonly (string Name, int Rva)[] FocusImports =
    [
        ("SetForegroundWindow", 0x90e88), ("SetActiveWindow", 0x90e98),
        ("SetFocus", 0x90ec8), ("BringWindowToTop", 0x90ed0),
        ("SetWindowPlacement", 0x90ee0), ("FlashWindowEx", 0x90ef0),
        ("ShowWindow", 0x90f08), ("SetWindowPos", 0x91240)
    ];
    // The embedded game confines the cursor to its viewport when Play starts, even while another program is in front.
    internal static readonly (string Name, int Rva)[] CursorImports = [("ClipCursor", 0x2be9418), ("SetCursorPos", 0x2be9498),
        ("SetForegroundWindow", 0x2be9320), ("SetActiveWindow", 0x2be9330), ("BringWindowToTop", 0x2be9348)];
    private const int ServerStart = 0x2be05b0; // KERNEL32
    // Read-only signature of the retired sixth cursor hook. Never install it.
    private const int LegacyServerKind = 13;
    internal const int CursorKind = 8; // The stubs that follow the eight focus stubs, in the order above.
    private const string PlatformHash = "12577a7c4f2230bbea53f279573d7e3d1a08d631197855481e1e1580f61bb877";
    private const string CursorHash = "a81dd4ca52ebbca584d56fe4968c4a12f2f80f2ac7a0c0a176b68ea23294c9b6";
    private static readonly string[] WindowFunctions = ["IsWindowVisible", "InternalGetWindowText", "GetWindowLongW", "GetWindowRect", "SetWindowPos", "GetClassNameW", "GetSystemMetrics"];
    internal const int FocusStride = 512, FocusAllocation = 8192, ShowWindowIndex = 6, WindowStub = 6144, WindowStubSize = 1024;
    private static readonly byte[] FocusMagic = Encoding.ASCII.GetBytes("RSTFOC01");

    // Import slots are the discovery anchor across MCP restarts. Published code,
    // unwind tables and counters live until Workbench exits, even when disabled.
    internal static object FocusPolicy(Process process, string action, VerificationScope? verified = null, bool resetMouse = false, bool launchingGame = false)
    {
        if (action is not ("ensure" or "status" or "enable" or "disable"))
            throw new ArgumentException("action must be status, enable or disable.");
        using var mutex = new Mutex(false, $"Local\\ReforgerMcp.Focus.{process.Id}.{process.StartTime.ToUniversalTime().Ticks}");
        bool acquired;
        try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new WorkbenchBusyException("Background focus policy is being updated.");
        try
        {
            var focus = FocusPolicyCore(process, action, "qwindows.dll", PlatformHash, FocusImports, 0, verified);
            // Separate, so that an editor with only the focus hooks of an earlier version gets this one too.
            object cursor;
            try { cursor = FocusPolicyCore(process, action, process.MainModule!.ModuleName, CursorHash, CursorImports, CursorKind, verified, resetMouse); }
            catch (Exception ex) when (!launchingGame && ex is not WorkbenchBusyException) { cursor = new { state = "unavailable", reason = ex.Message }; }
            return new { focus.state, focus.processId, focus.suppressedCalls, cursor, focus.scope, focus.limits };
        }
        finally { mutex.ReleaseMutex(); }
    }

    // Reads the files that the policy verifies, so that this does not take time while the editor opens its first window.
    internal static VerificationScope VerifyBeforeLaunch(string executable)
    {
        var verified = new VerificationScope();
        try
        {
            verified.Hash(executable);
            verified.Hash(Path.Combine(Path.GetDirectoryName(executable)!, "platforms", "qwindows.dll"));
            verified.Hash(Path.Combine(Environment.SystemDirectory, "apphelp.dll"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // Reported when the policy is installed.
        return verified;
    }

    // Installs the policy while an editor that was just launched is still loading, before its first window.
    internal static async Task PrepareLaunch(int processId, VerificationScope verified)
    {
        using var files = verified;
        for (var started = Stopwatch.StartNew(); started.Elapsed < TimeSpan.FromSeconds(10);)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                if (process.HasExited) return;
                if (FocusPolicy(process, "ensure", verified) is not null) return;
            }
            catch (ArgumentException) { return; }
            // Not loaded far enough. If it never works, the first editor call reports why.
            catch (Exception ex) when (ex is InvalidOperationException or WorkbenchBusyException or System.ComponentModel.Win32Exception) { }
            await Task.Delay(1);
        }
    }

    internal static nint RemoteExport(Process process, string library, string name)
    {
        var local = N.GetProcAddress(N.GetModuleHandle(library), name); Check(local != 0);
        Check(N.GetModuleHandleEx(6, local, out var holder));
        var path = new StringBuilder(1024); Check(N.GetModuleFileName(holder, path, 1024) != 0);
        var remote = process.Modules.Cast<ProcessModule>().Single(m => string.Equals(m.FileName, path.ToString(), StringComparison.OrdinalIgnoreCase));
        return remote.BaseAddress + (local - holder);
    }

    private static FocusState FocusPolicyCore(Process process, string action, string module, string hash, (string Name, int Rva)[] imports, int kind, VerificationScope? verified = null, bool resetMouse = false)
    {
        using var own = verified is null ? new VerificationScope() : null;
        var verification = verified ?? own!;
        _ = Profile(process.MainModule!.FileName, verification);
        var owner = process.Modules.Cast<ProcessModule>().SingleOrDefault(m => string.Equals(m.ModuleName, module, StringComparison.OrdinalIgnoreCase))
            ?? throw new WorkbenchBusyException("Waiting for the Workbench Windows platform module.");
        verification.Verify(owner.FileName, hash);
        var hp = N.OpenProcess(0x10043a, false, process.Id); Check(hp != 0);
        try
        {
            byte[] Read(nint address, int size)
            {
                var bytes = new byte[size];
                Check(N.ReadProcessMemory(hp, address, bytes, (nuint)size, out var got) && got == (nuint)size);
                return bytes;
            }
            void Write(nint address, byte[] bytes) =>
                Check(N.WriteProcessMemory(hp, address, bytes, (nuint)bytes.Length, out var got) && got == (nuint)bytes.Length);
            nint Export(string library, string name) => RemoteExport(process, library, name);
            var originals = imports.Select(f => Export("user32.dll", f.Name)).ToArray();
            var foreground = Export("user32.dll", "GetForegroundWindow");
            var windowPid = Export("user32.dll", "GetWindowThreadProcessId");
            nint code = 0, data = 0;
            // Window functions for the ShowWindow stub of an editor that a chat opened.
            var window = WindowFunctions.Select(f => Export("user32.dll", f)).ToArray();
            var button = kind == CursorKind ? Export("user32.dll", "GetAsyncKeyState") : 0;
            bool? legacyCursor = null;
            byte[] Current(int i) => FocusStub(i + kind, originals[i], data, foreground, windowPid, process.Id, i, window, button);
            // What the version before the window handling installed; it stays valid until that editor closes.
            byte[] Earlier(int i) => FocusStub(i + kind, originals[i], data, foreground, windowPid, process.Id, i);
            // The longer ShowWindow stub has a place of its own, so the layout of the other stubs is unchanged.
            int Offset(int i) => i + kind == ShowWindowIndex ? WindowStub : i * FocusStride;
            var slots = imports.Select(f => owner.BaseAddress + f.Rva).ToArray();
            var pointers = slots.Select(s => (nint)BitConverter.ToInt64(Read(s, 8))).ToArray();
            for (var i = 0; i < slots.Length; i++)
            {
                if (pointers[i] == originals[i]) continue;
                var header = Read(pointers[i], 64);
                // Windows application compatibility can wrap Qt's ShowWindow import.
                // Preserve the verified shim as the pass-through target, including on reattachment.
                var installed = header.AsSpan(8, 8).SequenceEqual(FocusMagic);
                var original = installed ? (nint)BitConverter.ToInt64(header, 16) : pointers[i];
                if (imports[i].Name == "ShowWindow" && original != originals[i])
                {
                    var shim = process.Modules.Cast<ProcessModule>().SingleOrDefault(m =>
                        string.Equals(m.FileName, Path.Combine(Environment.SystemDirectory, "apphelp.dll"), StringComparison.OrdinalIgnoreCase));
                    string? shimHash = shim == null ? null : (original - shim.BaseAddress) switch
                    {
                        0x2c2a0 => "b838911cb7279ba34a5092d35037223188c452cf282d03a2e70b7242c9516bb2",
                        0x2dd90 => "41b8e3241c7df94f46198523ab21360122217c370b8d421883c3d5cd577368b3",
                        0x2deb0 => "055a5f86aae369ab44d0deebac7cc2104b4ab328718f3c028625bd63984cba32",
                        _ => null
                    };
                    if (shimHash != null)
                    {
                        verification.Verify(shim!.FileName, shimHash);
                        originals[i] = original;
                        if (!installed) continue;
                    }
                }
                if (!header.AsSpan(8, 8).SequenceEqual(FocusMagic))
                    throw new InvalidOperationException("Focus import is owned by another hook or incompatible profile: " + imports[i].Name);
                var earlier = code != 0 && Offset(i) != i * FocusStride && pointers[i] == code + i * FocusStride;
                var candidateCode = pointers[i] - (earlier ? i * FocusStride : Offset(i));
                var candidateData = (nint)BitConverter.ToInt64(header, 24);
                if (code != 0 && (code != candidateCode || data != candidateData))
                    throw new InvalidOperationException("Inconsistent background focus hook ownership.");
                code = candidateCode; data = candidateData;
                var expected = earlier ? Earlier(i) : Current(i);
                var actual = Read(pointers[i], expected.Length);
                if (kind == CursorKind && i < 2)
                {
                    // Existing editors keep their published code until exit. Accept only a complete known pair.
                    legacyCursor ??= actual.SequenceEqual(Earlier(i));
                    if (legacyCursor.Value) expected = Earlier(i);
                }
                if (!actual.SequenceEqual(expected))
                    throw new InvalidOperationException("Background focus hook code changed; no update performed.");
            }
            if (code != 0 && pointers.Where((p, i) => p != code + i * FocusStride && p != code + Offset(i)).Any())
                throw new InvalidOperationException("Background focus installation is partial; restart Workbench after preserving work. No editor operation dispatched.");
            if (kind == CursorKind)
            {
                // Workbenches can outlive MCP upgrades. Restore only the verified old
                // CreateProcessA import. Leave the published code alive for in-flight calls.
                var slot = owner.BaseAddress + ServerStart;
                var target = (nint)BitConverter.ToInt64(Read(slot, 8));
                var original = Export("kernel32.dll", "CreateProcessA");
                if (target != original)
                {
                    if (code == 0 || target != code + 5 * FocusStride ||
                        !Read(target, FocusStride).SequenceEqual(FocusStub(LegacyServerKind, original, data, foreground, windowPid, process.Id, 5)))
                        throw new InvalidOperationException("Unrecognized Workbench server launch import. Cannot guarantee a visible console.");
                    if (action == "status") throw new InvalidOperationException("Old hidden server policy still attached. Enable focus protection to retire it.");
                    Check(N.VirtualProtectEx(hp, slot, 8, 4, out var old));
                    try
                    {
                        Write(slot, BitConverter.GetBytes((long)original));
                        if (BitConverter.ToInt64(Read(slot, 8)) != original)
                            throw new InvalidOperationException("Could not restore visible Workbench server launches.");
                    }
                    finally { Check(N.VirtualProtectEx(hp, slot, 8, old, out _)); }
                }
            }
            if (code == 0 && action == "status")
                return new("not_installed", process.Id);
            byte named = action != "status" && legacyCursor != true && IsNamedInstance(process) ? (byte)1 : (byte)0;
            if (code == 0)
            {
                data = N.VirtualAllocEx(hp, 0, 4096, 0x3000, 4); Check(data != 0);
                code = N.VirtualAllocEx(hp, 0, FocusAllocation, 0x3000, 4); Check(code != 0);
                // Start disabled. Publish all imports atomically one pointer at a time,
                // then enable only after every slot has been read back successfully.
                Write(data, FocusMagic);
                Write(data + 11, [named]);
                var bytes = new byte[FocusAllocation];
                for (var i = 0; i < slots.Length; i++)
                {
                    var stub = Current(i);
                    stub.CopyTo(bytes, Offset(i));
                    // The function table is sorted by address.
                    var entry = 4096 + Enumerable.Range(0, slots.Length).Count(n => Offset(n) < Offset(i)) * 12;
                    BitConverter.GetBytes(Offset(i) + 64).CopyTo(bytes, entry);
                    BitConverter.GetBytes(Offset(i) + stub.Length).CopyTo(bytes, entry + 4);
                    BitConverter.GetBytes(4224).CopyTo(bytes, entry + 8);
                }
                // UNWIND_INFO: sub rsp,0xa8 (UWOP_ALLOC_LARGE, 168 / 8).
                new byte[] { 1, 7, 2, 0, 7, 1, 21, 0 }.CopyTo(bytes, 4224);
                var install = new E();
                install.B(0x48, 0x83, 0xec, 0x28);
                install.B(0x48, 0xb9); install.Q(code + 4096);
                install.B(0xba); install.B(BitConverter.GetBytes(slots.Length));
                install.B(0x49, 0xb8); install.Q(code);
                install.B(0x48, 0xb8); install.Q(Export("kernel32.dll", "RtlAddFunctionTable"));
                install.B(0xff, 0xd0, 0x84, 0xc0); install.J(0x84, "failed");
                for (var i = 0; i < slots.Length; i++)
                {
                    install.B(0x48, 0xb9); install.Q(slots[i]);
                    install.B(0x48, 0xb8); install.Q(originals[i]);
                    install.B(0x48, 0xba); install.Q(code + Offset(i));
                    install.B(0xf0, 0x48, 0x0f, 0xb1, 0x11); // lock cmpxchg [rcx],rdx
                    install.J(0x85, "failed");
                }
                install.B(0xb8, 1, 0, 0, 0); install.J(0x84, "done", true);
                install.Label("failed"); install.B(0x31, 0xc0);
                install.Label("done");
                install.B(0x48, 0xba); install.Q(data);
                install.B(0x88, 0x42, 9, 0x48, 0x83, 0xc4, 0x28, 0xc3);
                install.Done().CopyTo(bytes, 4352);
                Write(code, bytes);
                Check(N.VirtualProtectEx(hp, code, FocusAllocation, 0x20, out _));
                Check(N.FlushInstructionCache(hp, code, FocusAllocation));
                var protections = new List<(nint Slot, uint Protection)>();
                var safeToRestore = true;
                try
                {
                    foreach (var slot in slots)
                    {
                        Check(N.VirtualProtectEx(hp, slot, 8, 4, out var old));
                        protections.Add((slot, old));
                    }
                    var thread = N.CreateRemoteThread(hp, 0, 0, code + 4352, 0, 0, out _); Check(thread != 0);
                    try
                    {
                        safeToRestore = false;
                        if (N.WaitForSingleObject(thread, 5000) != 0)
                            throw new InvalidOperationException("Focus hook installation outcome unknown; memory retained, policy disabled. Inspect before retrying.");
                        safeToRestore = true;
                        Check(N.GetExitCodeThread(thread, out var result));
                        if (result != 1) throw new InvalidOperationException("Focus hook installation failed; memory retained, policy disabled. Restart Workbench after preserving work.");
                    }
                    finally { N.CloseHandle(thread); }
                    for (var i = 0; i < slots.Length; i++)
                        if (BitConverter.ToInt64(Read(slots[i], 8)) != code + Offset(i))
                            throw new InvalidOperationException("Focus hook publication could not be verified; policy remains disabled.");
                }
                finally
                {
                    // Several imports share a page: restore in reverse order.
                    if (safeToRestore)
                        foreach (var (slot, protection) in protections.AsEnumerable().Reverse())
                            Check(N.VirtualProtectEx(hp, slot, 8, protection, out _));
                }
                Write(data + 10, [1]); // All original import page protections restored.
                Write(data + 8, [action == "disable" ? (byte)0 : (byte)1]);
            }
            if (!Read(data, 8).SequenceEqual(FocusMagic)) throw new InvalidOperationException("Background focus control header changed.");
            var control = Read(data, 80);
            if (control[9] != 1 || control[10] != 1) throw new InvalidOperationException("Background focus installation did not complete; policy remains disabled. Restart Workbench after preserving work.");
            if (control[8] > 1) throw new InvalidOperationException("Invalid background focus control state.");
            // Qt uses byte 11 for loading windows. Older cursor hooks use it for unconditional
            // suppression, so clear it there to restore their normal foreground check on reattach.
            if (action != "status")
            {
                if (control[11] != named) Write(data + 11, [control[11] = named]);
                if (kind == CursorKind && (resetMouse || action is "enable" or "disable")) Write(data + 13, [0]);
            }
            if (action is "enable" or "disable")
            {
                control[8] = action == "enable" ? (byte)1 : (byte)0;
                Write(data + 8, [control[8]]);
            }
            var state = control[8] == 0 ? "disabled" : "enabled";
            if (state == "enabled" && kind == CursorKind && control[11] == 1)
                state = legacyCursor == true ? "always" : "click";
            return new(state, process.Id,
                imports.Select((f, i) => (object)new { api = f.Name, count = BitConverter.ToUInt64(control, 16 + i * 8) }).ToArray(),
                kind == CursorKind ? "Embedded Play blocks background mouse capture and movement. In click mode, click in the foreground play view for manual control." :
                "Qt Windows platform in this Workbench process until exit. Background activation/raising and explicit flashing are suppressed; foreground use passes through. Manual switching remains available. disable allows exceptions; enable restores suppression.",
                "Before attachment, separate game clients, native non-Qt dialogs and OS-initiated activation are outside this policy. Background show requests retain the current window size and maximized state.");
        }
        finally { N.CloseHandle(hp); }
    }

    // An editor that a chat opened for itself.
    internal static bool IsNamedInstance(Process process) =>
        MultiplayerProcess.Option(MultiplayerProcess.Arguments(process.Handle).Item1, "profile")?.Contains(WorkbenchInstances.Folder, StringComparison.OrdinalIgnoreCase) == true;

    // Lower case: these are the names in the tool's answer.
    private sealed record FocusState(string state, int processId, object[]? suppressedCalls = null, string? scope = null, string? limits = null);

    internal static byte[] FocusStub(int index, nint original, nint data, nint foreground, nint windowPid, int pid, int? counter = null, nint[]? window = null, nint button = 0)
    {
        var e = new E();
        e.B(0x48, 0x81, 0xec, 0xa8, 0, 0, 0);
        e.B(0x48, 0x89, 0x4c, 0x24, 0x20, 0x48, 0x89, 0x54, 0x24, 0x28,
            0x4c, 0x89, 0x44, 0x24, 0x30, 0x4c, 0x89, 0x4c, 0x24, 0x38);
        e.B(0x48, 0xb8); e.Q(data);
        e.B(0x80, 0x78, 8, 0); e.J(0x84, "pass");
        void Window(int function) { e.B(0x48, 0xb8); e.Q(window![function]); e.B(0xff, 0xd0); }
        void Handle() => e.B(0x48, 0x8b, 0x8c, 0x24, 0x80, 0, 0, 0); // mov rcx,[rsp+80h]
        if (index == ShowWindowIndex && window is not null)
        {
            // An editor that a chat opened never shows its loading windows: the splash screen, the progress form
            // ("Form") with its small companion during a script reload, and its notices. Nor the dialog of a script
            // exception, which GameWindows answers. Titles are read without a message.
            e.B(0x80, 0x78, 11, 0); e.J(0x84, "general");
            foreach (var command in new byte[] { 0, 2, 6, 7, 11 }) { e.B(0x83, 0xfa, command); e.J(0x84, "general"); }
            e.B(0x48, 0x89, 0x8c, 0x24, 0x80, 0, 0, 0);
            Window(0); e.B(0x85, 0xc0); e.J(0x85, "general"); // IsWindowVisible
            Handle(); e.B(0x48, 0x8d, 0x54, 0x24, 0x40, 0x41, 0xb8, 16, 0, 0, 0, 0x48, 0xc7, 0x44, 0x24, 0x40, 0, 0, 0, 0);
            Window(1); // InternalGetWindowText(hwnd, rsp+40h, 16)
            e.B(0x48, 0x8b, 0x44, 0x24, 0x40);
            e.B(0x48, 0xb9); e.B(Encoding.Unicode.GetBytes("Form")); e.B(0x48, 0x39, 0xc8); e.J(0x85, "titled");
            e.B(0x66, 0x83, 0x7c, 0x24, 0x48, 0); e.J(0x84, "hide");
            e.Label("titled");
            e.B(0x48, 0xb9); e.B(Encoding.Unicode.GetBytes("Virt")); e.B(0x48, 0x39, 0xc8); e.J(0x85, "no exception");
            e.B(0x48, 0xb9); e.B(Encoding.Unicode.GetBytes("ual ")); e.B(0x48, 0x39, 0x4c, 0x24, 0x48); e.J(0x84, "hide");
            e.Label("no exception");
            e.B(0x48, 0xb9); e.B(Encoding.Unicode.GetBytes("Arma")); e.B(0x48, 0x39, 0xc8); e.J(0x85, "main");
            Handle(); e.B(0xba, 0xf0, 0xff, 0xff, 0xff); Window(2); // GetWindowLongW(hwnd, GWL_STYLE)
            e.B(0x25, 0, 0, 0xc0, 0, 0x3d, 0, 0, 0xc0, 0); e.J(0x84, "caption");
            // Without a caption: the splash screen before the main window; later a notice, or a menu that must open.
            e.B(0x48, 0xb9); e.Q(data); e.B(0x80, 0x79, 12, 0); e.J(0x84, "hide");
            Handle(); e.B(0x48, 0x8d, 0x54, 0x24, 0x40, 0x41, 0xb8, 24, 0, 0, 0); Window(5); // GetClassNameW(hwnd, rsp+40h, 24)
            e.B(0x83, 0xf8, 23); e.J(0x85, "general"); // "Qt683QWindowToolSaveBits", cut at 23 characters
            e.B(0x48, 0xb9); e.B(Encoding.Unicode.GetBytes("Tool")); e.B(0x48, 0x39, 0x4c, 0x24, 0x58); e.J(0x85, "general");
            e.B(0x48, 0xb9); e.B(Encoding.Unicode.GetBytes("Save")); e.B(0x48, 0x39, 0x4c, 0x24, 0x60); e.J(0x84, "hide");
            e.J(0x84, "general", true);
            e.Label("caption");
            Handle(); e.B(0x48, 0x8d, 0x54, 0x24, 0x60); Window(3); // GetWindowRect(hwnd, rsp+60h)
            e.B(0x8b, 0x44, 0x24, 0x68, 0x2b, 0x44, 0x24, 0x60, 0x89, 0x44, 0x24, 0x40); // width
            // The companion is as narrow as Windows allows, which depends on the display scaling; a message box is wider.
            e.B(0xb9, 28, 0, 0, 0); Window(6); // GetSystemMetrics(SM_CXMIN)
            e.B(0x39, 0x44, 0x24, 0x40); e.J(0x8e, "hide"); // cmp [rsp+40h],eax
            e.J(0x84, "general", true);
            e.Label("hide");
            e.B(0x48, 0xb8); e.Q(data + 16 + (counter ?? index) * 8); e.B(0xf0, 0x48, 0xff, 0x00);
            e.B(0x31, 0xc0, 0x48, 0x81, 0xc4, 0xa8, 0, 0, 0, 0xc3);
            e.Label("main");
            e.B(0x48, 0xb9); e.Q(data); e.B(0xc6, 0x41, 12, 1);
            e.Label("general");
        }
        if (index == LegacyServerKind)
        {
            // Command line in rdx: look for "rSe" of ReforgerServer, one byte at a time so as not to read past its end.
            e.B(0x49, 0x89, 0xd2, 0x4d, 0x85, 0xd2); e.J(0x84, "pass"); // mov r10,rdx / test r10,r10
            e.B(0xeb, 3); // Skip the increment the first time.
            e.Label("next"); e.B(0x49, 0xff, 0xc2);
            e.B(0x41, 0x80, 0x3a, 0); e.J(0x84, "pass");
            e.B(0x41, 0x80, 0x3a, (byte)'r'); e.J(0x85, "next");
            e.B(0x41, 0x80, 0x7a, 1, (byte)'S'); e.J(0x85, "next");
            e.B(0x41, 0x80, 0x7a, 2, (byte)'e'); e.J(0x85, "next");
            e.B(0x48, 0xb8); e.Q(data + 16 + (counter ?? index) * 8); e.B(0xf0, 0x48, 0xff, 0x00);
            // Original stack arg 6: creation flags. CREATE_NO_WINDOW; the server still writes its console.log.
            e.B(0x81, 0x8c, 0x24, 0xd8, 0, 0, 0, 0, 0, 0, 8); e.J(0x84, "pass", true);
        }
        var clickGate = button != 0 && (index == CursorKind || index == CursorKind + 1);
        if (index == CursorKind)
        {
            // A null rectangle ends manual capture and always passes.
            e.B(0x48, 0x85, 0xc9); e.J(0x84, clickGate ? "release" : "pass");
            if (!clickGate) { e.B(0x80, 0x78, 11, 0); e.J(0x85, "block"); } // Legacy layout
        }
        if (index == 5)
        {
            // FLASHW_STOP must still clear an already active flash.
            e.B(0x83, 0x79, 16, 0); e.J(0x84, "pass");
        }
        else
        {
            e.B(0x48, 0xb8); e.Q(foreground); e.B(0xff, 0xd0);
            e.B(0x48, 0x89, 0xc1, 0x48, 0x8d, 0x54, 0x24, 0x40,
                0xc7, 0x44, 0x24, 0x40, 0, 0, 0, 0);
            e.B(0x48, 0xb8); e.Q(windowPid); e.B(0xff, 0xd0);
            e.B(0x81, 0x7c, 0x24, 0x40); e.B(BitConverter.GetBytes(pid));
            if (!clickGate) e.J(0x84, "pass");
            else
            {
                // Both cursor APIs share the manual session in byte 13. Only check mouse
                // buttons for a foreground named editor or diagnostic test client.
                e.J(0x85, "background");
                e.B(0x48, 0xb8); e.Q(data);
                e.B(0x80, 0x78, 11, 0); e.J(0x84, "pass");
                e.B(0x80, 0x78, 13, 0); e.J(0x85, "pass");
                foreach (byte key in new byte[] { 1, 2 }) // VK_LBUTTON, VK_RBUTTON
                {
                    e.B(0xb9, key, 0, 0, 0, 0x48, 0xb8); e.Q(button); e.B(0xff, 0xd0);
                    e.B(0x66, 0x85, 0xc0); e.J(0x88, "manual"); // test ax,ax / js
                }
                e.J(0x84, "block", true);
                e.Label("manual");
                e.B(0x48, 0xb8); e.Q(data); e.B(0xc6, 0x40, 13, 1); e.J(0x84, "pass", true);
                if (index == CursorKind)
                {
                    e.Label("release"); e.B(0xc6, 0x40, 13, 0); e.J(0x84, "pass", true);
                }
                e.Label("background");
                e.B(0x48, 0xb8); e.Q(data); e.B(0xc6, 0x40, 13, 0);
            }
        }
        e.Label("block");
        e.B(0x48, 0xb8); e.Q(data + 16 + (counter ?? index) * 8); e.B(0xf0, 0x48, 0xff, 0x00);
        if (index is 0 or 1 or 2 or 3 or 5 or >= CursorKind)
        {
            e.B(0xb8, (byte)(index is 3 or >= CursorKind ? 1 : 0), 0, 0, 0);
            e.B(0x48, 0x81, 0xc4, 0xa8, 0, 0, 0, 0xc3);
        }
        else if (index == 7)
        {
            // Original stack arg 7: flags. Preserve geometry, prevent activation/raising.
            e.B(0x83, 0x8c, 0x24, 0xe0, 0, 0, 0, 0x14); e.J(0x84, "pass", true);
        }
        else
        {
            e.B(0x8b, 0x54, 0x24, 0x28); // ShowWindow command
            if (index == 4)
            {
                // WINDOWPLACEMENT is 44 bytes on Win64. Copy; never modify caller storage.
                e.B(0x48, 0x8b, 0x54, 0x24, 0x28,
                    0xf3, 0x0f, 0x6f, 0x02, 0xf3, 0x0f, 0x7f, 0x44, 0x24, 0x50,
                    0xf3, 0x0f, 0x6f, 0x42, 16, 0xf3, 0x0f, 0x7f, 0x44, 0x24, 0x60,
                    0x48, 0x8b, 0x42, 32, 0x48, 0x89, 0x44, 0x24, 0x70,
                    0x8b, 0x42, 40, 0x89, 0x44, 0x24, 0x78, 0x8b, 0x52, 8);
            }
            if (index == ShowWindowIndex && window is not null)
            {
                // A new window of such an editor opens behind the others instead of on top.
                e.B(0x48, 0xb8); e.Q(data); e.B(0x80, 0x78, 11, 0); e.J(0x84, "placed"); e.B(0x85, 0xd2); e.J(0x84, "placed"); // hiding
                e.B(0x48, 0x8b, 0x4c, 0x24, 0x20, 0x48, 0x89, 0x8c, 0x24, 0x80, 0, 0, 0, 0x89, 0x94, 0x24, 0x88, 0, 0, 0);
                Window(0); e.B(0x85, 0xc0); e.J(0x85, "restore");
                Handle(); e.B(0xba, 1, 0, 0, 0, 0x45, 0x31, 0xc0, 0x45, 0x31, 0xc9); // HWND_BOTTOM, 0, 0
                e.B(0x31, 0xc0, 0x48, 0x89, 0x44, 0x24, 0x20, 0x48, 0x89, 0x44, 0x24, 0x28, 0x48, 0xc7, 0x44, 0x24, 0x30, 0x13, 2, 0, 0);
                Window(4); // SetWindowPos without size, place, activation or moving the owner
                e.Label("restore");
                Handle(); e.B(0x48, 0x89, 0x4c, 0x24, 0x20, 0x8b, 0x94, 0x24, 0x88, 0, 0, 0, 0x89, 0x54, 0x24, 0x28);
                e.Label("placed");
            }
            foreach (var command in new byte[] { 1, 3, 5, 9, 10 }) { e.B(0x83, 0xfa, command); e.J(0x84, "show"); }
            foreach (var command in new byte[] { 2, 6, 11 }) { e.B(0x83, 0xfa, command); e.J(0x84, "minimize"); }
            e.J(0x84, "mapped", true);
            // SW_SHOWNA keeps the current size and position without activation.
            e.Label("show"); e.B(0xba, 8, 0, 0, 0); e.J(0x84, "mapped", true);
            e.Label("minimize"); e.B(0xba, 7, 0, 0, 0);
            e.Label("mapped");
            if (index == 4)
            {
                e.B(0x89, 0x54, 0x24, 0x58, 0x48, 0x8d, 0x54, 0x24, 0x50, 0x48, 0x8b, 0x4c, 0x24, 0x20);
                e.B(0x48, 0xb8); e.Q(original); e.B(0xff, 0xd0);
                e.B(0x48, 0x81, 0xc4, 0xa8, 0, 0, 0, 0xc3);
            }
            else { e.B(0x89, 0x54, 0x24, 0x28); e.J(0x84, "pass", true); }
        }
        e.Label("pass");
        e.B(0x48, 0x8b, 0x4c, 0x24, 0x20, 0x48, 0x8b, 0x54, 0x24, 0x28,
            0x4c, 0x8b, 0x44, 0x24, 0x30, 0x4c, 0x8b, 0x4c, 0x24, 0x38);
        e.B(0x48, 0x81, 0xc4, 0xa8, 0, 0, 0);
        e.B(0xff, 0x25); e.B(BitConverter.GetBytes(16 - (64 + e.Count + 4)));
        var result = new byte[index == ShowWindowIndex && window is not null ? WindowStubSize : FocusStride];
        new byte[] { 0xe9, 59, 0, 0, 0 }.CopyTo(result, 0);
        FocusMagic.CopyTo(result, 8); BitConverter.GetBytes(original.ToInt64()).CopyTo(result, 16);
        BitConverter.GetBytes(data.ToInt64()).CopyTo(result, 24);
        e.Done().CopyTo(result, 64);
        return result;
    }
}

