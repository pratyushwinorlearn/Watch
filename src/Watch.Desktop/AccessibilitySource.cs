using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Drawing = System.Drawing;

namespace Watch.Desktop;

internal sealed record BrowserLocation(string PublicUrl, string Key);
internal sealed record AccessibleContent(string Text, double? Number, bool? EnabledButton, bool Password, BrowserLocation? Location);

internal static class DesktopProbe
{
    private static readonly SemaphoreSlim Workers = new(2);

    public static async Task<T?> Read<T>(Func<T?> operation, CancellationToken token, int milliseconds = 800) where T : class
    {
        if (!Workers.Wait(0)) return null;
        var work = Task.Run(() =>
        {
            try { return operation(); }
            catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException
                or UnauthorizedAccessException or System.ComponentModel.Win32Exception or NotSupportedException
                or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                return null;
            }
            finally { Workers.Release(); }
        });
        try { return await work.WaitAsync(TimeSpan.FromMilliseconds(milliseconds), token); }
        catch (TimeoutException) { return null; }
    }

    public static AccessibleContent? Content(WindowTarget target, nint handle, Drawing.Rectangle region, QuickIntent intent)
    {
        var root = AutomationElement.FromHandle(handle);
        var walker = TreeWalker.ControlViewWalker;
        var cache = new CacheRequest { TreeScope = TreeScope.Element };
        foreach (var property in new[] { AutomationElement.NameProperty, AutomationElement.AutomationIdProperty,
            AutomationElement.ControlTypeProperty, AutomationElement.BoundingRectangleProperty, AutomationElement.IsOffscreenProperty,
            AutomationElement.IsPasswordProperty, AutomationElement.IsKeyboardFocusableProperty, AutomationElement.IsEnabledProperty })
            cache.Add(property);
        var text = new List<string>();
        var buttons = new List<bool>();
        var values = new List<double>();
        var stack = new Stack<(AutomationElement Node, int Depth)>();
        var area = new Rect(region.X, region.Y, region.Width, region.Height);
        var clock = Stopwatch.StartNew();
        BrowserLocation? url = null;
        var seen = 0;
        var password = false;

        EnqueueChildren(root, 0);
        while (stack.TryPop(out var item) && seen++ < 220 && clock.ElapsedMilliseconds < 650)
        {
            try
            {
                var current = item.Node.Cached;
                var type = current.ControlType;
                var bounds = current.BoundingRectangle;
                if (!current.IsOffscreen && target.Kind == TargetKind.Browser && url is null && type == ControlType.Edit &&
                    !current.IsPassword && IsAddressBar(current.AutomationId, current.Name) &&
                    item.Node.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
                    url = SafeUrl(((ValuePattern)value).Current.Value);
                var overlaps = !bounds.IsEmpty && bounds.IntersectsWith(area);
                if (!current.IsOffscreen && overlaps && current.IsPassword)
                {
                    password = true;
                    break;
                }

                if (!current.IsOffscreen && overlaps && type != ControlType.Edit)
                {
                    var within = Rect.Intersect(bounds, area);
                    var coverage = (within.Width * within.Height) / Math.Max(1, bounds.Width * bounds.Height);
                    if (coverage >= .72)
                    {
                        if (type == ControlType.Button && intent == QuickIntent.EnabledControl)
                            buttons.Add(current.IsEnabled);
                        if (type == ControlType.ProgressBar && item.Node.TryGetCurrentPattern(RangeValuePattern.Pattern, out var range))
                        {
                            var metric = ((RangeValuePattern)range).Current;
                            if (double.IsFinite(metric.Value) && metric.Maximum > metric.Minimum)
                            {
                                var percent = 100 * (metric.Value - metric.Minimum) / (metric.Maximum - metric.Minimum);
                                values.Add(percent);
                                text.Add($"{percent:0.##}%");
                            }
                        }
                        if (target.Kind != TargetKind.Terminal &&
                            (type == ControlType.Text || type == ControlType.Hyperlink || type == ControlType.Button ||
                             type == ControlType.ListItem || type == ControlType.StatusBar || type == ControlType.HeaderItem))
                        {
                            var name = current.Name;
                            if (!string.IsNullOrWhiteSpace(name)) text.Add(SourceSafety.Clip(name, 400));
                        }
                    }
                    if (target.Kind == TargetKind.Terminal && current.IsKeyboardFocusable && type == ControlType.Document &&
                        item.Node.TryGetCurrentPattern(TextPattern.Pattern, out var document))
                        ReadTerminalRanges((TextPattern)document, area, text);
                }
                if (item.Depth < 14 && !current.IsOffscreen && type != ControlType.Edit &&
                    (overlaps || bounds.IsEmpty || (target.Kind == TargetKind.Browser && url is null && item.Depth < 5)))
                    EnqueueChildren(item.Node, item.Depth + 1);
            }
            catch (ElementNotAvailableException) { }
        }

        return new(string.Join('\n', text.Distinct(StringComparer.Ordinal).Take(45)),
            values.Distinct().Take(2).ToArray() is [var number] ? number : null,
            buttons.Count == 1 ? buttons[0] : null, password, url);

        void EnqueueChildren(AutomationElement parent, int depth)
        {
            var children = new List<AutomationElement>();
            for (var child = walker.GetFirstChild(parent, cache); child is not null && children.Count < 28 && clock.ElapsedMilliseconds < 650;
                child = walker.GetNextSibling(child, cache))
                children.Add(child);
            for (var index = children.Count - 1; index >= 0; index--) stack.Push((children[index], depth));
        }
    }

    private static void ReadTerminalRanges(TextPattern pattern, Rect area, List<string> text)
    {
        var ranges = pattern.GetVisibleRanges();
        foreach (var range in ranges.TakeLast(12))
        {
            var boxes = range.GetBoundingRectangles();
            if (boxes.Length == 0 || boxes.Length > 200 || !boxes.All(box =>
                box.IsEmpty || area.Contains(box) || (box.IntersectsWith(area) && Rect.Intersect(box, area).Width > box.Width * .95)))
                continue;
            var value = range.GetText(2400);
            if (!string.IsNullOrWhiteSpace(value)) text.Add(value);
        }
    }

    private static bool IsAddressBar(string id, string name) =>
        id.Equals("addressEditBox", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("urlbar-input", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Address and search bar", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Search or enter address", StringComparison.OrdinalIgnoreCase);

    private static BrowserLocation? SafeUrl(string input)
    {
        if (input.Length > 2048) return null;
        if (!input.Contains("://", StringComparison.Ordinal))
        {
            if (!input.Contains('.') && !input.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase)) return null;
            input = (input.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("127.0.0.1:", StringComparison.Ordinal) ? "http://" : "https://") + input;
        }
        try
        {
            var uri = SourceSafety.HttpUri(input);
            var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(uri.AbsoluteUri));
            return new(SourceSafety.PublicHttpLink(uri), Convert.ToHexString(hash));
        }
        catch (ArgumentException) { return null; }
    }

    public static string? ExplorerPath(nint handle)
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null) return null;
        object? shell = Activator.CreateInstance(shellType);
        if (shell is null) return null;
        object? collection = null;
        try
        {
            collection = ((dynamic)shell).Windows();
            dynamic windows = collection!;
            var count = Math.Min(80, (int)windows.Count);
            for (var index = 0; index < count; index++)
            {
                object? window = windows.Item(index);
                if (window is null) continue;
                try
                {
                    if (Convert.ToInt64(((dynamic)window).HWND) != handle.ToInt64()) continue;
                    var path = (string?)((dynamic)window).Document.Folder.Self.Path;
                    if (path is null || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                        new DriveInfo(Path.GetPathRoot(path)!).DriveType is DriveType.Network or DriveType.Unknown)
                        return null;
                    return Directory.Exists(path) ? path : null;
                }
                finally { Release(window); }
            }
            return null;
        }
        finally { Release(collection); Release(shell); }
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }
}

