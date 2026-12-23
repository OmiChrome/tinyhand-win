using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace TinyHand.UI;

/// <summary>
/// The "In your toolbar" row in settings: up to eight slots. Drag to reorder, drag out of the row
/// to remove, hover for an ✕, or press + to add.
/// </summary>
internal sealed class PinnedRow : Border
{
    private const double SlotHeight = 58;

    private readonly SettingsWindow owner;
    private readonly bool full;
    private readonly UniformGrid grid = new() { Rows = 1, Columns = Preferences.MaxPinned };
    private readonly List<PointerStyle> baseOrder;
    private List<PointerStyle> order;

    private PointerStyle? dragging;
    private Point dragStart;
    private bool dragMoved;
    private bool removing;

    public PinnedRow(List<PointerStyle> pinned, bool full, SettingsWindow owner)
    {
        this.owner = owner;
        this.full = full;
        baseOrder = pinned;
        order = pinned.ToList();
        Padding = new Thickness(10);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        Background = Ui.CardBackground;
        BorderBrush = Ui.CardStroke;
        Child = grid;
        Build();

        PointerMoved += OnMove;
        PointerReleased += OnUp;
        PointerCaptureLost += (_, _) =>
        {
            if (dragging != null)
            {
                dragging = null;
                order = baseOrder.ToList();
                Build();
            }
        };
    }

    private void Build()
    {
        grid.Children.Clear();
        foreach (var style in order)
        {
            grid.Children.Add(Slot(style));
        }
        int used = order.Count;
        if (!full && used < Preferences.MaxPinned)
        {
            grid.Children.Add(AddSlot());
            used++;
        }
        for (int i = used; i < Preferences.MaxPinned; i++)
        {
            grid.Children.Add(new Border { Height = SlotHeight, Margin = new Thickness(3), CornerRadius = new CornerRadius(8), Background = Ui.SubtleHover });
        }
    }

    private static Border Badge(Control content, IBrush background) => new()
    {
        Width = 18,
        Height = 18,
        CornerRadius = new CornerRadius(9),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, -5, -5, 0),
        Background = background,
        Child = content,
    };

    private Control Slot(PointerStyle style)
    {
        bool lifted = dragging == style;
        var cell = new Grid { Height = SlotHeight, Margin = new Thickness(3), Background = Brushes.Transparent, ClipToBounds = false }.Tip(style.Title);
        cell.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = Ui.SolidBackground,
            BorderBrush = Ui.CardStroke,
            Child = Ui.Picture(Icons.For(style), 40),
            BoxShadow = BoxShadows.Parse(lifted ? "0 4 12 0 #40000000" : "0 1 3 0 #14000000"),
            RenderTransform = lifted ? new ScaleTransform(1.06, 1.06) : null,
            Opacity = lifted && removing ? 0.45 : 1,
        });
        if (lifted && removing)
        {
            cell.Children.Add(Badge(new Border { Width = 8, Height = 2, Background = Brushes.Black }, Ui.Critical));
        }

        var remove = Badge(Ui.Glyph(Icons.Close, 10), new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)));
        remove.IsVisible = false;
        remove.Cursor = Ui.HandCursor;
        remove.Tip("Remove from the toolbar").OnClick(() => owner.Unpin(style));
        cell.Children.Add(remove);
        cell.PointerEntered += (_, _) => remove.IsVisible = dragging == null;
        cell.PointerExited += (_, _) => remove.IsVisible = false;
        cell.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
            }
            dragStart = e.GetPosition(this);
            dragMoved = false;
            removing = false;
            e.Pointer.Capture(this);
            dragging = style;
            e.Handled = true;
        };
        return cell;
    }

    private Control AddSlot()
    {
        var hover = new Border
        {
            Height = SlotHeight,
            Margin = new Thickness(3),
            CornerRadius = new CornerRadius(8),
            Cursor = Ui.HandCursor,
            Child = new Grid
            {
                Children =
                {
                    new Avalonia.Controls.Shapes.Rectangle { RadiusX = 8, RadiusY = 8, StrokeThickness = 1, StrokeDashArray = new() { 4, 3 }, Stroke = Ui.TextTertiary },
                    Ui.Glyph(Icons.Add, 18, Ui.TextSecondary),
                },
            },
        }.OnHover(Ui.SubtleHover).Tip("Add a pointer");
        return hover.OnClick(() => owner.PointerPicker().ShowAt(hover));
    }

    private void OnMove(object? sender, PointerEventArgs e)
    {
        if (dragging is not { } style)
        {
            return;
        }
        var p = e.GetPosition(this);
        if (!dragMoved && Math.Abs(p.X - dragStart.X) < 3 && Math.Abs(p.Y - dragStart.Y) < 3)
        {
            return;
        }
        dragMoved = true;
        if (IsOver(p))
        {
            removing = false;
            double step = (Bounds.Width - Padding.Left - Padding.Right) / Preferences.MaxPinned;
            var rest = baseOrder.Where(s => s != style).ToList();
            rest.Insert((int)Math.Clamp((p.X - Padding.Left) / step, 0, rest.Count), style);
            order = rest;
        }
        else
        {
            removing = baseOrder.Count > 1;
            order = baseOrder.ToList();
        }
        Build();
    }

    private bool IsOver(Point p) => p.X >= -16 && p.X <= Bounds.Width + 16 && p.Y >= -28 && p.Y <= Bounds.Height + 28;

    private void OnUp(object? sender, PointerReleasedEventArgs e)
    {
        if (dragging is not { } style)
        {
            return;
        }
        bool wasRemoving = removing;
        var final = order.ToList();
        dragging = null;
        removing = false;
        e.Pointer.Capture(null);
        if (dragMoved && !IsOver(e.GetPosition(this)))
        {
            if (wasRemoving)
            {
                owner.Unpin(style);
            }
            else
            {
                owner.SetPinMessage("Keep at least one pointer in the toolbar.");
            }
        }
        else if (dragMoved && !final.SequenceEqual(baseOrder))
        {
            owner.Reorder(final);
        }
        else
        {
            order = baseOrder.ToList();
            Build();
        }
    }
}
