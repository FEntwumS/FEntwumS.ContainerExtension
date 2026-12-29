using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;

namespace ContainerExtension.Views;

/// <summary>
/// Static helper class containing generic UI builder methods, color palettes,
/// formatting utilities, and shared layout components.
/// </summary>
public static class UIBuilderHelpers
{
    // One brush per role for the whole life of the extension. A change of the host's theme changes the colour in the
    // brush, and Avalonia draws every control that holds it again, so nothing keeps the colours it was built with.
    private static readonly SolidColorBrush FontBrush = new();
    private static readonly SolidColorBrush MutedBrush = new();
    private static readonly SolidColorBrush AccentBrush = new();
    private static readonly SolidColorBrush GreenBrush = new();
    private static readonly SolidColorBrush RedBrush = new();
    private static readonly SolidColorBrush YellowBrush = new();
    private static readonly SolidColorBrush CardBrush = new();
    private static readonly SolidColorBrush BorderLineBrush = new();
    private static readonly SolidColorBrush SubCardBrush = new();
    private static readonly SolidColorBrush AccentFillBrush = new();
    private static readonly SolidColorBrush RedFillBrush = new();
    private static readonly SolidColorBrush OnFillBrush = new();
    private static readonly SolidColorBrush InfoBannerBrush = new();
    private static readonly SolidColorBrush ErrorBannerBrush = new();

    // The colour of a solid brush of the host's current theme. The fallback serves a host without that brush.
    private static Color HostColor(string key, string fallback)
    {
        var app = Application.Current;
        if (app != null && (app.TryGetResource(key, app.ActualThemeVariant, out var resource) || app.TryGetResource(key, out resource))
            && resource is ISolidColorBrush { Color: var color, Opacity: var opacity })
        {
            return new Color((byte)Math.Round(color.A * opacity), color.R, color.G, color.B);
        }
        return Color.Parse(fallback);
    }

    /// <summary>
    /// Takes the colours of the host's current theme into the palette, each text colour made dark or light enough to be
    /// read on every background of the dashboard, and each filled background for the text on it.
    /// </summary>
    public static void InitializeBrushes()
    {
        var window = HostColor("ThemeBackgroundBrush", "#1E1E1E");
        CardBrush.Color = HostColor("ThemeControlLowBrush", "#14808080");
        SubCardBrush.Color = HostColor("ThemeBackgroundBrushOp", "#0D808080");
        BorderLineBrush.Color = HostColor("ThemeBorderLowBrush", "#33808080");

        // The dashboard fills the window with the colour of a sub-card; a dialog leaves the window as it is.
        var dashboard = ReadableColor.Over(SubCardBrush.Color, window);
        var card = ReadableColor.Over(CardBrush.Color, dashboard);
        ReadOnlySpan<Color> backgrounds = [window, dashboard, card, ReadableColor.Over(SubCardBrush.Color, card)];

        var accent = HostColor("ThemeAccentBrush", ContainerExtensionModule.DockerBlueHex);
        var red = HostColor("ErrorBrush", "#D32F2F");
        FontBrush.Color = ReadableColor.Beside(HostColor("ThemeForegroundBrush", "#E0E0E0"), backgrounds);
        MutedBrush.Color = ReadableColor.Beside(HostColor("ThemeForegroundLowBrush", "#B0B0B0"), backgrounds);
        AccentBrush.Color = ReadableColor.Beside(accent, backgrounds);
        RedBrush.Color = ReadableColor.Beside(red, backgrounds);
        // OneWare has a green and an amber for fills alone.
        GreenBrush.Color = ReadableColor.Beside(Color.Parse("#2E9E4F"), backgrounds);
        YellowBrush.Color = ReadableColor.Beside(Color.Parse("#C77F0A"), backgrounds);

        OnFillBrush.Color = HostColor("HighlightForegroundBrush", "#FFFFFF");
        AccentFillBrush.Color = ReadableColor.Beside(ReadableColor.Over(accent, window), OnFillBrush.Color);
        RedFillBrush.Color = ReadableColor.Beside(ReadableColor.Over(red, window), OnFillBrush.Color);
        InfoBannerBrush.Color = Banner("NotificationCardInformationBackgroundBrush", ContainerExtensionModule.DockerBlueHex);
        ErrorBannerBrush.Color = Banner("NotificationCardErrorBackgroundBrush", "#D32F2F");

        Color Banner(string key, string fallback) =>
            ReadableColor.Beside(ReadableColor.Over(HostColor(key, fallback), dashboard), FontBrush.Color);
    }

    public static IBrush FontColor => FontBrush;
    public static IBrush MutedColor => MutedBrush;
    public static IBrush AccentColor => AccentBrush;
    public static IBrush GreenColor => GreenBrush;
    public static IBrush RedColor => RedBrush;
    public static IBrush YellowColor => YellowBrush;
    public static IBrush CardBg => CardBrush;
    public static IBrush BorderColor => BorderLineBrush;
    public static IBrush SubCardBg => SubCardBrush;

    // The background of a button that carries OnFillColor, and that text.
    public static IBrush AccentFill => AccentFillBrush;
    public static IBrush RedFill => RedFillBrush;
    public static IBrush OnFillColor => OnFillBrush;

