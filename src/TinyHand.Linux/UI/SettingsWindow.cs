using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace TinyHand.UI;

internal enum SettingsSection
{
    General,
    Pointers,
    Appearance,
    Drawing,
    Sound,
    About,
}

/// <summary>Settings: General, Pointers (toolbar + custom hands), Appearance, Drawing, Sound, About.</summary>
internal sealed class SettingsWindow : Window
{
    public Func<Shortcut, bool>? ApplyToggleShortcut { get; init; }
    public Func<Shortcut, bool>? ApplyClearShortcut { get; init; }
    public event Action<bool>? RecordingChanged;

    private static readonly (SettingsSection Section, string Glyph, Color Tint, string Detail)[] Sections =
    {
        (SettingsSection.General, Icons.Settings, Color.FromRgb(0x8C, 0x8C, 0x8C), "Shortcuts and startup"),
        (SettingsSection.Pointers, Icons.Hand, Color.FromRgb(0x8C, 0x6B, 0xF2), "Your toolbar and hands"),
        (SettingsSection.Appearance, Icons.Sparkle, Color.FromRgb(0xF2, 0x73, 0x99), "Size and shadow"),
        (SettingsSection.Drawing, Icons.Pen, Color.FromRgb(0xF5, 0x94, 0x33), "Ink colour and fading"),
        (SettingsSection.Sound, Icons.Volume, Color.FromRgb(0x33, 0x8C, 0xFA), "Tap sounds"),
        (SettingsSection.About, Icons.Info, Color.FromRgb(0x73, 0x73, 0x73), "Version and links"),
    };

    private readonly OverlayController overlay;

    // The six sections share the sidebar's height evenly, so there is no dead space.
    private readonly UniformGrid sidebarItems = new() { Columns = 1 };
    private readonly ContentControl page = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ScrollViewer scroller;
    private SettingsSection section = SettingsSection.General;
    private TapSound? preview;

    // Page state
    private string? shortcutError;
    private string? pinMessage;
    private string? handMessage;
    private bool makingHand;
    private string handIdea = "";
    private string handName = "";
    private HandMaker.Result? draft;
    private string? draftError;
    private bool promptCopied;

