using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Watch.Desktop;

internal enum TargetKind { Desktop, Application, Terminal, Browser, Explorer }
internal sealed record WindowTarget(long Handle, int ProcessId, string ProcessName, string ClassName, string Title, TargetKind Kind);
internal sealed record DesktopWindow(nint Handle, int ProcessId, string ClassName, string Title, Drawing.Rectangle Bounds,
    bool Minimised, bool Overlay);
internal sealed record RelativeRegion(double X, double Y, double Width, double Height)
{
    public static RelativeRegion From(Drawing.Rectangle selection, Drawing.Rectangle frame) => new(
        (selection.X - frame.X) / (double)frame.Width, (selection.Y - frame.Y) / (double)frame.Height,
        selection.Width / (double)frame.Width, selection.Height / (double)frame.Height);

    public Drawing.Rectangle In(Drawing.Rectangle frame) => new(frame.X + (int)Math.Round(X * frame.Width),
        frame.Y + (int)Math.Round(Y * frame.Height), Math.Max(1, (int)Math.Round(Width * frame.Width)),
        Math.Max(1, (int)Math.Round(Height * frame.Height)));
}

internal sealed record SmartSelection(QuickRequest Request, WindowTarget? Window, RelativeRegion? Relative,
    string DisplaySignature, string? BrowserUrl, string[]? FixedWindows, string? BrowserKey = null);

internal sealed record PickedArea(Drawing.Rectangle Bounds, DesktopWindow? Window, bool WholeWindow,
    string DisplaySignature, string[]? FixedWindows)
{
    public CaptureRegion Region => new(Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height);
}

