using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace ThixGit.Controls;

/// <summary>How a tab's (or a menu entry's) number is tinted: quiet, the accent (something waits), a warning (conflicts, a merge runs), info (to fetch).</summary>
public enum TabBadgeState
{
    Quiet,
    Accent,
    Warning,
    Info,
}

/// <summary>
/// One tab of a <see cref="ContentTabs"/>: its key (opening the same key again shows the open tab), icon, title, an optional number and its
/// content (kept alive while the tab is open). Fixed tabs (<see cref="IsClosable"/> false) stay; the others close with ×, a middle click or
/// Ctrl/Cmd+W.
/// </summary>
public sealed class ContentTab
{
    private readonly MatIcon _icon = new() { Size = 15, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 };
    private readonly TextBlock _badgeText = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _badge = new() { Padding = new Thickness(7, 0), MinWidth = 20, Height = 18, VerticalAlignment = VerticalAlignment.Center };
    private string _titleValue;
    private string? _badgeValue;
    private TabBadgeState _badgeState;

    public ContentTab(string key, string icon, string title, Control content, bool isClosable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(content);
        Key = key;
        Content = content;
        IsClosable = isClosable;
        _titleValue = title;
        _icon.Icon = icon;
        _title.Text = title;
        _badgeText.Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs");
        _badge.Child = _badgeText;
        _badge.Use(Border.CornerRadiusProperty, "Mat.RadiusPill");
        _badge.IsVisible = false;
        CloseButton = new Button
        {
            Content = new MatIcon { Icon = "x", Size = 12 },
            Width = 20,
            Height = 20,
            MinHeight = 20,
            Padding = new Thickness(0),
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsVisible = isClosable,
        }.Themed("MatButton.Icon");
        ToolTip.SetTip(CloseButton, F("Schließen ({0}+W)", "Close ({0}+W)", Ui.CommandKey.Name));
        AutomationProperties.SetName(CloseButton, F("{0} schließen", "Close {0}", title));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center, Children = { _icon, _title, _badge, CloseButton } };
        Header = new Border
        {
            Child = row,
            Padding = new Thickness(isClosable ? 12 : 14, 0, isClosable ? 6 : 14, 0),
            Height = 38,
            BorderThickness = new Thickness(0, 0, 0, 2),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
        };
        AutomationProperties.SetName(Header, title);
        UpdateBadgeLook();
    }

    public string Key { get; }

    public Control Content { get; }

    public bool IsClosable { get; }

    /// <summary>The header in the strip (tests: clicks, middle clicks).</summary>
    public Border Header { get; }

    public Button CloseButton { get; }

    public string Icon
    {
        get => _icon.Icon ?? "";
        set => _icon.Icon = value;
    }

    public string Title
    {
        get => _titleValue;
        set
        {
            _titleValue = value;
            _title.Text = value;
            AutomationProperties.SetName(Header, Badge is { Length: > 0 } badge ? $"{value} ({badge})" : value);
            AutomationProperties.SetName(CloseButton, F("{0} schließen", "Close {0}", value));
        }
    }

    /// <summary>The number beside the title (null or empty: none).</summary>
    public string? Badge
    {
        get => _badgeValue;
        set
        {
            _badgeValue = value;
            _badgeText.Text = value ?? "";
            _badge.IsVisible = !string.IsNullOrEmpty(value);
            Title = _titleValue;
        }
    }

    public TabBadgeState BadgeState
    {
        get => _badgeState;
        set
        {
            _badgeState = value;
            UpdateBadgeLook();
        }
    }

    /// <summary>The tooltip of the header (the full title of a shortened one).</summary>
    public string? Tip
    {
        get => ToolTip.GetTip(Header) as string;
        set => ToolTip.SetTip(Header, value);
    }

    internal bool IsSelected { get; private set; }

    internal bool IsHovered { get; set; }

    /// <summary>What gets the keyboard when this tab shows again after the selected one was closed (null: the content itself, when it can).</summary>
    public Func<Control?>? FocusTarget { get; set; }

    /// <summary>When the tab was opened (the oldest closable tab goes first when there are too many).</summary>
    internal long OpenedOrder { get; set; }

    internal void Paint(bool selected)
    {
        IsSelected = selected;
        Header.Use(Border.BackgroundProperty, selected ? "Mat.Surface" : IsHovered ? "Mat.Surface3" : "Mat.Surface2");
        Header.Use(Border.BorderBrushProperty, selected ? "Mat.Accent" : IsHovered ? "Mat.Surface3" : "Mat.Surface2");
        _title.Use(TextBlock.ForegroundProperty, selected ? "Mat.Text" : "Mat.TextMuted");
        _title.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
        _icon.Use(MatIcon.ForegroundProperty, selected ? "Mat.AccentText" : "Mat.TextMuted");
        CloseButton.Opacity = selected || IsHovered ? 1 : 0.45;
    }

    private void UpdateBadgeLook()
    {
        var (background, foreground) = _badgeState switch
        {
            TabBadgeState.Accent => ("Mat.AccentSoft", "Mat.AccentText"),
            TabBadgeState.Warning => ("Mat.WarningBg", "Mat.WarningText"),
            TabBadgeState.Info => ("Mat.InfoBg", "Mat.InfoText"),
            _ => ("Mat.Surface3", "Mat.TextMuted"),
        };
        _badge.Use(Border.BackgroundProperty, background);
        _badgeText.Use(TextBlock.ForegroundProperty, foreground);
    }
}

