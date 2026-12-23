using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace TinyHand.UI;

/// <summary>First-run card: says hello and how to start.</summary>
internal sealed class WelcomeWindow : Window
{
    public event Action? TryIt;

    public WelcomeWindow()
    {
        Title = "Welcome to TinyHand";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Ui.Prepare(this);

        var icon = Ui.Picture(Icons.AppIcon, 80);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var title = Ui.Text("Say hi to TinyHand", 20, weight: FontWeight.SemiBold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.Margin = new Thickness(0, 16, 0, 6);
        var start = "Click the tray icon or press " + Preferences.ToggleShortcut.Display;
        if (AppController.Shortcuts is { NeedsManualBinding: true })
        {
            start = "Click the tray icon, or bind a key to \"tinyhand toggle\" in your desktop's settings,";
        }
        var subtitle = Ui.Text($"{start} to turn the pointer on. Clicks become taps, drags draw, and Esc puts it away.", 13, Ui.TextSecondary);
        subtitle.TextAlignment = TextAlignment.Center;
        var go = Ui.Button("Start", () =>
        {
            Hide();
            TryIt?.Invoke();
        }, accent: true);
        go.IsDefault = true;
        go.Width = 180;
        go.Margin = new Thickness(0, 22, 0, 10);
        go.HorizontalAlignment = HorizontalAlignment.Center;
        var tip = Ui.Text("TinyHand lives in the system tray. Right-click it for settings, or just open TinyHand again.", 11, Ui.TextTertiary);
        tip.TextAlignment = TextAlignment.Center;
        tip.MaxWidth = 280;
        Content = new StackPanel { Margin = new Thickness(32, 28), Children = { icon, title, subtitle, go, tip } };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
    }

    public void ShowAndActivate()
    {
        Preferences.WelcomeShown = true;
        Ui.BringUp(this);
    }
}
