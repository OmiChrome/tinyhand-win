using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace TinyHand.UI;

/// <summary>Small builders for the settings and welcome windows, matching the ones in the Windows app.</summary>
internal static class Ui
{
    private static IBrush B(Color c) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(c);

    public static readonly IBrush TextPrimary = B(Theme.Text);
    public static readonly IBrush TextSecondary = B(Theme.A(Theme.Text, 0.68));
    public static readonly IBrush TextTertiary = B(Theme.A(Theme.Text, 0.45));
    public static readonly IBrush CardBackground = B(Theme.Card);
    public static readonly IBrush CardStroke = B(Theme.CardStroke);
    public static readonly IBrush SubtleHover = B(Theme.A(Theme.Text, 0.07));
    public static readonly IBrush SubtlePressed = B(Theme.A(Theme.Text, 0.045));
    public static readonly IBrush Accent = B(Theme.Accent);
    public static readonly IBrush AccentText = B(Theme.AccentLighter);
    public static readonly IBrush OnAccent = B(Colors.White);
    public static readonly IBrush ControlFill = B(Theme.A(Theme.Text, 0.06));
    public static readonly IBrush ControlStroke = B(Theme.A(Theme.Text, 0.12));
    public static readonly IBrush Divider = B(Theme.A(Theme.Text, 0.08));
    public static readonly IBrush Critical = B(Color.FromRgb(0xFF, 0x99, 0xA4));
    public static readonly IBrush Caution = B(Color.FromRgb(0xFC, 0xE1, 0x00));
    public static readonly IBrush SolidBackground = B(Theme.Popup);

    public static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    public static TextBlock Text(string text, double size = 14, IBrush? brush = null, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = weight,
        Foreground = brush ?? TextPrimary,
        TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Title(string text)
    {
        var t = Text(text, 28, weight: FontWeight.SemiBold);
        t.Margin = new Thickness(0, 0, 0, 4);
        return t;
    }

    public static TextBlock SectionHeader(string text)
    {
        var t = Text(text, 14, weight: FontWeight.SemiBold);
        t.Margin = new Thickness(2, 0, 0, 8);
        return t;
    }

    /// <summary>A rounded card whose rows are separated by hairlines.</summary>
    public static Control Card(string? title, params Control?[] rows)
    {
        var stack = new StackPanel();
        foreach (var row in rows.OfType<Control>())
        {
            if (stack.Children.Count > 0)
            {
                stack.Children.Add(new Border { Height = 1, Margin = new Thickness(16, 0, 0, 0), Background = Divider });
            }
            stack.Children.Add(row);
        }
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = CardBackground,
            BorderBrush = CardStroke,
            ClipToBounds = true,
            Child = stack,
        };
        if (title == null)
        {
            return card;
        }
        return new StackPanel { Children = { SectionHeader(title), card } };
    }

