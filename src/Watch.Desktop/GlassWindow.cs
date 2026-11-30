using System.Windows.Shell;

namespace Watch.Desktop;

internal class GlassWindow : Window
{
    private readonly WatchApp app;
    private Border? pane;

    public GlassWindow(WatchApp app)
    {
        this.app = app;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 31,
            ResizeBorderThickness = new Thickness(5),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });
    }

    internal void Present(UIElement content, bool minimize = false)
    {
        var ui = app.Palette;
        var shell = new DockPanel();
        var caption = new DockPanel { Height = 31, Margin = new Thickness(12, 4, 5, 0), LastChildFill = true };
        var actions = Ui.Horizontal();
        if (minimize) AddCaptionButton("Minimize", "minimize", () => SystemCommands.MinimizeWindow(this));
        AddCaptionButton("Close window", "close", Close);
        DockPanel.SetDock(actions, Dock.Right);
        caption.Children.Add(actions);
        caption.Children.Add(new Border { Background = Brushes.Transparent });
        DockPanel.SetDock(caption, Dock.Top);
        shell.Children.Add(caption);
        shell.Children.Add(content);
        pane = new Border { Child = shell, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1) };
        Content = pane;
        RefreshGlass();

        void AddCaptionButton(string label, string icon, Action action)
        {
            var button = ui.Button(label, action, icon, ghost: true, onlyIcon: true);
            button.MinHeight = 25;
            button.Height = 25;
            button.Width = 33;
            button.Padding = new Thickness(5, 2, 5, 2);
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            actions.Children.Add(button);
        }
    }

    public void RefreshGlass()
    {
        if (pane is not null) GlassSurface.Apply(pane, app.Palette, app.Preferences.Glass);
    }
}

internal static class GlassSurface
{
    public static void Apply(Border pane, Ui ui, bool enabled, byte opacity = 184)
    {
        var glass = enabled && Native.Transparency;
        pane.Background = glass
            ? Gradient(
                ui.Dark ? Color.FromArgb(opacity, 22, 45, 59) : Color.FromArgb(opacity, 243, 251, 255),
                ui.Dark ? Color.FromArgb((byte)(opacity + 26), 8, 18, 29) : Color.FromArgb((byte)(opacity + 26), 219, 233, 245),
                112)
            : ui.Canvas;
        pane.BorderBrush = glass
            ? Gradient(
                ui.Dark ? Color.FromArgb(168, 220, 246, 253) : Colors.White,
                ui.Dark ? Color.FromArgb(62, 190, 228, 239) : Color.FromArgb(126, 96, 123, 139),
                142)
            : ui.Line;
    }

    private static Brush Gradient(Color first, Color last, double angle)
    {
        var brush = new LinearGradientBrush(first, last, angle);
        brush.Freeze();
        return brush;
    }
}
