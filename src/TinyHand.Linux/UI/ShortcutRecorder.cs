using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace TinyHand.UI;

/// <summary>Click, then press a new key combination. Esc cancels. Shows the keys as keycaps.</summary>
internal sealed class ShortcutRecorder : Border
{
    public Func<Shortcut, bool>? Changed;
    public event Action<bool>? RecordingChanged;

    private readonly StackPanel keys = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private Shortcut shortcut;
    private bool recording;

    public ShortcutRecorder(Shortcut shortcut)
    {
        this.shortcut = shortcut;
        MinWidth = 160;
        Height = 32;
        Padding = new Thickness(6, 0);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);
        Background = Ui.ControlFill;
        BorderBrush = Ui.ControlStroke;
        Focusable = true;
        FocusAdorner = null;
        Cursor = Ui.HandCursor;
        Child = keys;
        this.Tip("Click, then press the new shortcut. Esc cancels.");
        SetLabel(shortcut.Display);
        this.OnClick(Start);
        AddHandler(KeyDownEvent, OnRecordKey, RoutingStrategies.Tunnel);
        LostFocus += (_, _) => Stop();
    }

    private void Start()
    {
        if (recording)
        {
            return;
        }
        recording = true;
        Focus();
        BorderBrush = Ui.Accent;
        SetLabel("Press keys", dim: true);
        RecordingChanged?.Invoke(true);
    }

    private void Stop()
    {
        if (!recording)
        {
            return;
        }
        recording = false;
        BorderBrush = Ui.ControlStroke;
        SetLabel(shortcut.Display);
        RecordingChanged?.Invoke(false);
    }

    private void OnRecordKey(object? sender, KeyEventArgs e)
    {
        if (!recording)
        {
            return;
        }
        e.Handled = true;
        uint mods = 0;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) mods |= Win32.MOD_CONTROL;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) mods |= Win32.MOD_ALT;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) mods |= Win32.MOD_SHIFT;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta)) mods |= Win32.MOD_WIN;
        switch (e.Key)
        {
            case Key.LeftCtrl or Key.RightCtrl:
                SetLabel(Describe(mods | Win32.MOD_CONTROL));
                return;
            case Key.LeftAlt or Key.RightAlt:
                SetLabel(Describe(mods | Win32.MOD_ALT));
                return;
            case Key.LeftShift or Key.RightShift:
                SetLabel(Describe(mods | Win32.MOD_SHIFT));
                return;
            case Key.LWin or Key.RWin:
                SetLabel(Describe(mods | Win32.MOD_WIN));
                return;
            case Key.Escape when mods == 0:
                Stop();
                return;
        }
        if ((mods & ~Win32.MOD_SHIFT) == 0)
        {
            SetLabel("Add Ctrl, Alt or Super", dim: true);
            return;
        }
        if (Resolve(e) is not { } key)
        {
            SetLabel("Pick another key", dim: true);
            return;
        }
        var s = new Shortcut(key.Sym, mods, Describe(mods) + key.Label);
        if (Changed?.Invoke(s) == true)
        {
            shortcut = s;
        }
        Stop();
    }

    private static string Describe(uint mods)
    {
        var parts = new List<string>();
        if ((mods & Win32.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((mods & Win32.MOD_ALT) != 0) parts.Add("Alt");
        if ((mods & Win32.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((mods & Win32.MOD_WIN) != 0) parts.Add("Super");
        return parts.Count == 0 ? "" : string.Join("+", parts) + "+";
    }

    /// <summary>The keysym and keycap text. Letters are stored upper case, as on Windows.</summary>
    private static (uint Sym, string Label)? Resolve(KeyEventArgs e)
    {
        if (e.Key is >= Key.A and <= Key.Z)
        {
            char c = (char)('A' + (e.Key - Key.A));
            return (c, c.ToString());
        }
        if (e.Key is >= Key.D0 and <= Key.D9)
        {
            char c = (char)('0' + (e.Key - Key.D0));
            return (c, c.ToString());
        }
        if (e.Key is >= Key.F1 and <= Key.F24)
        {
            return (Keys.F1 + (uint)(e.Key - Key.F1), $"F{e.Key - Key.F1 + 1}");
        }
        var label = e.Key switch
        {
            Key.Space => "Space",
            Key.Enter => "Enter",
            Key.Back => "Backspace",
            Key.Tab => "Tab",
            Key.Delete => "Delete",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PgUp",
            Key.PageDown => "PgDn",
            Key.Left => "Left",
            Key.Up => "Up",
            Key.Right => "Right",
            Key.Down => "Down",
            Key.Escape => "Esc",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            Key.OemQuestion => "/",
            Key.OemSemicolon => ";",
            Key.OemQuotes => "'",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemPipe => "\\",
            Key.OemTilde => "`",
            _ => null,
        };
        var named = Keys.Named.FirstOrDefault(n => n.Label == label);
        return label == null || named.Sym == 0 ? null : (named.Sym, label);
    }

    private void SetLabel(string text, bool dim = false)
    {
        keys.Children.Clear();
        if (dim)
        {
            keys.Children.Add(Ui.Text(text, 12, Ui.TextSecondary));
            return;
        }
        foreach (var part in text.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = Ui.Text(part, 12, weight: FontWeight.Medium);
            t.VerticalAlignment = VerticalAlignment.Center;
            t.HorizontalAlignment = HorizontalAlignment.Center;
            keys.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1, 1, 1, 2),
                Padding = new Thickness(6, 0, 6, 1),
                Margin = new Thickness(2, 0),
                MinWidth = 22,
                Height = 22,
                Background = Ui.SubtleHover,
                BorderBrush = Ui.ControlStroke,
                Child = t,
            });
        }
    }
}