    /// <summary>Title (and optional detail) on the left, a control on the right.</summary>
    public static Control Row(string title, string? detail, Control? trailing)
    {
        var grid = new Grid { Margin = new Thickness(16, 12), MinHeight = 44, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        left.Children.Add(Text(title));
        if (detail != null)
        {
            left.Children.Add(Text(detail, 12, TextSecondary));
        }
        grid.Children.Add(left);
        if (trailing != null)
        {
            trailing.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(trailing, 1);
            grid.Children.Add(trailing);
        }
        return grid;
    }

    public static ComboBox Combo<T>(IEnumerable<(string Title, T Value)> items, T selected, Action<T> changed)
    {
        var list = items.ToList();
        var combo = new ComboBox { MinWidth = 180 };
        foreach (var (title, _) in list)
        {
            combo.Items.Add(new ComboBoxItem { Content = title });
        }
        combo.SelectedIndex = Math.Max(0, list.FindIndex(i => EqualityComparer<T>.Default.Equals(i.Value, selected)));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0)
            {
                changed(list[combo.SelectedIndex].Value);
            }
        };
        return combo;
    }

    /// <summary>Run when a left click both starts and ends on the control.</summary>
    public static T OnClick<T>(this T control, Action action) where T : Control
    {
        bool pressed = false;
        control.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
            {
                pressed = true;
                e.Handled = true;
            }
        };
        control.PointerReleased += (_, e) =>
        {
            if (!pressed)
            {
                return;
            }
            pressed = false;
            e.Handled = true;
            if (new Rect(control.Bounds.Size).Contains(e.GetPosition(control)))
            {
                action();
            }
        };
        return control;
    }

    public static T Tip<T>(this T control, string text) where T : Control
    {
        ToolTip.SetTip(control, text);
        return control;
    }

    /// <summary>A highlight while the pointer is over the border.</summary>
    public static Border OnHover(this Border b, IBrush brush)
    {
        b.Background ??= Brushes.Transparent;
        var normal = b.Background;
        b.PointerEntered += (_, _) => b.Background = brush;
        b.PointerExited += (_, _) => b.Background = normal;
        return b;
    }

    /// <summary>A text button that looks like a link.</summary>
    public static Control LinkButton(string text, Action action, double size = 13)
    {
        var t = Text(text, size, AccentText);
        t.Cursor = HandCursor;
        t.Background = Brushes.Transparent;
        t.TextWrapping = TextWrapping.NoWrap;
        t.PointerEntered += (_, _) => t.TextDecorations = TextDecorations.Underline;
        t.PointerExited += (_, _) => t.TextDecorations = null;
        return t.OnClick(action);
    }

    public static Button Button(string text, Action action, bool accent = false, string? glyph = null)
    {
        var b = new Button
        {
            Padding = new Thickness(14, 7),
            MinWidth = 96,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        if (accent)
        {
            b.Classes.Add("accent");
        }
        if (glyph == null)
        {
            b.Content = text;
        }
        else
        {
            var g = Glyph(glyph, 14, accent ? OnAccent : TextPrimary);
            g.Margin = new Thickness(0, 0, 8, 0);
            b.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { g, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } },
            };
        }
        b.Click += (_, _) => action();
        return b;
    }

    /// <summary>One of <see cref="Icons"/>, drawn as a vector.</summary>
    public static Control Glyph(string icon, double size, IBrush? brush = null) => new Viewbox
    {
        Width = size,
        Height = size,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new Avalonia.Controls.Shapes.Path
        {
            Width = 24,
            Height = 24,
            Data = Geometry.Parse(icon),
            Stroke = brush ?? OnAccent,
            StrokeThickness = 2,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        },
    };

    public static Image Picture(Bitmap? source, double size)
    {
        var img = new Image { Source = source, Width = size, Height = size, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
        return img;
    }

    /// <summary>Rounded square tile with a symbol, used in the sidebar.</summary>
    public static Border IconTile(string glyph, Color tint) => new()
    {
        Width = 36,
        Height = 36,
        CornerRadius = new CornerRadius(9),
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Theme.A(tint, 0.85), 0), new GradientStop(tint, 1) },
        },
        Child = Glyph(glyph, 18),
    };

    public static Control Spacer(double height) => new Rectangle { Height = height };

    public static void OpenUrl(string url)
    {
        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdg-open", new[] { url })
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            });
        }
        catch (Exception e)
        {
            Log.Write($"open {url} failed: {e.Message}");
        }
    }

    /// <summary>Shared window set-up: closing hides it, so opening it again is instant and a download goes on.</summary>
    public static void Prepare(Window window, Action? hiding = null)
    {
        window.Background = new SolidColorBrush(Theme.Background);
        window.Foreground = TextPrimary;
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (Icons.AppIcon is { } icon)
        {
            window.Icon = new WindowIcon(icon);
        }
        window.Closing += (_, e) =>
        {
            if (!App.Quitting)
            {
                e.Cancel = true;
                hiding?.Invoke();
                window.Hide();
            }
        };
    }

    public static void BringUp(Window window)
    {
        if (!window.IsVisible)
        {
            window.Show();
        }
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        window.Activate();
    }
}