    public SettingsWindow(OverlayController overlay)
    {
        this.overlay = overlay;
        Title = "TinyHand Settings";
        Width = 940;
        Height = 640;
        MinWidth = 820;
        MinHeight = 520;
        UseLayoutRounding = true;
        Ui.Prepare(this, () => RecordingChanged?.Invoke(false));

        // Sidebar: app header on top, then the sections filling the rest of the height.
        var brandText = new StackPanel
        {
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Ui.Text("TinyHand", 22, weight: FontWeight.SemiBold), Ui.Text($"Version {AppController.Version}", 13, Ui.TextSecondary) },
        };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 14), Children = { Ui.Picture(Icons.AppIcon, 44), brandText } };
        DockPanel.SetDock(brand, Dock.Top);
        var sidebar = new DockPanel { Margin = new Thickness(14, 18), Children = { brand, sidebarItems } };

        scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(28, 20, 32, 32), Child = page, MaxWidth = 860 },
        };
        Grid.SetColumn(scroller, 1);
        Content = new Grid { ColumnDefinitions = new ColumnDefinitions("280,*"), Children = { sidebar, scroller } };

        CustomHands.Changed += () => Dispatcher.UIThread.Post(ShowPage);
        HandAsset.PreloadThumbnails(PointerStyle.All.Select(s => s.AssetName).OfType<string>(), ShowPage);
    }

    public void ShowAndActivate(SettingsSection? show = null)
    {
        section = show ?? section;
        shortcutError = null;
        pinMessage = null;
        BuildSidebar();
        ShowPage();
        Ui.BringUp(this);
    }

    private void BuildSidebar()
    {
        sidebarItems.Children.Clear();
        foreach (var (s, glyph, tint, detail) in Sections)
        {
            var text = new StackPanel
            {
                Margin = new Thickness(14, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Children = { Ui.Text(s.ToString(), 16, weight: s == section ? FontWeight.SemiBold : FontWeight.Medium), Ui.Text(detail, 12.5, Ui.TextSecondary) },
            };
            var item = new Border
            {
                Child = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { Ui.IconTile(glyph, tint), text } },
                Padding = new Thickness(12, 6),
                Margin = new Thickness(0, 2),
                MinHeight = 60,
                CornerRadius = new CornerRadius(8),
                Background = s == section ? Ui.SubtleHover : null,
                Cursor = Ui.HandCursor,
            };
            item.OnHover(s == section ? Ui.SubtleHover : Ui.SubtlePressed);
            item.OnClick(() =>
            {
                section = s;
                makingHand = false;
                BuildSidebar();
                ShowPage();
                scroller.ScrollToHome();
            });
            sidebarItems.Children.Add(item);
        }
    }

    private void ShowPage()
    {
        var stack = new StackPanel();
        if (section == SettingsSection.Pointers && makingHand)
        {
            var back = Ui.LinkButton("‹  Pointers", () =>
            {
                makingHand = false;
                ShowPage();
            }, 12);
            back.HorizontalAlignment = HorizontalAlignment.Left;
            back.Margin = new Thickness(0, 0, 0, 6);
            stack.Children.Add(back);
            stack.Children.Add(Ui.Title("Make your own hand"));
        }
        else
        {
            stack.Children.Add(Ui.Title(section.ToString()));
        }
        stack.Children.Add(Ui.Spacer(16));
        stack.Children.Add(section switch
        {
            SettingsSection.General => GeneralPage(),
            SettingsSection.Pointers => makingHand ? MakeHandPage() : PointersPage(),
            SettingsSection.Appearance => AppearancePage(),
            SettingsSection.Drawing => DrawingPage(),
            SettingsSection.Sound => SoundPage(),
            _ => AboutPage(),
        });
        page.Content = stack;
    }

    private static StackPanel Column(double spacing, params Control?[] children)
    {
        var s = new StackPanel { Spacing = spacing };
        s.Children.AddRange(children.OfType<Control>());
        return s;
    }

    private static TextBlock Message(string text, bool error) => Ui.Text(text, 12, error ? Ui.Critical : Ui.TextSecondary);

    private static DockPanel Header(string title, Control link)
    {
        DockPanel.SetDock(link, Dock.Right);
        return new DockPanel { Margin = new Thickness(2, 0, 2, 8), Children = { link, Ui.Text(title, 14, weight: FontWeight.SemiBold) } };
    }

    // ---- General ---------------------------------------------------------------------------

    private Control GeneralPage()
    {
        var keys = AppController.Shortcuts!;
        var interact = Ui.Combo(Enum.GetValues<InteractKey>().Select(k => (k == InteractKey.Off ? "Off" : $"Hold {k.Title()}", k)),
            Preferences.InteractKey, k =>
            {
                Preferences.InteractKey = k;
                Dispatcher.UIThread.Post(ShowPage);
            });
        Control? whileHolding = null;
        if (Preferences.InteractKey != InteractKey.Off && overlay.Engine.SeesPointerWhilePassingThrough)
        {
            whileHolding = Ui.Row("While holding",
                Preferences.InteractKeepsHand ? "The hand stays, in menus too." : "The normal cursor comes back, in menus too.",
                Ui.Combo(new[] { ("Show the cursor", false), ("Keep the hand", true) }, Preferences.InteractKeepsHand, v =>
                {
                    Preferences.InteractKeepsHand = v;
                    Dispatcher.UIThread.Post(ShowPage);
                }));
        }

        Control shortcuts;
        if (keys.NeedsManualBinding)
        {
            var command = new SelectableTextBlock { Text = "tinyhand toggle", FontFamily = "monospace", Foreground = Ui.TextPrimary };
            shortcuts = Ui.Card("Shortcuts", Ui.Row("Bind a key to turn the pointer on or off",
                "Your desktop doesn't let apps set their own global shortcuts. In its keyboard settings, make a key run this command. "
                + "While the pointer is on, the shortcuts below work as well.", command),
                Ui.Row("Turn the pointer off", null, Recorder(Preferences.ToggleShortcut, ApplyToggleShortcut)),
                Ui.Row("Clear the drawing", null, Recorder(Preferences.ClearShortcut, ApplyClearShortcut)));
        }
        else if (keys.Name.StartsWith("portal", StringComparison.Ordinal))
        {
            shortcuts = Ui.Card("Shortcuts",
                Ui.Row("Turn the pointer on or off", "Your desktop decides the final keys. Change them in its keyboard settings.", Ui.Text(Preferences.ToggleShortcut.Display, 13, Ui.TextSecondary)),
                Ui.Row("Clear the drawing", null, Ui.Text(Preferences.ClearShortcut.Display, 13, Ui.TextSecondary)));
        }
        else
        {
            shortcuts = Ui.Card("Shortcuts",
                Ui.Row("Turn the pointer on or off", null, Recorder(Preferences.ToggleShortcut, ApplyToggleShortcut)),
                Ui.Row("Clear the drawing", null, Recorder(Preferences.ClearShortcut, ApplyClearShortcut)));
        }

        var login = new ToggleSwitch(LaunchAtLogin.Enabled);
        login.Toggled += on => LaunchAtLogin.Enabled = on;
        Control? updates = null;
        if (Updater.IsAvailable)
        {
            var auto = new ToggleSwitch(Preferences.AutoUpdate);
            auto.Toggled += on => Preferences.AutoUpdate = on;
            updates = Ui.Row("Check for updates automatically", null, auto);
        }

        Control? problem = null;
        if (!overlay.Available)
        {
            problem = Message("TinyHand can't draw over the screen on this desktop: it has neither layer-shell support nor Xwayland.", error: true);
        }
        bool wayland = overlay.Engine.BackendName is "wayland" or "xwayland";
        return Column(24,
            problem,
            shortcuts,
            shortcutError == null ? null : Message(shortcutError, error: true),
            Ui.Card("Clicking for real",
                Ui.Row("Hold to use the app", wayland ? "Clicks, drags and scrolls reach the app. Keep holding while a menu is open." : "Clicks and drags reach the app."
                    + (Preferences.DefaultInteractKey == InteractKey.Alt ? "" : " Your window manager keeps Alt+click for moving windows."), interact),
                whileHolding),
            overlay.Available && keys.TakesKeyboard
                ? Message(Preferences.InteractKey != InteractKey.Off && keys.Name.StartsWith("kde", StringComparison.Ordinal)
                    ? "While the pointer is on, typing goes to TinyHand instead of the app, because that is the only way to see the key above. Set it to Off to keep typing in the app."
                    : "While the pointer is on, typing goes to TinyHand instead of the app.", error: false)
                : null,
            Ui.Card("Startup",
                Ui.Row("Open TinyHand when you sign in",
                    LaunchAtLogin.NeedsHelp ? "If your window manager ignores ~/.config/autostart, start \"tinyhand --background\" from its config instead." : null, login),
                updates));
    }

    private ShortcutRecorder Recorder(Shortcut current, Func<Shortcut, bool>? apply)
    {
        var r = new ShortcutRecorder(current);
        r.RecordingChanged += on => RecordingChanged?.Invoke(on);
        r.Changed = s =>
        {
            bool ok = apply?.Invoke(s) ?? false;
            shortcutError = ok ? null : $"{s.Display} is already used by another app. Pick a different shortcut.";
            Dispatcher.UIThread.Post(ShowPage);
            return ok;
        };
        return r;
    }

    // ---- Pointers --------------------------------------------------------------------------

    private Control PointersPage()
    {
        var pinned = Preferences.PinnedStyles.ToList();
        bool full = pinned.Count >= Preferences.MaxPinned;
        var top = new StackPanel
        {
            Children =
            {
                Header("In your toolbar", Ui.LinkButton("Reset", () =>
                {
                    pinMessage = null;
                    Preferences.PinnedStyles = PointerStyle.DefaultPinned;
                    ShowPage();
                }, 12)),
                new PinnedRow(pinned, full, this),
            },
        };
        var hint = Ui.Text(full
            ? "The toolbar is full. Remove a pointer to add another. Drag to reorder."
            : "Press + to add a pointer. Drag to reorder, or out to remove.", 12, Ui.TextSecondary);
        hint.Margin = new Thickness(2, 8, 0, 0);
        top.Children.Add(hint);
        if (pinMessage != null)
        {
            var m = Message(pinMessage, error: true);
            m.Margin = new Thickness(2, 4, 0, 0);
            top.Children.Add(m);
        }
        return Column(32, top, YourHands());
    }

    private void SavePinned(IReadOnlyList<PointerStyle> pinned)
    {
        pinMessage = null;
        Preferences.PinnedStyles = pinned;
        ShowPage();
    }

    internal void Pin(PointerStyle style)
    {
        var pinned = Preferences.PinnedStyles.ToList();
        if (pinned.Contains(style))
        {
            Unpin(style);
        }
        else if (pinned.Count >= Preferences.MaxPinned)
        {
            SetPinMessage($"The toolbar is full. Remove one above to add {style.Title}.");
        }
        else
        {
            SavePinned(pinned.Append(style).ToList());
        }
    }

    internal void Unpin(PointerStyle style)
    {
        var pinned = Preferences.PinnedStyles.ToList();
        if (pinned.Count == 1 && pinned.Contains(style))
        {
            SetPinMessage("Keep at least one pointer in the toolbar.");
        }
        else if (pinned.Remove(style))
        {
            SavePinned(pinned);
        }
    }

    internal void Reorder(List<PointerStyle> order) => SavePinned(order);

    private void Swap(PointerStyle old, PointerStyle next)
    {
        var pinned = Preferences.PinnedStyles.ToList();
        int i = pinned.IndexOf(old);
        if (i >= 0 && !pinned.Contains(next))
        {
            pinned[i] = next;
            SavePinned(pinned);
        }
    }

    internal void SetPinMessage(string? message)
    {
        pinMessage = message;
        ShowPage();
    }

    /// <summary>The popup grid of every pointer, opened from the + slot.</summary>
    internal Flyout PointerPicker()
    {
        var pinned = Preferences.PinnedStyles.ToHashSet();
        var flyout = new Flyout { Placement = PlacementMode.Bottom };
        var content = new StackPanel();
        void AddSection(string? title, IEnumerable<PointerStyle> styles)
        {
            if (title != null)
            {
                var t = Ui.Text(title, 12, Ui.TextSecondary, FontWeight.SemiBold);
                t.Margin = new Thickness(6, 8, 0, 4);
                content.Children.Add(t);
            }
            var wrap = new WrapPanel();
            foreach (var style in styles)
            {
                bool added = pinned.Contains(style);
                var cell = new Border
                {
                    Width = 62,
                    Height = 58,
                    Margin = new Thickness(2),
                    CornerRadius = new CornerRadius(8),
                    Background = Brushes.Transparent,
                    Child = Ui.Picture(Icons.For(style), 42),
                    Opacity = added ? 0.35 : 1,
                }.Tip(added ? $"{style.Title} is already in the toolbar" : style.Title);
                if (!added)
                {
                    cell.Cursor = Ui.HandCursor;
                    cell.OnHover(Ui.SubtleHover).OnClick(() =>
                    {
                        flyout.Hide();
                        Pin(style);
                    });
                }
                wrap.Children.Add(cell);
            }
            content.Children.Add(wrap);
        }
        AddSection(null, PointerStyle.BuiltInHands.Append(PointerStyle.Laser));
        if (PointerStyle.CustomHandStyles.Any())
        {
            AddSection("Your hands", PointerStyle.CustomHandStyles);
        }
        var make = Ui.LinkButton("Make your own hand…", () =>
        {
            flyout.Hide();
            StartMakingHand();
        }, 12);
        make.HorizontalAlignment = HorizontalAlignment.Left;
        make.Margin = new Thickness(8, 10, 0, 4);
        flyout.Content = new StackPanel
        {
            Width = 410,
            Children =
            {
                new ScrollViewer { Content = content, MaxHeight = 330 },
                new Border { Height = 1, Margin = new Thickness(0, 6, 0, 0), Background = Ui.Divider },
                make,
            },
        };
        return flyout;
    }

    private Control YourHands()
    {
        var stack = new StackPanel { Children = { Header("Your hands", Ui.LinkButton("Make your own…", StartMakingHand, 12)) } };
        var custom = PointerStyle.CustomHandStyles.ToList();
        if (custom.Count == 0)
        {
            var t = Ui.Text("Turn any idea into a hand with ChatGPT or another image tool.", 12, Ui.TextSecondary);
            t.Margin = new Thickness(2, 0, 0, 0);
            stack.Children.Add(t);
        }
        else
        {
            var wrap = new WrapPanel();
            wrap.Children.AddRange(custom.Select(CustomHandChip));
            stack.Children.Add(wrap);
        }
        if (handMessage != null)
        {
            var m = Message(handMessage, error: false);
            m.Margin = new Thickness(2, 6, 0, 0);
            stack.Children.Add(m);
        }
        return stack;
    }

    private Control CustomHandChip(PointerStyle style)
    {
        var pinned = Preferences.PinnedStyles.Contains(style);
        var name = Ui.Text(style.Title, 13);
        name.Margin = new Thickness(6, 0);
        name.VerticalAlignment = VerticalAlignment.Center;
        var remove = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = Brushes.Transparent,
            Child = Ui.Glyph(Icons.Close, 11, Ui.TextSecondary),
            Opacity = 0,
            Cursor = Ui.HandCursor,
        }.Tip($"Delete {style.Title}").OnClick(() => RemoveHand(style));
        var chip = new Border
        {
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Picture(Icons.For(style), 24), name, remove } },
            Padding = new Thickness(6, 4),
            Margin = new Thickness(0, 0, 6, 6),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Background = Ui.CardBackground,
            BorderBrush = Ui.CardStroke,
        }.Tip(pinned ? $"{style.Title} is in your toolbar" : $"Click to add {style.Title} to the toolbar");
        chip.PointerEntered += (_, _) => remove.Opacity = 1;
        chip.PointerExited += (_, _) => remove.Opacity = 0;
        if (!pinned)
        {
            chip.Cursor = Ui.HandCursor;
            chip.OnClick(() =>
            {
                if (Preferences.PinnedStyles.Count >= Preferences.MaxPinned)
                {
                    SwapFlyout(style).ShowAt(chip);
                }
                else
                {
                    Pin(style);
                }
            });
        }
        return chip;
    }

    private Flyout SwapFlyout(PointerStyle style)
    {
        var flyout = new Flyout { Placement = PlacementMode.Bottom };
        var cells = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var old in Preferences.PinnedStyles)
        {
            cells.Children.Add(new Border
            {
                Width = 44,
                Height = 44,
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                Background = Ui.SubtleHover,
                Child = Ui.Picture(Icons.For(old), 32),
                Cursor = Ui.HandCursor,
            }.Tip($"Replace {old.Title}").OnClick(() =>
            {
                flyout.Hide();
                Swap(old, style);
            }));
        }
        flyout.Content = new StackPanel { Children = { Ui.Text($"The toolbar is full. Swap {style.Title} in for:", 12, Ui.TextSecondary), cells } };
        return flyout;
    }

    private void RemoveHand(PointerStyle style)
    {
        var pinned = Preferences.PinnedStyles.Where(s => s != style).ToList();
        Preferences.PinnedStyles = pinned.Count == 0 ? PointerStyle.DefaultPinned : pinned;
        if (PointerStyle.Saved == style)
        {
            PointerStyle.Saved = PointerStyle.Lavender;
        }
        CustomHands.Remove(style);
        handMessage = null;
        ShowPage();
    }

    // ---- Make your own hand ------------------------------------------------------------------

    private void StartMakingHand()
    {
        draft = null;
        draftError = null;
        promptCopied = false;
        handMessage = null;
        makingHand = true;
        section = SettingsSection.Pointers;
        BuildSidebar();
        ShowPage();
        scroller.ScrollToHome();
    }

    private Control MakeHandPage()
    {
        var idea = new TextBox
        {
            Text = handIdea,
            PlaceholderText = "e.g. knitted wool in mustard yellow",
            Padding = new Thickness(10, 7),
            Width = 420,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        idea.TextChanged += (_, _) => handIdea = idea.Text ?? "";

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                Ui.Button("Open in ChatGPT", () => Ui.OpenUrl("https://chatgpt.com/?q=" + Uri.EscapeDataString(HandMaker.Prompt(handIdea))), accent: true, glyph: Icons.OpenExternal),
                Ui.Button(promptCopied ? "Copied" : "Copy prompt", CopyPrompt, glyph: promptCopied ? Icons.Check : Icons.Copy),
            },
        };
        return Column(28,
            Step(1, "Describe it", "What should your hand look like?", idea),
            Step(2, "Make the image",
                "Open it in ChatGPT, or copy the prompt for another image tool. Download the result as a PNG with a transparent background.",
                buttons),
            Step(3, "Add it", null, draft == null ? DropZone() : DraftPreview(draft)));
    }

    private static Control Step(int number, string title, string? detail, Control content)
    {
        var n = Ui.Text(number.ToString(), 12, Ui.OnAccent, FontWeight.Bold);
        n.HorizontalAlignment = HorizontalAlignment.Center;
        n.VerticalAlignment = VerticalAlignment.Center;
        var badge = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Ui.Accent,
            Child = n,
        };
        var right = new StackPanel { Children = { Ui.Text(title, 14, weight: FontWeight.SemiBold) } };
        if (detail != null)
        {
            var d = Ui.Text(detail, 13, Ui.TextSecondary);
            d.Margin = new Thickness(0, 2, 0, 0);
            right.Children.Add(d);
        }
        content.Margin = new Thickness(0, 10, 0, 0);
        right.Children.Add(content);
        Grid.SetColumn(right, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("34,*"), Children = { badge, right } };
    }

    private Control DropZone()
    {
        bool ok = draftError == null;
        var text = Ui.Text(draftError ?? "Drop the PNG here, or click to choose it", 13, ok ? Ui.TextSecondary : Ui.TextPrimary);
        text.TextAlignment = TextAlignment.Center;
        text.Margin = new Thickness(24, 8, 24, 0);
        var inner = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Glyph(ok ? Icons.Download : Icons.Warning, 24, ok ? Ui.TextSecondary : Ui.Caution), text } };
        if (!ok)
        {
            var again = Ui.Text("Try again with another image", 12, Ui.TextSecondary);
            again.HorizontalAlignment = HorizontalAlignment.Center;
            again.Margin = new Thickness(0, 4, 0, 0);
            inner.Children.Add(again);
        }
        var dash = new Avalonia.Controls.Shapes.Rectangle
        {
            RadiusX = 8,
            RadiusY = 8,
            StrokeThickness = 1.2,
            StrokeDashArray = new() { 5, 4 },
            Stroke = Ui.TextTertiary,
        };
        var zone = new Grid { Height = 140, Cursor = Ui.HandCursor, Background = Brushes.Transparent, Children = { dash, inner } };
        zone.OnClick(ChooseHandFile);
        DragDrop.SetAllowDrop(zone, true);
        DragDrop.AddDragOverHandler(zone, (_, e) =>
        {
            dash.Stroke = Ui.Accent;
            e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        });
        DragDrop.AddDragLeaveHandler(zone, (_, _) => dash.Stroke = Ui.TextTertiary);
        DragDrop.AddDropHandler(zone, (_, e) =>
        {
            if (e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                LoadDraft(path);
            }
        });
        return zone;
    }

    private Control DraftPreview(HandMaker.Result d)
    {
        var image = new Image { Source = new CroppedBitmap(HandAsset.ToBitmap(d.Image), new PixelRect(112, 90, 800, 1000)), Width = 144, Height = 180 };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        var picture = new Border
        {
            Child = image,
            Padding = new Thickness(13, 10),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xCF, 0xB5)),
            VerticalAlignment = VerticalAlignment.Top,
        };
        var name = new TextBox { Text = handName, Width = 220, MaxLength = 16, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        name.TextChanged += (_, _) => handName = name.Text ?? "";
        var note = Ui.Text("It should show the back of the hand, like the ones in TinyHand. If you see the palm, try another image.", 12, Ui.TextSecondary);
        note.MaxWidth = 320;
        note.HorizontalAlignment = HorizontalAlignment.Left;
        note.Margin = new Thickness(0, 12);
        var other = Ui.LinkButton("Use another image", ChooseHandFile, 13);
        other.Margin = new Thickness(14, 0, 0, 0);
        other.VerticalAlignment = VerticalAlignment.Center;
        var right = new StackPanel
        {
            Margin = new Thickness(22, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.Text("Name", 12, Ui.TextSecondary, FontWeight.Medium), name, note,
                new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Button("Add hand", SaveDraft, accent: true), other } },
            },
        };
        Grid.SetColumn(right, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { picture, right } };
    }

    private async void CopyPrompt()
    {
        try
        {
            await Clipboard!.SetTextAsync(HandMaker.Prompt(handIdea));
        }
        catch (Exception e)
        {
            Log.Write($"clipboard failed: {e.Message}");
            return;
        }
        promptCopied = true;
        ShowPage();
        await Task.Delay(1600);
        promptCopied = false;
        if (makingHand)
        {
            ShowPage();
        }
    }

    private async void ChooseHandFile()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Pick the PNG of your hand",
                FileTypeFilter = new[] { new FilePickerFileType("Images") { Patterns = new[] { "*.png", "*.webp" }, MimeTypes = new[] { "image/png", "image/webp" } }, FilePickerFileTypes.All },
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                LoadDraft(path);
            }
        }
        catch (Exception e)
        {
            Log.Write($"file dialog failed: {e.Message}");
            draftError = "TinyHand couldn't open a file dialog. Drop the PNG here instead.";
            ShowPage();
        }
    }

    private void LoadDraft(string path)
    {
        try
        {
            draft = HandMaker.Make(path);
            draftError = null;
            handName = CustomHands.SuggestedName(path);
        }
        catch (HandMaker.Problem p)
        {
            draft = null;
            draftError = p.Message;
        }
        catch (Exception e)
        {
            Log.Write($"hand draft failed: {e}");
            draft = null;
            draftError = "TinyHand couldn't read that file.";
        }
        ShowPage();
    }

    private void SaveDraft()
    {
        if (draft == null)
        {
            return;
        }
        try
        {
            var style = CustomHands.Add(draft.Png, draft.Ink, handName);
            var pinned = Preferences.PinnedStyles.ToList();
            if (pinned.Count < Preferences.MaxPinned)
            {
                pinned.Insert(Math.Max(0, pinned.Count - (pinned.LastOrDefault()?.IsLaser == true ? 1 : 0)), style);
                Preferences.PinnedStyles = pinned;
                handMessage = $"{style.Title} is in your toolbar.";
            }
            else
            {
                handMessage = $"{style.Title} is ready. Click it to add it to the toolbar.";
            }
            PointerStyle.Saved = style;
            draft = null;
            handIdea = "";
            makingHand = false;
        }
        catch (Exception e)
        {
            Log.Write($"save hand failed: {e}");
            draft = null;
            draftError = "TinyHand couldn't save that hand.";
        }
        ShowPage();
    }

    // ---- Appearance --------------------------------------------------------------------------

    private static Control AppearancePage()
    {
        var slider = new Slider
        {
            Minimum = Preferences.PointerSizeMin,
            Maximum = Preferences.PointerSizeMax,
            Value = Preferences.PointerSize,
            Width = 200,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0),
        };
        slider.ValueChanged += (_, e) => Preferences.PointerSize = e.NewValue;
        var size = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Glyph(Icons.Hand, 12, Ui.TextSecondary), slider, Ui.Glyph(Icons.Hand, 20, Ui.TextSecondary) } };
        var shadow = new ToggleSwitch(Preferences.ShowShadow);
        shadow.Toggled += on => Preferences.ShowShadow = on;
        return Ui.Card("Pointer", Ui.Row("Size", null, size), Ui.Row("Shadow under the pointer", null, shadow));
    }

    // ---- Drawing -----------------------------------------------------------------------------

    private Control DrawingPage()
    {
        var swatches = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var choice in Enum.GetValues<InkChoice>())
        {
            var dot = Ui.Picture(Icons.InkDot(choice.Color()), 40);
            dot.Margin = new Thickness(-8);
            swatches.Children.Add(new Border
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(2, 0),
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(2),
                BorderBrush = Preferences.InkChoice == choice ? Ui.Accent : Brushes.Transparent,
                Background = Brushes.Transparent,
                Cursor = Ui.HandCursor,
                Child = dot,
            }.Tip(choice.Title()).OnClick(() =>
            {
                Preferences.InkChoice = choice;
                ShowPage();
            }));
        }
        var fade = Ui.Combo(new[]
        {
            ("After 3 seconds", 3.0), ("After 6 seconds", 6.0), ("After 10 seconds", 10.0), ("Keep until cleared", 0.0),
        }, Preferences.FadeSeconds, v => Preferences.FadeSeconds = v);
        var inkButton = new ToggleSwitch(Preferences.ShowInkButton);
        inkButton.Toggled += on => Preferences.ShowInkButton = on;

        return Ui.Card("Ink",
            Ui.Row("Ink colour",
                Preferences.InkChoice == InkChoice.Match ? "Matches each pointer." : $"All pointers draw in {Preferences.InkChoice.Title().ToLowerInvariant()}.",
                swatches),
            Ui.Row("Lines fade", $"Clear them any time with {Preferences.ClearShortcut.Display}.", fade),
            Ui.Row("Ink button in the toolbar", "Change the colour while you present.", inkButton));
    }

    // ---- Sound -------------------------------------------------------------------------------

    private Control SoundPage()
    {
        preview ??= new TapSound(Preferences.TapSound);
        preview.Warm();
        bool on = Preferences.HandSound;
        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, -8, 0) };
        grid.Children.Add(SoundTile("Off", Icons.Mute, !on, () =>
        {
            Preferences.HandSound = false;
            ShowPage();
        }));
        foreach (var c in Enum.GetValues<TapSoundChoice>())
        {
            grid.Children.Add(SoundTile(c.Title(), Icons.Wave, on && Preferences.TapSound == c, () =>
            {
                Preferences.TapSound = c;
                Preferences.HandSound = true;
                preview.Choice = c;
                preview.Play();
                ShowPage();
            }));
        }
        var hint = Ui.Text("Click a sound to hear it. It plays each time the hand taps.", 12, Ui.TextSecondary);
        hint.Margin = new Thickness(2, 8, 0, 0);
        var laser = new ToggleSwitch(Preferences.LaserSound) { IsEnabled = on };
        laser.Toggled += v => Preferences.LaserSound = v;
        var card = Ui.Card(null, Ui.Row("Laser dot taps too", "Off by default, for quiet pointing.", laser));
        card.Opacity = on ? 1 : 0.5;
        return Column(24, new StackPanel { Children = { Ui.SectionHeader("Tap sound"), grid, hint } }, card);
    }

    private static Control SoundTile(string title, string glyph, bool selected, Action action)
    {
        var brush = selected ? Ui.TextPrimary : Ui.TextSecondary;
        var t = Ui.Text(title, 13, brush, selected ? FontWeight.SemiBold : FontWeight.Normal);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.Margin = new Thickness(0, 8, 0, 0);
        return new Border
        {
            Child = new StackPanel { Children = { Ui.Glyph(glyph, 22, brush), t } },
            Padding = new Thickness(0, 14),
            Margin = new Thickness(0, 0, 8, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(selected ? 2 : 1),
            Background = Ui.CardBackground,
            BorderBrush = selected ? Ui.Accent : Ui.CardStroke,
            Cursor = Ui.HandCursor,
        }.OnClick(action);
    }

    // ---- About -------------------------------------------------------------------------------

    private Control AboutPage()
    {
        var header = new DockPanel();
        var check = Updater.IsAvailable
            ? Ui.Button("Check for updates", () => Updater.CheckNow(interactive: true))
            : Ui.Button("Latest release", () => Ui.OpenUrl(Updater.RepoUrl + "/releases/latest"));
        check.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(check, Dock.Right);
        header.Children.Add(check);
        var icon = Ui.Picture(Icons.AppIcon, 72);
        DockPanel.SetDock(icon, Dock.Left);
        header.Children.Add(icon);
        header.Children.Add(new StackPanel
        {
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.Text("TinyHand", 20, weight: FontWeight.Bold),
                Ui.Text($"Version {AppController.Version}", 13, Ui.TextSecondary),
                Ui.Text("A tiny hand for your PC. Free and open source.", 13, Ui.TextSecondary),
            },
        });

        var reset = Ui.LinkButton("Reset all settings…", ResetAll, 12);
        DockPanel.SetDock(reset, Dock.Right);
        var footer = new DockPanel
        {
            Children =
            {
                reset,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 16,
                    Children =
                    {
                        Ui.LinkButton("Open settings folder", () => Ui.OpenUrl(Paths.RoamingData), 12),
                        Ui.LinkButton("Open log", () => Ui.OpenUrl(Log.FilePath), 12),
                    },
                },
            },
        };
        return Column(24, header,
            Ui.Card(null,
                LinkRow("Source code", "github.com/OmiChrome/tinyhand-win", Updater.RepoUrl),
                LinkRow("Original app", "tinyhand.app", "https://tinyhand.app"),
                LinkRow("Original source", "github.com/nilbuild/tinyhand", "https://github.com/nilbuild/tinyhand"),
                LinkRow("License", "MIT", Updater.RepoUrl + "/blob/main/LICENSE"),
                LinkRow("Icons", "Lucide, ISC License", "https://lucide.dev/license")),
            footer);
    }

    private static Control LinkRow(string title, string detail, string url) => new Border
    {
        Cursor = Ui.HandCursor,
        Child = Ui.Row(title, null, new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { Ui.Text(detail, 13, Ui.TextSecondary), Ui.Glyph(Icons.OpenExternal, 13, Ui.TextSecondary) },
        }),
    }.OnHover(Ui.SubtleHover).OnClick(() => Ui.OpenUrl(url));

    private async void ResetAll()
    {
        var ask = new Window
        {
            Title = "Reset all settings?",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background,
            Icon = Icon,
        };
        var ok = Ui.Button("Reset", () => ask.Close(true), accent: true);
        var cancel = Ui.Button("Cancel", () => ask.Close(false));
        cancel.IsCancel = true;
        ask.Content = new StackPanel
        {
            Margin = new Thickness(24, 20),
            Spacing = 10,
            Children =
            {
                Ui.Text("Reset all settings?", 16, weight: FontWeight.SemiBold),
                Ui.Text("Shortcuts, toolbar pointers, size, shadow, drawing and sound go back to how they were at first. Open at sign-in stays as it is.", 13, Ui.TextSecondary),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { cancel, ok } },
            },
        };
        if (!await ask.ShowDialog<bool>(this))
        {
            return;
        }
        Preferences.ResetAll();
        ApplyToggleShortcut?.Invoke(Shortcut.ToggleDefault);
        ApplyClearShortcut?.Invoke(Shortcut.ClearDefault);
        shortcutError = null;
        pinMessage = null;
        ShowPage();
    }
}
