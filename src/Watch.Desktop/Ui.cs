using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Shapes;

namespace Watch.Desktop;

internal sealed class Ui(bool dark, bool highContrast = false)
{
    private static readonly ControlTemplate ComboTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type ComboBox}">
          <Grid>
            <ToggleButton Focusable="False" ClickMode="Press"
                          IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}"
                          Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}">
              <ToggleButton.Template>
                <ControlTemplate TargetType="{x:Type ToggleButton}">
                  <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" CornerRadius="5" />
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter IsHitTestVisible="False" Margin="10,0,28,0" VerticalAlignment="Center"
                              Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}" />
            <Path IsHitTestVisible="False" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,11,0"
                  Data="M 0,0 L 4,4 L 8,0" Stroke="{TemplateBinding Foreground}" StrokeThickness="1.3" />
            <Popup x:Name="PART_Popup" Placement="Bottom" Focusable="False" IsOpen="{TemplateBinding IsDropDownOpen}"
                   AllowsTransparency="True" PopupAnimation="None">
              <Border MinWidth="{TemplateBinding ActualWidth}" MaxHeight="{TemplateBinding MaxDropDownHeight}"
                      Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                      BorderThickness="1" Margin="0,3,0,1" Padding="2" CornerRadius="5">
                <ScrollViewer CanContentScroll="True" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled">
                  <ItemsPresenter KeyboardNavigation.DirectionalNavigation="Contained" />
                </ScrollViewer>
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsKeyboardFocusWithin" Value="True">
              <Setter Property="BorderBrush" Value="{Binding Foreground, RelativeSource={RelativeSource Self}}" />
            </Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5" /></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private static readonly ControlTemplate ComboItemTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type ComboBoxItem}">
          <Border x:Name="Item" Background="{TemplateBinding Background}" CornerRadius="3" Padding="{TemplateBinding Padding}">
            <ContentPresenter VerticalAlignment="Center" />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsHighlighted" Value="True">
              <Setter TargetName="Item" Property="BorderThickness" Value="1" />
              <Setter TargetName="Item" Property="BorderBrush" Value="{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}" />
              <Setter TargetName="Item" Property="Padding" Value="7,5" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    public bool Dark { get; } = dark;
    public bool HighContrast { get; } = highContrast;
    public Brush Canvas { get; } = highContrast ? SystemColors.WindowBrush : Paint(dark ? "#151515" : "#FFFFFF");
    public Brush Rail { get; } = highContrast ? SystemColors.WindowBrush : Paint(dark ? "#13D7F2FC" : "#30FFFFFF");
    public Brush Inset { get; } = highContrast ? SystemColors.WindowBrush : Paint(dark ? "#36242E34" : "#59FFFFFF");
    public Brush Panel { get; } = highContrast ? SystemColors.WindowBrush : Paint(dark ? "#202020" : "#FAFAF9");
    public Brush Ink { get; } = highContrast ? SystemColors.WindowTextBrush : Paint(dark ? "#F5F5F5" : "#101010");
    public Brush Muted { get; } = highContrast ? SystemColors.WindowTextBrush : Paint(dark ? "#CAD3D7" : "#485359");
    public Brush Line { get; } = highContrast ? SystemColors.WindowTextBrush : Paint(dark ? "#35E6F7FF" : "#2E233A43");
    public Brush StrongLine { get; } = highContrast ? SystemColors.WindowTextBrush : Paint(dark ? "#68DCEDF2" : "#5F384E56");
    public Brush Hover { get; } = highContrast ? SystemColors.WindowBrush : Paint(dark ? "#29E6F7FF" : "#80FFFFFF");
    public Brush Success { get; } = highContrast ? SystemColors.WindowTextBrush : Paint(dark ? "#22C55E" : "#16783A");
    public Brush Failure { get; } = highContrast ? SystemColors.WindowTextBrush : Paint(dark ? "#EF4444" : "#B42324");
    public static FontFamily Font { get; } = new("Segoe UI Variable Text, Segoe UI");
    public static Brush Paint(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    public static Thickness Gap(double left = 0, double top = 0, double right = 0, double bottom = 0) => new(left, top, right, bottom);

    public TextBlock Text(string text, double size = 13, Brush? color = null, bool bold = false, bool wrap = false) =>
        new() { Text = text, FontSize = size, Foreground = color ?? Ink, FontFamily = Font,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center };

    public FrameworkElement Icon(string name, double size = 18, Brush? color = null)
    {
        var data = name switch
        {
            "eye" => "M2,12 C6,5 10,4 12,4 C16,4 20,8 22,12 C18,19 14,20 12,20 C8,20 4,16 2,12 M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12",
            "overview" => "M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z",
            "list" => "M8,5 H21 M8,12 H21 M8,19 H21 M3,5 H4 M3,12 H4 M3,19 H4",
            "history" => "M3,11 A9,9 0 1 1 5,18 M3,5 V11 H9 M12,7 V12 L16,14",
            "bell" => "M18,8 C18,4 15,3 12,3 C9,3 6,4 6,8 C6,15 4,15 3,18 H21 C20,15 18,15 18,8 M10,21 H14",
            "plug" => "M8,3 V8 M16,3 V8 M6,8 H18 V12 A6,6 0 0 1 6,12 Z M12,18 V22",
            "settings" => "M10,3 H14 L15,6 L18,7 L21,9 V15 L18,17 L15,18 L14,21 H10 L9,18 L6,17 L3,15 V9 L6,7 L9,6 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12",
            "plus" => "M12,4 V20 M4,12 H20",
            "phone" => "M7,2 H17 V22 H7 Z M10,18 H14",
            "refresh" => "M20,11 A8,8 0 1 0 18,17 M20,5 V11 H14",
            "pause" => "M9,5 V19 M15,5 V19",
            "stop" => "M6,6 H18 V18 H6 Z",
            "play" => "M8,4 L20,12 L8,20 Z",
            "check" => "M4,12 L10,18 L21,6",
            "warning" => "M12,3 L22,20 H2 Z M12,9 V13 M12,16 H12.1",
            "upRight" => "M7,17 L17,7 M7,7 H17 V17",
            "right" => "M9,5 L16,12 L9,19",
            "down" => "M5,9 L12,16 L19,9",
            "close" => "M6,6 L18,18 M18,6 L6,18",
            "minimize" => "M5,15 H19",
            "file" => "M6,3 H15 L20,8 V21 H6 Z M14,3 V9 H20 M9,13 H17 M9,16 H17",
            "globe" => "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M3,12 H21 M12,3 C7,8 7,16 12,21 C17,16 17,8 12,3",
            "display" => "M3,4 H21 V17 H3 Z M8,21 H16 M12,17 V21",
            "activity" => "M2,12 H7 L10,5 L14,19 L17,12 H22",
            "search" => "M16,10 A6,6 0 1 1 4,10 A6,6 0 1 1 16,10 M14.5,14.5 L21,21",
            "folder" => "M3,6 H10 L12,9 H21 V19 H3 Z",
            _ => "M3,12 H21 M12,3 V21"
        };
        return new Viewbox
        {
            Width = size, Height = size, Stretch = Stretch.Uniform, IsHitTestVisible = false,
            Child = new Canvas
            {
                Width = 24, Height = 24,
                Children = { new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Stroke = color ?? Ink, StrokeThickness = 1.65,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round } }
            }
        };
    }

    public Button Button(string label, Action action, string? icon = null, bool primary = false, bool ghost = false,
        bool selected = false, bool onlyIcon = false)
    {
        var foreground = primary ? Canvas : Ink;
        var button = new Button
        {
            FontFamily = Font, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = foreground,
            Background = primary ? Ink : selected ? Hover : ghost ? Brushes.Transparent : Inset,
            BorderBrush = primary || selected || ghost ? Brushes.Transparent : StrongLine,
            BorderThickness = new Thickness(1), Padding = new Thickness(onlyIcon ? 7 : 12, 6, onlyIcon ? 7 : 12, 6),
            MinHeight = 34, Cursor = Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = onlyIcon ? label : null
        };
        AutomationProperties.SetName(button, label);
        if (icon is null) button.Content = label;
        else
        {
            var content = Horizontal();
            content.Children.Add(Icon(icon, 17, foreground));
            if (!onlyIcon)
            {
                var caption = Text(label, 13, foreground, true);
                caption.Margin = Gap(8);
                content.Children.Add(caption);
            }
            button.Content = content;
        }
        var frame = new FrameworkElementFactory(typeof(Border), "Frame");
        frame.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        frame.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetBinding(FrameworkElement.MarginProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        presenter.SetBinding(FrameworkElement.HorizontalAlignmentProperty, new System.Windows.Data.Binding("HorizontalContentAlignment") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        frame.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = frame };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BackgroundProperty, primary ? Paint(Dark ? "#CFCFCF" : "#343434") : Hover, "Frame"));
        template.Triggers.Add(over);
        var keyboard = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        keyboard.Setters.Add(new Setter(Border.BorderBrushProperty, primary ? Muted : Ink, "Frame"));
        template.Triggers.Add(keyboard);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.48, "Frame"));
        template.Triggers.Add(disabled);
        button.Template = template;
        button.Click += (_, _) => action();
        return button;
    }

    public TextBox Input(string label, string text = "")
    {
        var field = new TextBox { Text = text, Padding = new(10, 6, 10, 6), MinHeight = 34,
            FontFamily = Font, FontSize = 13, Background = Inset, Foreground = Ink, CaretBrush = Ink,
            BorderBrush = StrongLine, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(field, label);
        return field;
    }

    public PasswordBox Password(string label)
    {
        var field = new PasswordBox { Padding = new(10, 6, 10, 6), MinHeight = 34, FontFamily = Font, FontSize = 13,
            Background = Inset, Foreground = Ink, CaretBrush = Ink, BorderBrush = StrongLine };
        AutomationProperties.SetName(field, label);
        return field;
    }

    public ComboBox Combo<T>(string label, IEnumerable<T> items, object? selected = null)
    {
        var combo = new ComboBox { ItemsSource = items, SelectedItem = selected, MinHeight = 34, FontFamily = Font, FontSize = 13,
            Padding = new(8, 5, 8, 5), Background = Canvas, Foreground = Ink, BorderBrush = StrongLine, Template = ComboTemplate };
        var itemStyle = new Style(typeof(ComboBoxItem));
        itemStyle.Setters.Add(new Setter(Control.TemplateProperty, ComboItemTemplate));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Canvas));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Ink));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
        combo.ItemContainerStyle = itemStyle;
        if (combo.SelectedIndex < 0) combo.SelectedIndex = 0;
        AutomationProperties.SetName(combo, label);
        return combo;
    }

    public CheckBox Check(string label, bool value) => new()
    {
        Content = label, IsChecked = value, FontFamily = Font, FontSize = 13, Foreground = Ink,
        Margin = Gap(0, 4, 14, 5), VerticalContentAlignment = VerticalAlignment.Center
    };

    public StackPanel Field(string label, FrameworkElement input, string? hint = null)
    {
        var panel = new StackPanel { Margin = Gap(0, 0, 0, 13) };
        var caption = Text(label, 12, Ink, true);
        caption.Margin = Gap(0, 0, 0, 5);
        panel.Children.Add(caption);
        panel.Children.Add(input);
        if (hint is not null)
        {
            var note = Text(hint, 12, Muted, wrap: true);
            note.Margin = Gap(0, 5);
            panel.Children.Add(note);
        }
        return panel;
    }

    public Border Surface(UIElement element, double padding = 0, Brush? fill = null) => new()
    {
        Child = element, Background = fill ?? Canvas, BorderBrush = Line, BorderThickness = new(1),
        CornerRadius = new(8), Padding = new(padding)
    };

    public Border Divider(double top = 0, double bottom = 0) => new() { Height = 1, Background = Line, Margin = Gap(0, top, 0, bottom) };
    public static StackPanel Horizontal(double space = 0) => new() { Orientation = Orientation.Horizontal, Margin = Gap(0, space, 0, space) };
    private static readonly ControlTemplate ScrollTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type ScrollBar}">
          <Grid Background="Transparent">
            <Track x:Name="PART_Track" IsDirectionReversed="True">
              <Track.DecreaseRepeatButton>
                <RepeatButton Command="ScrollBar.PageUpCommand" Focusable="False">
                  <RepeatButton.Template><ControlTemplate TargetType="{x:Type RepeatButton}"><Border Background="Transparent" /></ControlTemplate></RepeatButton.Template>
                </RepeatButton>
              </Track.DecreaseRepeatButton>
              <Track.Thumb>
                <Thumb Focusable="False">
                  <Thumb.Template>
                    <ControlTemplate TargetType="{x:Type Thumb}">
                      <Border Background="{Binding Foreground, RelativeSource={RelativeSource AncestorType=ScrollBar}}"
                              CornerRadius="3" Margin="1,0,1,0" />
                    </ControlTemplate>
                  </Thumb.Template>
                </Thumb>
              </Track.Thumb>
              <Track.IncreaseRepeatButton>
                <RepeatButton Command="ScrollBar.PageDownCommand" Focusable="False">
                  <RepeatButton.Template><ControlTemplate TargetType="{x:Type RepeatButton}"><Border Background="Transparent" /></ControlTemplate></RepeatButton.Template>
                </RepeatButton>
              </Track.IncreaseRepeatButton>
            </Track>
          </Grid>
        </ControlTemplate>
        """);

    public static ScrollViewer Scroll(UIElement content)
    {
        var viewer = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (Application.Current is WatchApp app && !app.Palette.HighContrast)
        {
            var style = new Style(typeof(ScrollBar));
            style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 9d));
            style.Setters.Add(new Setter(Control.ForegroundProperty, app.Palette.StrongLine));
            style.Setters.Add(new Setter(Control.TemplateProperty, ScrollTemplate));
            viewer.Resources[typeof(ScrollBar)] = style;
        }
        return viewer;
    }
    public static void Add(Panel panel, UIElement element, double left = 0, double top = 0, double right = 0, double bottom = 0)
    {
        if (element is FrameworkElement view) view.Margin = Gap(left, top, right, bottom);
        panel.Children.Add(element);
    }

    public static void Cell(Grid grid, UIElement element, int column, int row = 0)
    {
        Grid.SetColumn(element, column);
        Grid.SetRow(element, row);
        grid.Children.Add(element);
    }

    public static string IconFor(SourceKind source) => source switch
    {
        SourceKind.Folder => "folder", SourceKind.Screen => "display", SourceKind.Process or SourceKind.System or SourceKind.Training => "activity",
        SourceKind.GitHub or SourceKind.Website or SourceKind.Api => "globe", _ => "file"
    };

    public static string State(WatchState state) => state switch
    {
        WatchState.Satisfied => "Satisfied", WatchState.Unavailable => "Unavailable",
        WatchState.Authentication => "Needs authentication", _ => state.ToString()
    };

    public Brush StateColor(WatchState state) => state switch
    {
        WatchState.Error or WatchState.Unavailable or WatchState.Authentication => Failure,
        WatchState.Completed or WatchState.Satisfied => Success, _ => Muted
    };

    public static bool Motion => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    public static string Time(DateTimeOffset? date, string format = "g") => date?.ToLocalTime().ToString(format) ?? "—";
}

