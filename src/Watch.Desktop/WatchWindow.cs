using System.Windows.Interop;

namespace Watch.Desktop;

internal class WatchWindow : Window
{
    private readonly WatchApp app;

    public WatchWindow(WatchApp app)
    {
        this.app = app;
        UseLayoutRounding = true;
        RefreshTheme();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        RefreshTheme();
    }

    public void RefreshTheme()
    {
        Background = app.Palette.Canvas;
        if (new WindowInteropHelper(this).Handle is var handle && handle != 0)
            Native.TitleTheme(handle, app.Palette.Dark);
    }
}