    // The backgrounds of the status banner, whose text has FontColor.
    public static IBrush InfoBannerBg => InfoBannerBrush;
    public static IBrush ErrorBannerBg => ErrorBannerBrush;

    public static readonly FontFamily MonoFont = new("Cascadia Code, Consolas, Menlo, monospace");

    // Global Constants for Standardized Fonts and Layout Configurations
    public const double TitleFontSize = 20;
    public const double MetricFontSize = 16;
    public const double HeaderFontSize = 13;
    public const double RowHeaderFontSize = 12;
    public const double RowFontSize = 11;

    public static readonly Thickness CardPadding = new(12, 8);
    public static readonly CornerRadius CardCornerRadius = new(6);
    public static readonly CornerRadius InnerCornerRadius = new(4);
    public static readonly CornerRadius PillCornerRadius = new(3);
    public static readonly Thickness HairlineThickness = new(1);
    public static readonly Thickness RowMargin = new(0, 1);
    public static readonly Thickness SubCardPadding = new(12, 10, 12, 10);

    // Row-list overflow and recycle-pool caps (kept identical across Containers/Images sections).
    public const int MaxVisibleRows = 15;
    public const int MaxRecycledRows = 100;

    // Session-persistent collapsed/expanded state (survives panel close/reopen within session)
    private static readonly Dictionary<string, bool> SectionExpandedState = new(StringComparer.Ordinal);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Button, System.Runtime.CompilerServices.StrongBox<int>> CopyButtonCounters = new();