/// <summary>
/// A strip of tabs above their content, like the tabs of an editor: fixed tabs first, then the tabs opened later (each with ×). One instance per
/// place (several work side by side – nothing is static). The contents stay alive while their tab is open; only the selected one is visible.
/// A middle click or × closes a closable tab, <see cref="HandleKey"/> takes Ctrl/Cmd+W (close the selected closable tab) and
/// Ctrl+PageUp / Ctrl+PageDown (the previous / next tab); at most <see cref="MaxClosable"/> closable tabs stay open – opening one more closes
/// the oldest.
/// </summary>
public sealed class ContentTabs : UserControl
{
    public const int DefaultMaxClosable = 8;

    private readonly List<ContentTab> _tabs = [];

    /// <summary>The tabs in the order they were selected, the last one last (closing the selected tab goes back to the one before).</summary>
    private readonly List<ContentTab> _selectionOrder = [];
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal, Spacing = 0 };
    private readonly Panel _host = new();
    private readonly ScrollViewer _stripScroll;
    private long _openCounter;

    public ContentTabs()
    {
        _stripScroll = new ScrollViewer
        {
            Content = _strip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var bar = new Border
        {
            Child = _stripScroll,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 0, 8, 0),
        }.Use(Border.BackgroundProperty, "Mat.Surface2").Use(Border.BorderBrushProperty, "Mat.Border");
        StripBar = bar;
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        layout.Children.Add(bar);
        Grid.SetRow(_host, 1);
        layout.Children.Add(_host);
        Content = layout;
        AutomationProperties.SetName(_strip, "Tabs");
    }

    /// <summary>The bar with the headers (tests, snapshots).</summary>
    public Border StripBar { get; }

    /// <summary>How many closable tabs may be open at once.</summary>
    public int MaxClosable { get; set; } = DefaultMaxClosable;

    public IReadOnlyList<ContentTab> Tabs => _tabs;

    public ContentTab? Selected { get; private set; }

    /// <summary>Another tab was selected.</summary>
    public event EventHandler<ContentTab>? SelectionChanged;

    /// <summary>A tab was closed (its content left the strip).</summary>
    public event EventHandler<ContentTab>? TabClosed;

    public ContentTab? Find(string key) => _tabs.FirstOrDefault(tab => tab.Key == key);

    /// <summary>
    /// Adds a tab (a key that is open already: that tab is selected and returned instead – the new content is not used). Closable tabs come after
    /// the fixed ones; beyond <see cref="MaxClosable"/> the oldest closable tab that is not selected closes.
    /// </summary>
    public ContentTab Add(ContentTab tab, bool select = true)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (Find(tab.Key) is { } open)
        {
            if (select)
            {
                Select(open);
            }

            return open;
        }

        tab.OpenedOrder = ++_openCounter;
        _tabs.Add(tab);
        tab.Content.IsVisible = false;
        _host.Children.Add(tab.Content);
        _strip.Children.Add(tab.Header);
        Wire(tab);
        tab.Paint(false);

        var closable = _tabs.Where(each => each.IsClosable).ToList();
        while (closable.Count > MaxClosable)
        {
            var oldest = closable.Where(each => each != tab && each != Selected).OrderBy(each => each.OpenedOrder).FirstOrDefault();
            if (oldest is null)
            {
                break;
            }

            Close(oldest);
            closable.Remove(oldest);
        }

        if (select || Selected is null)
        {
            Select(tab);
        }

        return tab;
    }

    public void Select(ContentTab tab)
    {
        if (!_tabs.Contains(tab))
        {
            return;
        }

        var changed = Selected != tab;
        Selected = tab;
        _selectionOrder.Remove(tab);
        _selectionOrder.Add(tab);
        foreach (var each in _tabs)
        {
            each.Content.IsVisible = each == tab;
            each.Paint(each == tab);
        }

        tab.Header.BringIntoView();
        if (changed)
        {
            SelectionChanged?.Invoke(this, tab);
        }
    }

    public void Select(string key)
    {
        if (Find(key) is { } tab)
        {
            Select(tab);
        }
    }

    /// <summary>Closes a closable tab (a fixed one stays: false); when it was the selected one, the tab selected before it shows again.</summary>
    public bool Close(ContentTab tab)
    {
        if (!tab.IsClosable || !_tabs.Contains(tab))
        {
            return false;
        }

        var index = _tabs.IndexOf(tab);
        var wasSelected = Selected == tab;
        _tabs.Remove(tab);
        _selectionOrder.Remove(tab);
        _strip.Children.Remove(tab.Header);
        _host.Children.Remove(tab.Content);
        if (wasSelected)
        {
            Selected = null;
            if (_tabs.Count > 0)
            {
                Select(_selectionOrder.LastOrDefault() ?? _tabs[Math.Clamp(index - 1, 0, _tabs.Count - 1)]);
            }
        }

        TabClosed?.Invoke(this, tab);
        // the closed tab had the keyboard (Ctrl/Cmd+W): the tab shown now takes it – ↑/↓ work on at once
        if (wasSelected && Selected is { } shown)
        {
            (shown.FocusTarget?.Invoke() ?? shown.Content).Focus();
        }

        return true;
    }

    /// <summary>Closes the selected tab when it is closable.</summary>
    public bool CloseSelected() => Selected is { IsClosable: true } selected && Close(selected);

    /// <summary>The next (+1) or previous (−1) tab, round.</summary>
    public void SelectNext(int step)
    {
        if (_tabs.Count == 0)
        {
            return;
        }

        var index = Selected is null ? 0 : _tabs.IndexOf(Selected);
        Select(_tabs[((index + step) % _tabs.Count + _tabs.Count) % _tabs.Count]);
    }

    /// <summary>Ctrl/Cmd+W, Ctrl+PageUp, Ctrl+PageDown; true when the key was this strip's.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.W && e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier) && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            return CloseSelected();
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.PageUp or Key.PageDown)
        {
            SelectNext(e.Key == Key.PageDown ? 1 : -1);
            return true;
        }

        return false;
    }

    private void Wire(ContentTab tab)
    {
        tab.Header.PointerEntered += (_, _) =>
        {
            tab.IsHovered = true;
            tab.Paint(tab == Selected);
        };
        tab.Header.PointerExited += (_, _) =>
        {
            tab.IsHovered = false;
            tab.Paint(tab == Selected);
        };
        tab.Header.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var properties = e.GetCurrentPoint(tab.Header).Properties;
            if (properties.IsMiddleButtonPressed)
            {
                e.Handled = true;
                Close(tab);
            }
            else if (properties.IsLeftButtonPressed)
            {
                Select(tab);
            }
        }, RoutingStrategies.Bubble);
        tab.CloseButton.Click += (_, e) =>
        {
            e.Handled = true;
            Close(tab);
        };
    }
}
