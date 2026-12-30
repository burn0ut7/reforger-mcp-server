using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ReforgerMcp;

// A console inherited from the MCP host can be hidden or shared. Give each
// diagnostic server its own close button without asking Windows for focus.
internal static class VisibleServer
{
    private const uint NewConsole = 0x10, UnicodeEnvironment = 0x400;
    private const int UseShowWindow = 1;
    private const short ShowNoActivate = 4;

    internal static void CheckArguments(string arguments)
    {
        foreach (var part in arguments.Replace("\"", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (part.Split('=')[0].ToLowerInvariant() is "-headless" or "-silent" or "-wbsilent" or "-noconsole"
                or "-nowindow" or "-hidden" or "-windowless" or "-nullrenderer" or "-norender" or "-hideconsole")
                throw new ArgumentException($"Reforger requires a visible, closable window. Remove {part}.");
    }

    // Quote Windows argv, doubling backslashes before embedded and closing quotes.
    private static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        var slashes = 0;
        foreach (var ch in value)
        {
            if (ch == '\\') { slashes++; continue; }
            text.Append('\\', ch == '"' ? 2 * slashes + 1 : slashes).Append(ch);
            slashes = 0;
        }
        return text.Append('\\', 2 * slashes).Append('"').ToString();
    }

    internal static Process Start(ProcessStartInfo start)
    {
        if (!Environment.UserInteractive || start.CreateNoWindow || start.WindowStyle != ProcessWindowStyle.Normal ||
            start.RedirectStandardOutput || start.RedirectStandardError || start.RedirectStandardInput)
            throw new InvalidOperationException("A visible, interactive server console is required.");
        foreach (var arg in start.ArgumentList) CheckArguments(arg);
        var command = new StringBuilder(string.Join(" ", start.ArgumentList.Prepend(start.FileName).Select(Quote)));
        var environment = string.Join('\0', start.Environment.Where(p => p.Value != null)
            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => p.Key + "=" + p.Value)) + "\0\0";
        var info = new Startup { Size = Marshal.SizeOf<Startup>(), Flags = UseShowWindow, Show = ShowNoActivate };
        if (!CreateProcessW(start.FileName, command, 0, 0, false, NewConsole | UnicodeEnvironment,
            environment, start.WorkingDirectory, ref info, out var created)) throw new Win32Exception();
        try
        {
            var process = Process.GetProcessById(created.Id);
            // Retain a handle for exit status even if the child finishes before the first poll.
            _ = process.Handle;
            return process;
        }
        finally
        {
            NativeWorkbench.N.CloseHandle(created.Thread);
            NativeWorkbench.N.CloseHandle(created.Process);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Startup
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Created { public nint Process, Thread; public int Id, ThreadId; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string executable, StringBuilder command, nint processAttributes,
        nint threadAttributes, bool inheritHandles, uint flags, string environment, string directory,
        ref Startup startup, out Created created);
}
