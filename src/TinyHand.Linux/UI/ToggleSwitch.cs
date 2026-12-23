using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace TinyHand.UI;

/// <summary>The same on/off switch as in the Windows app.</summary>
internal sealed class ToggleSwitch : StackPanel
{
    private readonly Border track;
    private readonly Ellipse knob;
    private readonly TextBlock label;
    private bool isOn;

    public event Action<bool>? Toggled;

    public ToggleSwitch(bool on)
    {
        isOn = on;
        Orientation = Orientation.Horizontal;
        Background = Brushes.Transparent;
        Cursor = Ui.HandCursor;
        Focusable = true;

        label = Ui.Text("");
        label.Margin = new Thickness(0, 0, 12, 0);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.MinWidth = 24;
        label.TextAlignment = TextAlignment.Right;
        knob = new Ellipse
        {
            Width = 12,
            Height = 12,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        track = new Border { Width = 40, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Child = knob };
        Children.Add(label);
        Children.Add(track);
        Refresh();
        knob.Transitions = new Transitions
        {
            new ThicknessTransition { Property = MarginProperty, Duration = TimeSpan.FromMilliseconds(120), Easing = new CubicEaseOut() },
        };
        this.OnClick(Flip);
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Space or Key.Enter)
            {
                e.Handled = true;
                Flip();
            }
        };
    }

    public bool IsOn => isOn;

    private void Flip()
    {
        isOn = !isOn;
        Refresh();
        Toggled?.Invoke(isOn);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsEnabledProperty)
        {
            Opacity = IsEnabled ? 1 : 0.45;
        }
    }

    private void Refresh()
    {
        label.Text = isOn ? "On" : "Off";
        track.Background = isOn ? Ui.Accent : Brushes.Transparent;
        track.BorderBrush = isOn ? Ui.Accent : Ui.TextSecondary;
        knob.Fill = isOn ? Ui.OnAccent : Ui.TextSecondary;
        knob.Margin = new Thickness(isOn ? 23 : 3, 0, 0, 0);
    }
}
