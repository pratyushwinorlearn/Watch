using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using Forms = System.Windows.Forms;

namespace Watch.Desktop;

internal static class Native
{
    public const string AppId = "WATCH.Desktop.Monitor";
    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string LauncherValue = "WATCH Shortcut Launcher";
    private const int NoActivate = 0x0010;
    private const int NoResize = 0x0001;
    private const int NoMove = 0x0002;
    private const int NoZOrder = 0x0004;

    public static bool Glass(nint window, bool dark, bool enabled)
    {
        TitleTheme(window, dark, caption: false);
        var round = 2;
        _ = DwmSetWindowAttribute(window, 33, ref round, sizeof(int));
        var backdrop = enabled && Transparency ? 3 : 1;
        var frame = new Margins { Left = backdrop == 3 ? -1 : 0 };
        if (DwmExtendFrameIntoClientArea(window, ref frame) != 0) return false;
        return DwmSetWindowAttribute(window, 38, ref backdrop, sizeof(int)) == 0 && backdrop == 3;
    }

    public static bool Transparency => !SystemParameters.HighContrast &&
        !Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1), 0);

    public static bool SystemDark => Equals(Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1), 0);

    public static void TitleTheme(nint window, bool dark, bool caption = true)
    {
        var immersive = dark && !SystemParameters.HighContrast ? 1 : 0;
        _ = DwmSetWindowAttribute(window, 20, ref immersive, sizeof(int));
        if (!caption || SystemParameters.HighContrast) return;
        var background = dark ? 0x001B1B1B : 0x00F7F7F7;
        var foreground = dark ? 0x00F5F5F5 : 0x00101010;
        var border = dark ? 0x00333333 : 0x00DFDFDF;
        _ = DwmSetWindowAttribute(window, 34, ref border, sizeof(int));
        _ = DwmSetWindowAttribute(window, 35, ref background, sizeof(int));
        _ = DwmSetWindowAttribute(window, 36, ref foreground, sizeof(int));
    }

    public static void Position(nint window, int left, int top) =>
        SetWindowPos(window, 0, left, top, 0, 0, NoActivate | NoResize | NoZOrder);

    public static void Region(nint window, int left, int top, int width, int height) =>
        SetWindowPos(window, 0, left, top, width, height, NoActivate | NoZOrder);

    public static void Pin(nint window, bool pinned) =>
        SetWindowPos(window, pinned ? -1 : -2, 0, 0, 0, 0, NoActivate | NoResize | NoMove);

    public static void Exclude(nint window) => SetWindowDisplayAffinity(window, 0x11);

    public static bool IsFullScreen(Forms.Screen screen, nint island, nint dashboard)
    {
        var focused = GetForegroundWindow();
        if (focused == 0 || focused == island || focused == dashboard || focused == GetDesktopWindow() || focused == GetShellWindow()
            || !GetWindowRect(focused, out var rect)) return false;
        var bounds = screen.Bounds;
        return Math.Abs(rect.Left - bounds.Left) <= 2 && Math.Abs(rect.Top - bounds.Top) <= 2 &&
            Math.Abs(rect.Right - bounds.Right) <= 2 && Math.Abs(rect.Bottom - bounds.Bottom) <= 2;
    }

    public static bool InteractiveDesktop()
    {
        var desktop = OpenInputDesktop(0, false, 1);
        if (desktop == 0) return false;
        try
        {
            var name = new System.Text.StringBuilder(128);
            return GetUserObjectInformation(desktop, 2, name, name.Capacity * sizeof(char), out _) &&
                name.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseDesktop(desktop); }
    }

    public static bool Covers(nint handle, System.Drawing.Rectangle bounds) =>
        handle != 0 && IsWindowVisible(handle) && !IsIconic(handle) && GetWindowRect(handle, out var rect) &&
        bounds.IntersectsWith(System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));

    public static void Open(string? source, SourceKind kind)
    {
        if (string.IsNullOrWhiteSpace(source)) return;
        if (kind is SourceKind.Website or SourceKind.Api or SourceKind.GitHub)
        {
            var uri = SourceSafety.HttpUri(source);
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return;
        }
        if (kind is not (SourceKind.File or SourceKind.Folder or SourceKind.Log or SourceKind.Training)) return;
        var path = Path.GetFullPath(source);
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException("Remote paths cannot be opened from WATCH.");
        if (!File.Exists(path) && !Directory.Exists(path)) path = Path.GetDirectoryName(path) ?? path;
        if (!Directory.Exists(path) && !File.Exists(path)) throw new FileNotFoundException();
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = false
        };
        start.Arguments = (Directory.Exists(path) ? "" : "/select,") + "\"" + path + "\"";
        Process.Start(start);
    }

    public static void SetStartup(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(StartupKey);
        if (enabled) run.SetValue("WATCH", $"\"{Environment.ProcessPath}\" --tray");
        else run.DeleteValue("WATCH", false);
    }

    public static bool StartupEnabled()
    {
        using var run = Registry.CurrentUser.OpenSubKey(StartupKey);
        return run?.GetValue("WATCH") is string value && value == $"\"{Environment.ProcessPath}\" --tray";
    }

    public static bool Hotkey(nint window, int id, string binding)
    {
        return TryHotkey(binding, out var modifiers, out var key) &&
            RegisterHotKey(window, id, modifiers | 0x4000, (uint)System.Windows.Input.KeyInterop.VirtualKeyFromKey(key));
    }

    public static bool LauncherEnabled()
    {
        using var run = Registry.CurrentUser.OpenSubKey(StartupKey);
        return run?.GetValue(LauncherValue) is string command &&
            command.StartsWith($"\"{Environment.ProcessPath}\" {ShortcutLauncher.Mode} ", StringComparison.OrdinalIgnoreCase);
    }

    public static void SetLauncherStartup(bool enabled, string binding)
    {
        using var run = Registry.CurrentUser.CreateSubKey(StartupKey);
        if (!enabled) { run.DeleteValue(LauncherValue, false); return; }
        if (!TryHotkey(binding, out _, out _)) throw new ArgumentException("Enter a shortcut such as Ctrl+Shift+W.");
        var command = $"\"{Environment.ProcessPath}\" {ShortcutLauncher.Mode} --binding \"{binding}\"";
        if (command.Length > 260) throw new ArgumentException("Move WATCH to a shorter folder path before enabling the launcher.");
        run.SetValue(LauncherValue, command);
    }

    public static bool ValidHotkey(string binding) => TryHotkey(binding, out _, out _);

    private static bool TryHotkey(string binding, out uint flags, out System.Windows.Input.Key key)
    {
        flags = 0;
        key = System.Windows.Input.Key.None;
        if (binding.Length > 32 || binding.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('+' or ' '))) return false;
        var parts = binding.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !Enum.TryParse<System.Windows.Input.Key>(parts[^1], true, out key)
            || (key is < System.Windows.Input.Key.A or > System.Windows.Input.Key.Z &&
                key is < System.Windows.Input.Key.F1 or > System.Windows.Input.Key.F11)) return false;
        foreach (var part in parts[..^1])
        {
            var flag = part.ToUpperInvariant() switch { "ALT" => 1u, "CTRL" => 2u, "SHIFT" => 4u, _ => 0u };
            if (flag == 0 || (flags & flag) != 0) return false;
            flags |= flag;
        }
        return (flags & 3) != 0;
    }

    public static void Toast(WatchEvent evt, bool register)
    {
        if (register)
        {
            RegisterNotificationShortcut();
            using var protocol = Registry.CurrentUser.CreateSubKey(@"Software\Classes\watch-open");
            protocol.SetValue("", "URL:WATCH source");
            protocol.SetValue("URL Protocol", "");
            using var command = protocol.CreateSubKey(@"shell\open\command");
            command.SetValue("", $"\"{Environment.ProcessPath}\" --open-watch \"%1\"");
        }
        var notifier = ToastNotificationManager.CreateToastNotifier(AppId);
        if (notifier.Setting != NotificationSetting.Enabled)
            throw new SourceException("Windows notifications are disabled for WATCH.", unavailable: false);
        var document = new XmlDocument();
        var open = evt.WatchId != Guid.Empty && (evt.Link is not null || evt.Source is SourceKind.BrowserTab or SourceKind.Screen or SourceKind.Folder);
        document.LoadXml(open
            ? """<toast><visual><binding template="ToastGeneric"><text/><text/></binding></visual><actions><action content="Open source" activationType="protocol" arguments=""/></actions></toast>"""
            : """<toast><visual><binding template="ToastGeneric"><text/><text/></binding></visual></toast>""");
        var text = document.GetElementsByTagName("text");
        text[0].InnerText = SourceSafety.Clip(evt.Title ?? evt.Name, 100);
        text[1].InnerText = SourceSafety.Clip((evt.Title is null ? "" : evt.Name + "\n") + evt.Summary + (evt.Current is null ? "" : "\n" + evt.Current) +
            "\n" + evt.Time.ToLocalTime().ToString("g"), 450);
        if (open) document.GetElementsByTagName("action")[0].Attributes.GetNamedItem("arguments").NodeValue = $"watch-open://source/{evt.WatchId:D}";
        var notification = new ToastNotification(document) { Tag = evt.Id.ToString("N")[..16], Group = "watch" };
        notifier.Show(notification);
    }

    private static void RegisterNotificationShortcut()
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var path = Path.Combine(programs, "WATCH.lnk");
        if (File.Exists(path))
        {
            var check = (IShellLink)new ShellLink();
            try
            {
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)check).Load(path, 0);
                var target = new System.Text.StringBuilder(1024);
                check.GetPath(target, target.Capacity, 0, 0);
                if (string.Equals(target.ToString(), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return;
                if (File.Exists(target.ToString()))
                    throw new SourceException("A different WATCH installation owns the Start menu shortcut.", unavailable: false);
            }
            finally { Marshal.ReleaseComObject(check); }
        }
        var link = (IShellLink)new ShellLink();
        try
        {
            link.SetPath(Environment.ProcessPath!);
            var store = (IPropertyStore)link;
            var key = new PropertyKey { Format = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
            var variant = new PropertyVariant { Kind = 31, Pointer = Marshal.StringToCoTaskMemUni(AppId) };
            try { store.SetValue(ref key, ref variant); store.Commit(); }
            finally { Marshal.FreeCoTaskMem(variant.Pointer); }
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(path, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropertyVariant
    {
        [FieldOffset(0)] public ushort Kind;
        [FieldOffset(8)] public nint Pointer;
    }
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int size, nint data, uint flags);
        void GetIdList(); void SetIdList(); void GetDescription(); void SetDescription(); void GetWorkingDirectory();
        void SetWorkingDirectory(); void GetArguments(); void SetArguments(); void GetHotkey(); void SetHotkey();
        void GetShowCmd(); void SetShowCmd(); void GetIconLocation(); void SetIconLocation(); void SetRelativePath();
        void Resolve();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(); void GetAt(); void GetValue();
        void SetValue(ref PropertyKey key, ref PropertyVariant value);
        void Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SetCurrentProcessExplicitAppUserModelID(string id);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint insert, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(nint handle, int index, System.Text.StringBuilder name, int size, out int required);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(nint window, int id);
    [StructLayout(LayoutKind.Sequential)] private struct Margins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint window, ref Margins margins);
}