internal static class DesktopTargets
{
    private static readonly int OwnProcess = Environment.ProcessId;
    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<DesktopWindow> Windows()
    {
        var windows = new List<DesktopWindow>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || (DwmGetInt(handle, 14, out var cloaked, 4) == 0 && cloaked != 0)) return true;
            GetWindowThreadProcessId(handle, out var pid);
            if (pid == 0) return true;
            if (DwmGetRect(handle, 9, out var rect, 16) != 0 && !GetWindowRect(handle, out rect)) return true;
            if (rect.Right <= rect.Left || rect.Bottom <= rect.Top) return true;
            var className = new StringBuilder(160);
            GetClassName(handle, className, className.Capacity);
            var title = new StringBuilder(260);
            GetWindowText(handle, title, title.Capacity);
            var name = title.ToString();
            var style = GetWindowLongPtr(handle, -20).ToInt64();
            const long clickThrough = 0x20;
            const long toolWindow = 0x80;
            const long appWindow = 0x40000;
            const long layered = 0x80000;
            const long noActivate = 0x08000000;
            var overlay = (style & clickThrough) != 0 ||
                ((style & noActivate) != 0 && (style & (toolWindow | layered)) != 0 && (style & appWindow) == 0)
                || name.EndsWith(" Cursor Overlay", StringComparison.OrdinalIgnoreCase);
            windows.Add(new(handle, (int)pid, className.ToString(), name,
                Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom), IsIconic(handle), overlay));
            return true;
        }, 0);
        return windows;
    }

    public static DesktopWindow? At(IReadOnlyList<DesktopWindow> windows, Drawing.Point point) =>
        windows.FirstOrDefault(window => IsPickable(window) && window.Bounds.Contains(point));

    public static nint Foreground() => GetForegroundWindow();

    public static bool IsPickable(DesktopWindow window) =>
        !window.Minimised && !window.Overlay && window.ProcessId != OwnProcess && window.Title.Length > 0
        && window.ClassName is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");

    public static string[] Footprint(IReadOnlyList<DesktopWindow> windows, Drawing.Rectangle bounds) =>
        windows.Where(window => IsPickable(window) && window.Bounds.IntersectsWith(bounds))
            .Take(12).Select(window => $"{window.Handle.ToInt64()}:{window.ProcessId}:{window.Bounds.X},{window.Bounds.Y},{window.Bounds.Width},{window.Bounds.Height}")
            .ToArray();

    public static string Displays(Drawing.Rectangle bounds) => string.Join(";", Forms.Screen.AllScreens
        .Where(screen => screen.Bounds.IntersectsWith(bounds)).Select(VisualSources.Signature).Order(StringComparer.Ordinal));

    public static bool OnScreens(Drawing.Rectangle bounds)
    {
        using var remaining = new Drawing.Region(bounds);
        foreach (var screen in Forms.Screen.AllScreens) remaining.Exclude(screen.Bounds);
        using var matrix = new Drawing.Drawing2D.Matrix();
        return remaining.GetRegionScans(matrix).Length == 0;
    }

    public static WindowTarget? Describe(DesktopWindow? window)
    {
        if (window is null) return null;
        var process = ProcessName(window.ProcessId);
        if (process is null) return null;
        var kind = process.ToLowerInvariant() switch
        {
            "explorer" => TargetKind.Explorer,
            "msedge" or "chrome" or "firefox" or "brave" or "opera" or "vivaldi" => TargetKind.Browser,
            "windowsterminal" or "openconsole" or "conhost" or "cmd" or "powershell" or "pwsh" or "wezterm-gui" or "alacritty" or "mintty" => TargetKind.Terminal,
            "code" or "code - insiders" when window.Title.Contains("Terminal", StringComparison.OrdinalIgnoreCase) => TargetKind.Terminal,
            _ => TargetKind.Application
        };
        return new(window.Handle.ToInt64(), window.ProcessId, process, window.ClassName, window.Title.Trim(), kind);
    }

    public static DesktopWindow? Resolve(WindowTarget watch, IReadOnlyList<DesktopWindow> windows)
    {
        var exact = windows.FirstOrDefault(window => window.Handle.ToInt64() == watch.Handle
            && window.ProcessId == watch.ProcessId && window.ClassName == watch.ClassName);
        if (exact is not null && string.Equals(ProcessName(exact.ProcessId), watch.ProcessName, StringComparison.OrdinalIgnoreCase))
            return exact;
        var matches = windows.Where(window => window.ClassName == watch.ClassName && window.Title.Trim() == watch.Title
            && string.Equals(ProcessName(window.ProcessId), watch.ProcessName, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public static bool IsCovered(DesktopWindow window, Drawing.Rectangle region, IReadOnlyList<DesktopWindow> windows)
    {
        foreach (var higher in windows)
        {
            if (higher.Handle == window.Handle) return false;
            if (!higher.Minimised && !higher.Overlay && higher.Bounds.IntersectsWith(region) &&
                higher.ClassName is not ("Progman" or "WorkerW" or "tooltips_class32"))
                return true;
        }
        return true;
    }

    public static bool Open(WindowTarget target)
    {
        var window = Resolve(target, Windows());
        if (window is null) return false;
        if (window.Minimised) ShowWindow(window.Handle, 9);
        return SetForegroundWindow(window.Handle);
    }

    public static string Label(WindowTarget? target) => target switch
    {
        null => "Screen region",
        { ProcessName: "WindowsTerminal" } => "Windows Terminal",
        { ProcessName: "explorer" } => "File Explorer",
        { ProcessName: "msedge" } => "Microsoft Edge",
        { ProcessName: "chrome" } => "Chrome",
        { ProcessName: "firefox" } => "Firefox",
        { ProcessName: "Code" } => target.Kind == TargetKind.Terminal ? "VS Code Terminal" : "Visual Studio Code",
        _ => string.IsNullOrWhiteSpace(target.Title) ? target.ProcessName : SourceSafety.Clip(target.Title, 80)
    };

    public static ImageSource? Icon(WindowTarget target)
    {
        if (Icons.TryGetValue(target.ProcessName, out var existing)) return existing;
        ImageSource? image = null;
        try
        {
            using var process = Process.GetProcessById(target.ProcessId);
            if (process.ProcessName.Equals(target.ProcessName, StringComparison.OrdinalIgnoreCase) && process.MainModule?.FileName is { } file)
            {
                using var icon = Drawing.Icon.ExtractAssociatedIcon(file);
                if (icon is not null)
                {
                    image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                        System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(20, 20));
                    image.Freeze();
                }
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException or IOException) { }
        if (Icons.Count < 80) Icons[target.ProcessName] = image;
        return image;
    }

    private static string? ProcessName(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return process.ProcessName; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    private delegate bool EnumCallback(nint handle, nint value);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback visit, nint value);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint handle, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint handle, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint handle);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint handle);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint handle, StringBuilder name, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint handle, StringBuilder text, int length);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint handle, int index);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmGetInt(nint handle, int attribute, out int value, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmGetRect(nint handle, int attribute, out Rect rect, int size);
}

