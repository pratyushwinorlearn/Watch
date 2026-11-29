using System.Windows.Input;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Watch.Desktop;

internal sealed class QuickToolbar : Window
{
    private readonly WatchApp app;
    private readonly PickedArea picked;
    private readonly Border frame;
    private readonly TextBox instructions;
    private readonly TextBlock hint;
    private readonly Button watch;
    private readonly Func<QuickRequest, Task> create;
    private QuickRequest? suggested;
    private bool saving;
    private Ui Ui => app.Palette;

    public QuickToolbar(WatchApp app, PickedArea picked, Func<QuickRequest, Task> create)
    {
        this.app = app;
        this.picked = picked;
        this.create = create;
        Title = "WATCH This";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = app.IsolatedProfile;
        ShowActivated = true;
        Topmost = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = 415;
        SizeToContent = SizeToContent.Height;
        UseLayoutRounding = true;
        frame = new Border { Padding = new(10, 9, 10, 9), BorderThickness = new(1) };
        var root = new StackPanel();
        var actions = new Grid();
        actions.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        actions.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        watch = Ui.Button("Watch this", () => _ = Submit(), "eye", primary: true);
        Ui.Cell(actions, watch, 0);

        instructions = Ui.Input("Optional instructions");
        instructions.MaxLength = 220;
        var placeholder = Ui.Text("Tell me when…", 13, Ui.Muted);
        placeholder.IsHitTestVisible = false;
        placeholder.Margin = new(10, 0, 4, 0);
        var entry = new Grid { Margin = new(7, 0, 6, 0) };
        entry.Children.Add(instructions);
        entry.Children.Add(placeholder);
        instructions.TextChanged += (_, _) =>
        {
            placeholder.Visibility = instructions.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (suggested is null) return;
            suggested = null;
            Hint(DefaultHint());
        };
        Ui.Cell(actions, entry, 1);
        Ui.Cell(actions, Ui.Button("Cancel", Close, "close", ghost: true, onlyIcon: true), 2);
        root.Children.Add(actions);
        hint = Ui.Text(DefaultHint(), 11, Ui.Muted, wrap: true);
        Ui.Add(root, hint, 2, 6, 2, 0);
        frame.Child = root;
        Content = frame;

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (!app.IsolatedProfile) Native.Exclude(handle);
            var glass = Native.Glass(handle, Ui.Dark, app.Preferences.Glass);
            if (PresentationSource.FromVisual(this) is HwndSource source && source.CompositionTarget is { } composition)
                composition.BackgroundColor = glass ? Colors.Transparent : Ui.Dark ? Color.FromRgb(25, 25, 25) : Colors.WhiteSmoke;
            var tint = Ui.Dark ? Color.FromArgb(138, 16, 16, 16) : Color.FromArgb(145, 255, 255, 255);
            frame.Background = glass ? new SolidColorBrush(tint) : Ui.Canvas;
            frame.BorderBrush = glass ? Ui.StrongLine : Ui.Line;
            PositionWindow();
        };
        Loaded += (_, _) => { PositionWindow(); watch.Focus(); };
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(PositionWindow);
        SizeChanged += (_, _) => { if (IsLoaded) PositionWindow(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Enter) { _ = Submit(); e.Handled = true; }
        };
    }

    private string DefaultHint() => picked.WholeWindow ? DesktopTargets.Label(DesktopTargets.Describe(picked.Window))
        : picked.Window is not null ? "Selected area in " + DesktopTargets.Label(DesktopTargets.Describe(picked.Window))
        : "Selected screen area";

    private void PositionWindow()
    {
        var anchor = new System.Drawing.Point(picked.Bounds.Right - 1, picked.Bounds.Bottom - 1);
        var area = Forms.Screen.FromPoint(anchor).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var width = (int)Math.Ceiling((ActualWidth > 10 ? ActualWidth : Width) * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(Math.Max(69, ActualHeight) * dpi.DpiScaleY);
        var left = Math.Clamp(picked.Bounds.Right - width, area.Left + 8, Math.Max(area.Left + 8, area.Right - width - 8));
        var below = picked.Bounds.Bottom + 10;
        var above = picked.Bounds.Top - height - 10;
        var desired = below + height <= area.Bottom - 8 ? below : above >= area.Top + 8 ? above : area.Bottom - height - 8;
        var top = Math.Clamp(desired, area.Top + 8, Math.Max(area.Top + 8, area.Bottom - height - 8));
        Native.Position(new WindowInteropHelper(this).Handle, left, top);
    }

    private void Hint(string value, bool error = false)
    {
        hint.Text = value;
        hint.Foreground = error ? Ui.Failure : Ui.Muted;
    }

    private async Task Submit()
    {
        if (saving) return;
        var interpreted = suggested ?? QuickRequest.Parse(instructions.Text);
        if (interpreted is null)
        {
            suggested = new QuickRequest(QuickIntent.Meaningful);
            Hint("WATCH can’t match that instruction. Click Watch this again to watch for meaningful changes, or edit your instruction.", true);
            return;
        }
        saving = true;
        watch.IsEnabled = false;
        instructions.IsEnabled = false;
        Hide();
        try
        {
            await create(interpreted);
            Close();
        }
        catch (OperationCanceledException) { Close(); }
        catch (Exception error)
        {
            Hint(error is ArgumentException or SourceException ? error.Message : "WATCH could not start this watch. Try selecting the content again.", true);
            Show();
            Activate();
            watch.IsEnabled = true;
            instructions.IsEnabled = true;
            saving = false;
        }
    }
}

