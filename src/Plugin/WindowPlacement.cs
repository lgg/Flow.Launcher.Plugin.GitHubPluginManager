using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

// Work-area and HWND coordinates come from the same Win32 coordinate space.
// Do not mix WPF DIPs with virtual desktop pixel origins (which may be negative).
internal static class WindowPlacement
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point,uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Auto)] private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    private const uint Nearest = 2, NoZOrder = 4, NoActivate = 16;

    internal static IntPtr CursorMonitor() => GetCursorPos(out var point) ? MonitorFromPoint(point,Nearest) : IntPtr.Zero;
    internal static void Center(Window window,IntPtr monitor)
    {
        Place(window,monitor,true);
        // WPF can adjust its native dimensions during the initial per-monitor DPI change.
        window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(() =>
        {
            if (window.IsVisible && window.WindowState == WindowState.Normal) Place(window,monitor,true);
        }));
    }
    internal static void EnsureVisible(Window window) => Place(window,IntPtr.Zero,false);

    internal static Int32Rect Fit(Int32Rect bounds,Int32Rect work,bool center)
    {
        if (work.Width <= 0 || work.Height <= 0) return bounds;
        if (!center && bounds.Width <= work.Width && bounds.Height <= work.Height &&
            bounds.X >= work.X && bounds.Y >= work.Y &&
            (long)bounds.X + bounds.Width <= (long)work.X + work.Width &&
            (long)bounds.Y + bounds.Height <= (long)work.Y + work.Height) return bounds;
        int padX = Math.Min(12,work.Width / 10), padY = Math.Min(12,work.Height / 10);
        int width = Math.Clamp(bounds.Width,1,work.Width - 2*padX);
        int height = Math.Clamp(bounds.Height,1,work.Height - 2*padY);
        int x = center ? work.X + (work.Width-width)/2 : Math.Clamp(bounds.X,work.X+padX,work.X+work.Width-padX-width);
        int y = center ? work.Y + (work.Height-height)/2 : Math.Clamp(bounds.Y,work.Y+padY,work.Y+work.Height-padY-height);
        return new Int32Rect(x,y,width,height);
    }
    private static void Place(Window window,IntPtr monitor,bool center)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (monitor == IntPtr.Zero) monitor = MonitorFromWindow(hwnd,Nearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor,ref info) || !GetWindowRect(hwnd,out var rect)) return;
        var work = new Int32Rect(info.Work.Left,info.Work.Top,info.Work.Right-info.Work.Left,info.Work.Bottom-info.Work.Top);
        var bounds = new Int32Rect(rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top);
        var target = Fit(bounds,work,center);
        if (target.Equals(bounds)) return;
        var dpi = VisualTreeHelper.GetDpi(window);
        window.MinWidth = Math.Min(560,target.Width / dpi.DpiScaleX);
        window.MinHeight = Math.Min(360,target.Height / dpi.DpiScaleY);
        SetWindowPos(hwnd,IntPtr.Zero,target.X,target.Y,target.Width,target.Height,NoZOrder|NoActivate);
    }
}
