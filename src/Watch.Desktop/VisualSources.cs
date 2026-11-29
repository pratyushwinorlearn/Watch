using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Watch.Desktop;

internal sealed class VisualSources(Func<Drawing.Rectangle, bool> covered, Func<bool> changingDesktop, QuickSources quick) : ISourceAdapter
{
    public IReadOnlyCollection<SourceKind> Kinds { get; } = [SourceKind.Screen];

    public async Task<Observation> Check(CheckContext context, CancellationToken token)
    {
        var source = context.Config.Source;
        if (source.Mode == QuickRequest.SourceMode) return await quick.Check(context, token);
        var region = CaptureRegion.Parse(source.Target);
        var bounds = new Drawing.Rectangle(region.X, region.Y, region.Width, region.Height);
        if (changingDesktop() || !Native.InteractiveDesktop() || covered(bounds))
            throw new SourceException("The region is unavailable. Unlock Windows or move WATCH away from it.");
        var device = Forms.Screen.AllScreens.FirstOrDefault(screen => screen.Bounds.Contains(bounds));
        if (device is null || (source.Extra.Length > 0 && source.Extra != Signature(device)))
            throw new SourceException("The display changed. Select the region again.");
        using var bitmap = new Drawing.Bitmap(region.Width, region.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(region.X, region.Y, 0, 0, bounds.Size, Drawing.CopyPixelOperation.SourceCopy);
        var sample = Sample(bitmap);
        if (sample.All(value => value < 3))
            throw new SourceException("The region is blank or protected.");
        if (source.Mode == "Visual change")
        {
            var previous = context.Previous;
            var oldSample = previous?.Detail is { } old ? Convert.FromBase64String(old) : null;
            if (oldSample is null || oldSample.Length != sample.Length)
                return new("Visual baseline", 0, Identity: Guid.NewGuid().ToString("N"), Detail: Convert.ToBase64String(sample));
            var change = sample.Zip(oldSample, (current, old) => Math.Abs(current - old)).Average() / 255 * 100;
            return Observation.Numeric(change, "% difference") with
            {
                Identity = change >= 2.0 ? Guid.NewGuid().ToString("N") : previous!.Identity,
                Detail = change >= 2.0 ? Convert.ToBase64String(sample) : previous!.Detail
            };
        }
        var recognized = await Recognize(bitmap, token);
        if (source.Mode == "OCR text") return FileSources.TextValue(recognized);
        var number = ValueParsing.Price(recognized);
        return Observation.Numeric(number);
    }

    internal static async Task<string> Recognize(Drawing.Bitmap bitmap, CancellationToken token)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages() ?? throw new SourceException("Install a Windows OCR language pack for this account.");
        using var stream = new InMemoryRandomAccessStream();
        using var png = new MemoryStream();
        bitmap.Save(png, ImageFormat.Png);
        using var writer = new DataWriter(stream);
        writer.WriteBytes(png.ToArray());
        await writer.StoreAsync();
        writer.DetachStream();
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var image = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        token.ThrowIfCancellationRequested();
        var result = await engine.RecognizeAsync(image);
        token.ThrowIfCancellationRequested();
        return string.Join('\n', result.Lines.Select(line => line.Text));
    }

    private static byte[] Sample(Drawing.Bitmap bitmap)
    {
        using var scaled = new Drawing.Bitmap(bitmap, new Drawing.Size(32, 24));
        var buffer = new byte[32 * 24 * 3];
        for (var y = 0; y < 24; y++)
            for (var x = 0; x < 32; x++)
            {
                var color = scaled.GetPixel(x, y);
                var offset = (y * 32 + x) * 3;
                buffer[offset] = color.R;
                buffer[offset + 1] = color.G;
                buffer[offset + 2] = color.B;
            }
        return buffer;
    }

    public static string Signature(Forms.Screen screen) =>
        $"{screen.DeviceName}|{screen.Bounds.X},{screen.Bounds.Y},{screen.Bounds.Width},{screen.Bounds.Height}";
}

internal sealed class RegionPicker : Window
{
    private readonly Canvas canvas = new();
    private readonly Border rectangle = new() { BorderBrush = Brushes.White, BorderThickness = new(2), Background = new SolidColorBrush(Color.FromArgb(35, 255, 255, 255)) };
    private Point? origin;
    public CaptureRegion? Selected { get; private set; }
    public string DisplaySignature { get; }

    public RegionPicker()
    {
        var screen = Forms.Screen.FromPoint(Forms.Cursor.Position);
        DisplaySignature = VisualSources.Signature(screen);
        Title = "Select a region";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(92, 0, 0, 0));
        ShowInTaskbar = false;
        Topmost = true;
        Cursor = Cursors.Cross;
        canvas.Background = Brushes.Transparent;
        canvas.Children.Add(rectangle);
        var label = new Border
        {
            Background = Brushes.Black, CornerRadius = new(6), Padding = new(16, 10, 16, 10), IsHitTestVisible = false,
            Child = new TextBlock { Text = "Drag around the content to monitor   ·   Esc to cancel", Foreground = Brushes.White, FontSize = 15 }
        };
        Canvas.SetTop(label, 24);
        Canvas.SetLeft(label, 24);
        canvas.Children.Add(label);
        Content = canvas;
        SourceInitialized += (_, _) =>
        {
            var bounds = screen.Bounds;
            var handle = new WindowInteropHelper(this).Handle;
            Native.Region(handle, bounds.X, bounds.Y, bounds.Width, bounds.Height);
            Native.Exclude(handle);
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        MouseLeftButtonDown += (_, e) =>
        {
            origin = e.GetPosition(canvas);
            _ = CaptureMouse();
        };
        MouseMove += (_, e) =>
        {
            if (origin is not { } start) return;
            var point = e.GetPosition(canvas);
            Canvas.SetLeft(rectangle, Math.Min(start.X, point.X));
            Canvas.SetTop(rectangle, Math.Min(start.Y, point.Y));
            rectangle.Width = Math.Abs(point.X - start.X);
            rectangle.Height = Math.Abs(point.Y - start.Y);
        };
        MouseLeftButtonUp += (_, e) =>
        {
            if (origin is not { } start) return;
            var position = e.GetPosition(canvas);
            origin = null;
            ReleaseMouseCapture();
            var first = canvas.PointToScreen(start);
            var last = canvas.PointToScreen(position);
            var x = (int)Math.Min(first.X, last.X);
            var y = (int)Math.Min(first.Y, last.Y);
            var region = Drawing.Rectangle.Intersect(screen.Bounds, new Drawing.Rectangle(x, y,
                (int)Math.Abs(first.X - last.X), (int)Math.Abs(first.Y - last.Y)));
            if (region.Width is < 8 or > 2560 || region.Height is < 8 or > 1600) return;
            Selected = new(region.X, region.Y, region.Width, region.Height);
            DialogResult = true;
        };
    }
}