    public static Border CreateCard(string title, Control content, bool defaultExpanded = true)
    {
        if (!SectionExpandedState.TryGetValue(title, out var isExpanded))
        {
            isExpanded = defaultExpanded;
        }

        var expander = new Expander
        {
            Header = new TextBlock
            {
                Text = title,
                FontWeight = FontWeight.Bold,
                Foreground = AccentColor,
                FontSize = HeaderFontSize
            },
            Content = content,
            IsExpanded = isExpanded,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        expander.Expanded += (s, e) => SectionExpandedState[title] = true;
        expander.Collapsed += (s, e) => SectionExpandedState[title] = false;

        return new Border
        {
            Background = CardBg,
            CornerRadius = CardCornerRadius,
            Padding = CardPadding,
            Child = expander
        };
    }

    /// <summary>
    /// Toggles a table's sort state: clicking the same column reverses direction,
    /// clicking a different column resets to ascending.
    /// </summary>
    public static void ToggleSort(ref (string column, bool ascending) sort, string clickedColumn)
    {
        sort = string.Equals(sort.column, clickedColumn
    , StringComparison.Ordinal) ? (clickedColumn, !sort.ascending)
          : (clickedColumn, true);
    }

    public static void SetTipSafe(Control control, object? value)
    {
        if (value is string tooltipText && !string.IsNullOrEmpty(tooltipText))
        {
            var tb = new TextBlock
            {
                Text = tooltipText,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 300
            };
            ToolTip.SetTip(control, tb);
        }
        else
        {
            ToolTip.SetTip(control, value);
        }
    }

    /// <summary>Adds a monospaced TextBlock to a grid cell at the specified column.</summary>
    public static void AddGridCell(Grid grid, int col, string text, bool isHeader,
    IBrush foreground, HorizontalAlignment halign = HorizontalAlignment.Left)
    {
        TextBlock? block = null;
        var children = grid.Children;
        for (int i = 0; i < children.Count; i++)
        {
            var child = children[i];
            if (child is TextBlock tb && Grid.GetColumn(tb) == col)
            {
                block = tb;
                break;
            }
        }

        if (block != null)
        {
            block.Text = text;
            block.Foreground = foreground;
            if (!isHeader && !string.IsNullOrEmpty(text))
            {
                ToolTip.SetTip(block, text);
            }
            else
            {
                ToolTip.SetTip(block, null);
            }
            return;
        }

        block = new TextBlock
        {
            Text = text,
            FontFamily = MonoFont,
            FontSize = isHeader ? RowHeaderFontSize : RowFontSize,
            Foreground = foreground,
            FontWeight = isHeader ? FontWeight.Bold : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = halign,
            TextWrapping = isHeader ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = isHeader ? TextTrimming.None : TextTrimming.CharacterEllipsis
        };
        if (!isHeader && !string.IsNullOrEmpty(text))
        {
            ToolTip.SetTip(block, text);
        }
        Grid.SetColumn(block, col);
        grid.Children.Add(block);
    }

    /// <summary>Creates a styled action button with an async click handler and optional tooltip.</summary>
    /// <param name="text">Button label text.</param>
    /// <param name="action">Async action to execute on click.</param>
    /// <param name="tooltip">Optional hover description for user guidance.</param>
    public static Button CreateActionButton(string text, Func<Task> action, string? tooltip = null)
    {
        var btn = new Button
        {
            Content = text,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(14, 6),
            Command = new AsyncRelayCommand(action)
        };
        Avalonia.Automation.AutomationProperties.SetName(btn, text);
        if (!string.IsNullOrEmpty(tooltip))
        {
            SetTipSafe(btn, tooltip);
        }
        return btn;
    }

    /// <summary>Creates a muted italic loading placeholder text.</summary>
    public static TextBlock CreateLoadingText(string text) => new()
    {
        Text = text,
        Foreground = MutedColor,
        FontSize = RowFontSize,
        FontStyle = FontStyle.Italic
    };

    /// <summary>Creates a subtle 1px horizontal separator line for table headers.</summary>
    public static Border CreateSeparator() => new()
    {
        Height = 1,
        Background = BorderColor,
        Margin = new Thickness(0, 0, 0, 2)
    };

    /// <summary>
    /// Wraps a child control in the standard inset "sub-card" chrome (subtle fill, hairline
    /// border, inner radius). Single source of truth for the config/metadata group cards.
    /// </summary>
    public static Border CreateSubCard(Control child) => new()
    {
        Background = SubCardBg,
        BorderBrush = BorderColor,
        BorderThickness = HairlineThickness,
        CornerRadius = InnerCornerRadius,
        Padding = SubCardPadding,
        Margin = new Thickness(0, 0, 0, 8),
        Child = child
    };

    /// <summary>
    /// Builds the link-style "... and N more" / "Show less" overflow toggle used by the
    /// Containers and Images sections. Rendered in the accent color to read as clickable.
    /// </summary>
    public static Button CreateToggleMoreButton(string text, Action onClick, string? automationName = null)
    {
        var btn = new Button
        {
            Content = text,
            Foreground = AccentColor,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            FontSize = RowFontSize,
            FontStyle = FontStyle.Italic,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Command = new RelayCommand(onClick)
        };
        Avalonia.Automation.AutomationProperties.SetName(btn, automationName ?? text);
        return btn;
    }

    /// <summary>Replaces section content with a styled offline warning message.</summary>
    public static void SetOfflineContent(Panel panel)
    {
        panel.Children.Clear();
        panel.Children.Add(new TextBlock
        {
            Text = "Daemon offline — start Docker to enable this section.",
            Foreground = YellowColor,
            FontSize = RowFontSize,
            FontStyle = FontStyle.Italic
        });
    }

    /// <summary>Adds a label-value pair to a 3-column info grid at the specified row.</summary>
    public static void AddInfoRow(Grid grid, int row, string label, string value, double labelIndent = 18)
    {
        var labelBlock = new TextBlock
        {
            Text = label,
            Foreground = MutedColor,
            FontFamily = MonoFont,
            FontSize = RowFontSize,
            Margin = new Thickness(labelIndent, 2, 0, 0)
        };
        Grid.SetRow(labelBlock, row);
        Grid.SetColumn(labelBlock, 0);
        grid.Children.Add(labelBlock);

        var valueBlock = new TextBlock
        {
            Text = value,
            Foreground = FontColor,
            FontFamily = MonoFont,
            FontSize = RowFontSize,
            Margin = new Thickness(0, 2, 0, 0)
        };
        Grid.SetRow(valueBlock, row);
        Grid.SetColumn(valueBlock, 2);
        grid.Children.Add(valueBlock);
    }

    /// <summary>Restores a button's content text after a delay (for example "Copied" back to "Copy").</summary>
    public static async Task ResetButtonTextAsync(Button btn, string originalText, int delayMs)
    {
        var box = CopyButtonCounters.GetOrCreateValue(btn);
        int currentId;
        lock (box)
        {
            box.Value++;
            currentId = box.Value;
        }

        await Task.Delay(delayMs).ConfigureAwait(false);

        Dispatcher.UIThread.Post(() =>
        {
            lock (box)
            {
                if (box.Value == currentId && btn.Parent != null && TopLevel.GetTopLevel(btn) != null)
                {
                    btn.Content = originalText;
                }
            }
        });
    }

    /// <summary>Renders a Unicode sparkline from a value window, producing only the result string.</summary>
    public static string CreateSparkline(double[] vals, int count)
    {
        if (count <= 0)
        {
            return string.Empty;
        }

        int maxLen = 32;
        int len = Math.Min(count, maxLen);
        int startIndex = count - len;

        double min = double.MaxValue;
        double max = double.MinValue;
        for (int i = startIndex; i < count; i++)
        {
            var v = vals[i];
            if (v < min) min = v;
            if (v > max) max = v;
        }

        return string.Create(len, (vals, startIndex, min, max), static (span, state) =>
        {
            ReadOnlySpan<char> blocks = OperatingSystem.IsWindows() ? " .:-=+*#%" : " ▂▃▄▅▆▇█";
            var (values, start, minVal, maxVal) = state;
            double range = maxVal - minVal;

            for (int i = 0; i < span.Length; i++)
            {
                double ratio = range == 0 ? 0.5 : (values[start + i] - minVal) / range;
                double val = ratio * (blocks.Length - 1);
                double clampedVal = Math.Clamp(val, 0.0, blocks.Length - 1);
                int idx = (int)Math.Round(clampedVal);
                span[i] = blocks[idx];
            }
        });
    }
}
