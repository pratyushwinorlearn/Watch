using System.Runtime.InteropServices;
using Drawing = System.Drawing;

namespace Watch.Desktop;

internal sealed class QuickSources(Func<bool> desktopUnavailable)
{
    public async Task<Source> SourceFor(PickedArea picked, QuickRequest request, CancellationToken token)
    {
        var target = DesktopTargets.Describe(picked.Window);
        if (target is { Kind: TargetKind.Explorer } && picked.WholeWindow &&
            request.Intent is QuickIntent.Meaningful or QuickIntent.AnyChange)
        {
            var directory = await DesktopProbe.Read(() => DesktopProbe.ExplorerPath(picked.Window!.Handle), token, 650);
            if (directory is not null) return new(SourceKind.Folder, directory, "Newest file", "*", "stable");
        }

        BrowserLocation? location = null;
        if (target is { Kind: TargetKind.Browser })
        {
            var content = await DesktopProbe.Read(() => DesktopProbe.Content(target, picked.Window!.Handle,
                picked.Bounds, request.Intent), token, 650);
            location = content?.Location;
        }
        var relative = target is not null ? RelativeRegion.From(picked.Bounds, picked.Window!.Bounds) : null;
        return new(SourceKind.Screen, picked.Region.ToString(), QuickRequest.SourceMode, request.Label,
            WatchStore.Encode(new SmartSelection(request, target, relative, picked.DisplaySignature,
                location?.PublicUrl, picked.FixedWindows, location?.Key)));
    }

    public async Task<Observation> Check(CheckContext context, CancellationToken token)
    {
        if (desktopUnavailable() || !Native.InteractiveDesktop()) throw new SourceException("The desktop is currently unavailable.");
        var source = context.Config.Source;
        var selected = Read(source) ?? throw new SourceException("Select the content again from the island.", unavailable: false);
        var original = CaptureRegion.Parse(source.Target, allowLarge: true);
        var bounds = new Drawing.Rectangle(original.X, original.Y, original.Width, original.Height);
        var windows = DesktopTargets.Windows();
        DesktopWindow? window = null;
        AccessibleContent? access = null;
        var terminal = false;
        if (selected.Window is { } target)
        {
            window = DesktopTargets.Resolve(target, windows);
            if (window is null) throw new SourceException("Waiting for the original window to return.");
            if (window.Minimised) throw new SourceException("The watched window is minimized.");
            bounds = selected.Relative?.In(window.Bounds) ?? bounds;
            if (!window.Bounds.Contains(bounds)) throw new SourceException("The selection moved outside the watched window.");
            terminal = target.Kind == TargetKind.Terminal;
            if (terminal && QuickChanges.UsedVisibleScreen(context.Previous) &&
                DesktopTargets.IsCovered(window, bounds, windows))
                throw new SourceException("The selection is covered. Bring it into view to continue.");
            var handle = window.Handle;
            access = await DesktopProbe.Read(() => DesktopProbe.Content(target, handle, bounds, selected.Request.Intent), token);
            if (access?.Password == true) throw new SourceException("The selection includes a protected input field.");
            if (target.Kind == TargetKind.Browser && !SamePage(selected, window, access?.Location))
                throw new SourceException("Switch back to the browser tab you selected.");
        }
        else if (DesktopTargets.Displays(bounds) != selected.DisplaySignature ||
            !DesktopTargets.Footprint(windows, bounds).SequenceEqual(selected.FixedWindows ?? []))
        {
            throw new SourceException("The original screen content is covered or the display changed.");
        }

        if (access is not null && IsUsable(access, selected.Request.Intent, terminal))
            return QuickChanges.Read(selected.Request, new("Windows accessibility", access.Text, Number: access.Number,
                EnabledButton: access.EnabledButton), context.Previous, terminal) with { Link = selected.BrowserUrl };

        if (selected.Request.Intent == QuickIntent.EnabledControl)
            throw new SourceException("Select a button exposed through Windows accessibility.");
        if (!DesktopTargets.OnScreens(bounds)) throw new SourceException("Bring the selected area onto a connected display.");
        if (window is not null && DesktopTargets.IsCovered(window, bounds, windows) ||
            window is null && windows.Any(frame => frame.ProcessId == Environment.ProcessId && !frame.Minimised && frame.Bounds.IntersectsWith(bounds)))
            throw new SourceException("The selection is covered. Bring it into view to continue.");

        token.ThrowIfCancellationRequested();
        using var bitmap = Capture(bounds);
        var fingerprint = Fingerprint(bitmap);
        if (fingerprint is null) throw new SourceException("The selection is blank or protected.");
        string text;
        try { text = await VisualSources.Recognize(bitmap, token); }
        catch (SourceException) when (selected.Request.Intent is QuickIntent.Meaningful or QuickIntent.AnyChange) { text = ""; }
        return QuickChanges.Read(selected.Request, new(QuickChanges.VisibleScreen, text, fingerprint), context.Previous, terminal)
            with { Link = selected.BrowserUrl };
    }

