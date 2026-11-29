using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Watch.Desktop;

internal sealed class QuickPicker
{
    private readonly List<SelectionSurface> surfaces = [];
    private readonly IReadOnlyList<DesktopWindow> windows = DesktopTargets.Windows();
    private readonly TaskCompletionSource<PickedArea?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Drawing.Point? beginning;
    private bool wholeWindow;
    private bool finished;

    public Task<PickedArea?> Pick(bool inspectable)
    {
        var screens = Forms.Screen.AllScreens;
        if (screens.Length == 0) return Task.FromResult<PickedArea?>(null);
        var active = Forms.Screen.FromPoint(Forms.Cursor.Position).DeviceName;
        foreach (var screen in screens.OrderBy(screen => screen.DeviceName == active))
            surfaces.Add(new SelectionSurface(this, screen, inspectable));
        foreach (var surface in surfaces) surface.Show();
        surfaces[^1].Activate();
        return result.Task;
    }

    private void Begin(SelectionSurface surface, MouseButtonEventArgs e)
    {
        var point = CurrentPoint(surface, e.GetPosition(surface));
        beginning = point;
        surface.CaptureMouse();
        Update(point);
        e.Handled = true;
    }

    private void Move(SelectionSurface surface, MouseEventArgs e) => Update(CurrentPoint(surface, e.GetPosition(surface)));

    private void Release(SelectionSurface surface, MouseButtonEventArgs e)
    {
        if (beginning is not { } start) return;
        beginning = null;
        surface.ReleaseMouseCapture();
        var end = CurrentPoint(surface, e.GetPosition(surface));
        var region = Between(start, end);
        if (wholeWindow || region.Width < 8 || region.Height < 8)
        {
            SelectWindow(end);
            return;
        }
        var center = new Drawing.Point(region.Left + region.Width / 2, region.Top + region.Height / 2);
        // A selection that spans unrelated windows stays a fixed selection.
        var candidate = DesktopTargets.At(windows, center);
        var attached = candidate?.Bounds.Contains(region) == true ? candidate : null;
        Complete(region, attached, false);
    }

    private void SelectWindow(Drawing.Point point)
    {
        var window = DesktopTargets.At(windows, point);
        if (window is null) return;
        var area = Drawing.Rectangle.Intersect(window.Bounds, Forms.SystemInformation.VirtualScreen);
        Complete(area, window, true);
    }

    private void Complete(Drawing.Rectangle area, DesktopWindow? window, bool whole)
    {
        if (!DesktopTargets.OnScreens(area) || area.Width is < 8 or > 10000 || area.Height is < 8 or > 8500)
        {
            foreach (var surface in surfaces) surface.Hint("Select an area on the screen   ·   Esc cancels");
            return;
        }
        Finish(new(area, window, whole, DesktopTargets.Displays(area),
            window is null ? DesktopTargets.Footprint(windows, area) : null));
    }

    public void Cancel() => Finish(null);

    private void Finish(PickedArea? value)
    {
        if (finished) return;
        finished = true;
        foreach (var surface in surfaces.ToArray()) surface.Close();
        surfaces.Clear();
        result.TrySetResult(value);
    }

    private void Update(Drawing.Point point)
    {
        var window = DesktopTargets.At(windows, point);
        var area = beginning is { } start && !wholeWindow ? Between(start, point) : wholeWindow ? window?.Bounds : null;
        foreach (var surface in surfaces) surface.Draw(area);
    }

    private static Drawing.Point CurrentPoint(Window window, Point local)
    {
        var physical = window.PointToScreen(local);
        return new((int)Math.Round(physical.X), (int)Math.Round(physical.Y));
    }

    private static Drawing.Rectangle Between(Drawing.Point a, Drawing.Point b) =>
        Drawing.Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    private sealed class SelectionSurface : Window
    {
        private readonly Forms.Screen screen;
        private readonly SelectionCanvas canvas;
        private readonly TextBlock hint;

        public SelectionSurface(QuickPicker picker, Forms.Screen screen, bool inspectable)
        {
            this.screen = screen;
            Title = "WATCH Selection";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = inspectable;
            ShowActivated = false;
            Topmost = true;
            Cursor = Cursors.Cross;
            Width = 150;
            Height = 150;

            var grid = new Grid { Background = Brushes.Transparent };
            canvas = new SelectionCanvas();
            grid.Children.Add(canvas);
            hint = new TextBlock { Foreground = Brushes.White, FontFamily = Ui.Font, FontSize = 14 };
            Hint("Drag to select an area   ·   Click a window to watch it   ·   Esc cancels");
            var label = new Border
            {
                Background = Ui.Paint("#101010"), BorderBrush = Ui.Paint("#505050"), BorderThickness = new(1),
                CornerRadius = new(8), Padding = new(14, 9, 14, 9), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 23, 0, 0), IsHitTestVisible = false, Child = hint
            };
            grid.Children.Add(label);
            Content = grid;
            SourceInitialized += (_, _) =>
            {
                var bounds = screen.Bounds;
                var handle = new WindowInteropHelper(this).Handle;
                Native.Region(handle, bounds.X, bounds.Y, bounds.Width, bounds.Height);
                if (!inspectable) Native.Exclude(handle);
            };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { picker.Cancel(); e.Handled = true; }
                else if (e.Key == Key.W)
                {
                    picker.wholeWindow = !picker.wholeWindow;
                    var mode = picker.wholeWindow ? "Click the highlighted window   ·   W selects an area   ·   Esc cancels"
                        : "Drag to select an area   ·   Click a window to watch it   ·   Esc cancels";
                    foreach (var surface in picker.surfaces) surface.Hint(mode);
                    picker.Update(Forms.Cursor.Position);
                    e.Handled = true;
                }
            };
            PreviewMouseLeftButtonDown += (_, e) => picker.Begin(this, e);
            PreviewMouseMove += (_, e) => picker.Move(this, e);
            PreviewMouseLeftButtonUp += (_, e) => picker.Release(this, e);
            Closed += (_, _) => { if (!picker.finished) picker.Cancel(); };
        }

        public void Hint(string text) { hint.Text = text; AutomationProperties.SetName(this, text); }

        public void Draw(Drawing.Rectangle? region)
        {
            Rect? local = null;
            if (region is { } selection && selection.Width > 0 && selection.Height > 0 && screen.Bounds.IntersectsWith(selection))
            {
                var start = PointFromScreen(new Point(selection.Left, selection.Top));
                var end = PointFromScreen(new Point(selection.Right, selection.Bottom));
                local = new Rect(start, end);
            }
            canvas.Selected = local;
            canvas.InvalidateVisual();
        }
    }

    private sealed class SelectionCanvas : FrameworkElement
    {
        private static readonly Brush Dim = new SolidColorBrush(Color.FromArgb(87, 0, 0, 0));
        private static readonly Pen Outline = new(Brushes.White, 1.6);
        public Rect? Selected { get; set; }

        protected override void OnRender(DrawingContext drawing)
        {
            var area = new Rect(RenderSize);
            if (Selected is not { } selected)
            {
                drawing.DrawRectangle(Dim, null, area);
                return;
            }
            var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(area), new RectangleGeometry(selected));
            drawing.DrawGeometry(Dim, null, outside);
            drawing.DrawRectangle(Brushes.Transparent, Outline, selected);
        }
    }
}

