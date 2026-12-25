using Avalonia.Input.Platform;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace TinyHand.UI;

/// <summary>Small window that shows update progress: checking, downloading (with a bar), ready, or a message.</summary>
internal sealed class UpdateWindow : Window
{
    public event Action? RestartClicked;

    private readonly TextBlock title = Ui.Text("", 16, weight: FontWeight.SemiBold);
    private readonly TextBlock detail = Ui.Text("", 13, Ui.TextSecondary);
    private readonly ProgressBar bar = new() { Height = 4, MinHeight = 4, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 14, 0, 0) };
    private readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };

    public UpdateWindow()
    {
        Title = "TinyHand update";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Ui.Prepare(this);

        var icon = Ui.Picture(Icons.AppIcon, 48);
        icon.VerticalAlignment = VerticalAlignment.Top;
        detail.Margin = new Thickness(0, 4, 0, 0);
        var text = new StackPanel { Margin = new Thickness(16, 2, 0, 0), Children = { title, detail, bar, buttons } };
        Grid.SetColumn(text, 1);
        Content = new Border
        {
            Padding = new Thickness(24, 22, 24, 20),
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { icon, text } },
        };
    }

    public void ShowChecking() => Set("Checking for updates…", $"You have TinyHand {AppController.Version}.", progress: -1);

    public void ShowDownloading(string version, int percent) =>
        Set($"Downloading TinyHand {version}", percent > 0 ? $"{percent}% downloaded. You can keep working." : "Starting the download…", progress: percent);

    public void ShowInstalling(string version) => Set($"Installing TinyHand {version}…", "TinyHand restarts when it's done.", progress: -1);

    public void ShowReady(string version, bool asksPassword)
    {
        Set($"TinyHand {version} is ready", asksPassword
            ? "Restart TinyHand to finish updating. pacman installs it, so you'll be asked for your password. If you choose Later, TinyHand asks again."
            : "Restart TinyHand to finish updating. If you choose Later, it updates the next time TinyHand quits.", progress: null);
        AddButton("Later", Hide, accent: false);
        AddButton("Restart now", () => RestartClicked?.Invoke(), accent: true);
    }

    public void ShowMessage(string heading, string message, string? command = null)
    {
        Set(heading, command == null ? message : $"{message}\n{command}", progress: null);
        if (command != null)
        {
            AddButton("Copy", () => Clipboard?.SetTextAsync(command), accent: false);
        }
        AddButton("OK", Hide, accent: true);
    }

    private void Set(string heading, string message, int? progress)
    {
        title.Text = heading;
        detail.Text = message;
        buttons.Children.Clear();
        buttons.IsVisible = false;
        bar.IsVisible = progress != null;
        bar.IsIndeterminate = progress < 0;
        bar.Value = Math.Max(0, progress ?? 0);
    }

    private void AddButton(string text, Action action, bool accent)
    {
        var b = Ui.Button(text, action, accent);
        b.IsDefault = accent;
        buttons.Children.Add(b);
        buttons.IsVisible = true;
    }

    public void ShowOnTop() => Ui.BringUp(this);
}