    private static bool SamePage(SmartSelection selected, DesktopWindow current, BrowserLocation? location)
    {
        if (location is not null)
        {
            if (selected.BrowserKey is not null) return selected.BrowserKey == location.Key;
            if (selected.BrowserUrl is not null) return selected.BrowserUrl == location.PublicUrl;
        }
        return string.Equals(selected.Window?.Title, current.Title.Trim(), StringComparison.Ordinal);
    }

    private static bool IsUsable(AccessibleContent access, QuickIntent intent, bool terminal) => intent switch
    {
        QuickIntent.EnabledControl => access.EnabledButton.HasValue,
        QuickIntent.AtLeast or QuickIntent.NumberChanged => access.Number.HasValue,
        _ => !string.IsNullOrWhiteSpace(access.Text) && (!terminal || access.Text.Contains('\n'))
    };

    private static Drawing.Bitmap Capture(Drawing.Rectangle bounds)
    {
        if (bounds.Width < 8 || bounds.Height < 8 || bounds.Width > 10000 || bounds.Height > 8500)
            throw new SourceException("Resize the window or select a smaller area.");
        var scale = Math.Min(1.0, Math.Min(1680d / bounds.Width, 1050d / bounds.Height));
        var bitmap = new Drawing.Bitmap(Math.Max(8, (int)Math.Round(bounds.Width * scale)),
            Math.Max(8, (int)Math.Round(bounds.Height * scale)), System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        var desktop = GetDC(0);
        if (desktop == 0) { bitmap.Dispose(); throw new SourceException("Windows could not read the selected area."); }
        try
        {
            using var graphics = Drawing.Graphics.FromImage(bitmap);
            var destination = graphics.GetHdc();
            try
            {
                SetStretchBltMode(destination, 4);
                if (!StretchBlt(destination, 0, 0, bitmap.Width, bitmap.Height, desktop, bounds.Left, bounds.Top,
                    bounds.Width, bounds.Height, 0x00CC0020))
                    throw new SourceException("Windows could not capture the selected area.");
            }
            finally { graphics.ReleaseHdc(destination); }
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
        finally { ReleaseDC(0, desktop); }
    }

    private static ulong? Fingerprint(Drawing.Bitmap bitmap)
    {
        using var sample = new Drawing.Bitmap(bitmap, 9, 8);
        var pixels = new int[72];
        for (var y = 0; y < 8; y++)
            for (var x = 0; x < 9; x++)
            {
                var pixel = sample.GetPixel(x, y);
                pixels[y * 9 + x] = (pixel.R * 3 + pixel.G * 6 + pixel.B) / 10;
            }
        if (pixels.Max() < 6) return null;
        ulong hash = 0;
        for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
                if (pixels[y * 9 + x] > pixels[y * 9 + x + 1] + 3)
                    hash |= 1ul << (y * 8 + x);
        return hash;
    }

    public static SmartSelection? Read(Source source)
    {
        if (source.Kind != SourceKind.Screen || source.Mode != QuickRequest.SourceMode) return null;
        try { return WatchStore.Decode<SmartSelection>(source.Extra); }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException) { return null; }
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(nint destination, int x, int y, int width, int height,
        nint source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, uint operation);
}

