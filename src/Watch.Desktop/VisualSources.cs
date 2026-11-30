using System.Drawing.Imaging;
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
