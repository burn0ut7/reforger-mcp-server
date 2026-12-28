using System.Runtime.InteropServices;
using System.Text;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;

namespace ReforgerMcp;

// Small Windows ABI boundary; the only capture backend is Windows Graphics Capture.
internal static class CaptureNative
{
    [StructLayout(LayoutKind.Sequential)] private struct Area { public int Left, Top, Right, Bottom; public readonly long Size => (long)(Right - Left) * (Bottom - Top); }
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Area area);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Area area);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref long point);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, EnumWindowsCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Area value, int size);

    // Where the game picture is in a captured window, as [left,top,width,height]. In World Editor the viewport is the
    // largest window without visible windows inside it; a game fills its window below the title bar.
    internal static int[]? GameArea(nint window, bool editor)
    {
        var previous = SetThreadDpiAwarenessContext(-4); // Per monitor: real pixels, as in the capture.
        try
        {
            Marshal.ThrowExceptionForHR(DwmGetWindowAttribute(window, 9, out Area frame, Marshal.SizeOf<Area>()));
            var picture = default(Area);
            if (editor)
            {
                var children = new List<nint>();
                EnumWindowsCallback callback = (child, _) => { if (IsWindowVisible(child)) children.Add(child); return true; };
                EnumChildWindows(window, callback, 0);
                var parents = children.Select(GetParent).ToHashSet();
                foreach (var child in children.Where(c => !parents.Contains(c)))
                    if (GetWindowRect(child, out var area) && area.Left >= frame.Left && area.Top >= frame.Top && area.Right <= frame.Right && area.Bottom <= frame.Bottom && area.Size > picture.Size) picture = area;
            }
            else if (GetClientRect(window, out picture))
            {
                long corner = 0;
                ClientToScreen(window, ref corner);
                var (x, y) = ((int)corner, (int)(corner >> 32));
                picture = new() { Left = x, Top = y, Right = x + picture.Right, Bottom = y + picture.Bottom };
            }
            return picture.Size < 64 * 64 ? null : [picture.Left - frame.Left, picture.Top - frame.Top, picture.Right - picture.Left, picture.Bottom - picture.Top];
        }
        finally { SetThreadDpiAwarenessContext(previous); }
    }

    internal delegate bool EnumWindowsCallback(nint hwnd, nint parameter);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);
    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetWindowText(nint hwnd, StringBuilder title, int maxCount);
    [DllImport("dwmapi.dll")]
    internal static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags,
        nint featureLevels, uint featureLevelCount, uint sdkVersion, out nint device, out int featureLevel, out nint context);
    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string value, int length, out nint hstring);
    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(nint hstring);
    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(nint classId, ref Guid iid, out nint factory);

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint window, [In] ref Guid iid);
        nint CreateForMonitor(nint monitor, [In] ref Guid iid);
    }

    internal static GraphicsCaptureItem CreateItem(nint hwnd)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(className, className.Length, out var name));
        nint factory = 0, item = 0;
        object? interop = null;
        try
        {
            var iid = typeof(IGraphicsCaptureItemInterop).GUID;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, ref iid, out factory));
            interop = Marshal.GetObjectForIUnknown(factory);
            var itemId = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            item = ((IGraphicsCaptureItemInterop)interop).CreateForWindow(hwnd, ref itemId);
            return WinRT.MarshalInterface<GraphicsCaptureItem>.FromAbi(item);
        }
        finally
        {
            if (item != 0) Marshal.Release(item);
            if (interop is not null) Marshal.ReleaseComObject(interop);
            if (factory != 0) Marshal.Release(factory);
            WindowsDeleteString(name);
        }
    }

    internal static IDirect3DDevice CreateDevice()
    {
        nint device = 0, context = 0, dxgi = 0, projected = 0;
        try
        {
            // D3D_DRIVER_TYPE_HARDWARE; BGRA_SUPPORT. No software-device fallback.
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out device, out _, out context));
            var iid = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C"); // IDXGIDevice
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in iid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out projected));
            return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(projected);
        }
        finally
        {
            if (projected != 0) Marshal.Release(projected);
            if (dxgi != 0) Marshal.Release(dxgi);
            if (context != 0) Marshal.Release(context);
            if (device != 0) Marshal.Release(device);
        }
    }
}
