using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace ThixGit.Controls;

/// <summary>
/// The menu of ThixGit's main window in MatDesktop's look (layout 2: one column instead of the menu plus a refs sidebar – like ThixPaper's
/// DocumentSidebar): at the top, scrolling, the part of the open repository (<see cref="RepositoryContent"/>: Änderungen, Verlauf, Pull
/// Requests, Branches, Remotes, Tags, Stashes …); below a line the pages (<see cref="Items"/>: Repositories, Profile, Konten) and
/// Einstellungen (kept short), the program's <see cref="Foot"/> (the state of the repository and of the cloud), a waiting update and the version
/// (About) with the fold button. Folded to a rail of 68 px only the icons show. The behaviour of MatDesktop's <see cref="MatNav"/>
/// (widths, the title bar's brand, the texts of the foot) – MatDesktop's own menu has no room for a scrolling part.
/// </summary>
public sealed class MainNav : Border
{
    private readonly StackPanel _items = new() { Spacing = 2 };
    private readonly Border _itemsLine = Line();
    private readonly ContentControl _settingsHost = new();
    private readonly ContentControl _repositoryHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ContentControl _footHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _versionText = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly Button _version = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _updateText = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _update = new() { HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Button _fold = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _foot = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
    private readonly ScrollViewer _scroll;
    private readonly List<MatNavItem> _itemList = [];
    private MatNavItem? _settings;
    private TopLevel? _topLevel;
    private double _windowWidth = 1280;
    private bool _isFolded;
    private string? _updateVersion;
    private string _channel = MatVersion.Release;
    private string? _foldShortcut;

    public MainNav()
    {
        BorderThickness = new Thickness(0, 0, 1, 0);
        this.Use(BackgroundProperty, "Mat.NavBg");
        this.Use(BorderBrushProperty, "Mat.Border");
        _version.Themed("MatButton.Link");
        _update.Themed("MatButton.Link");
        _fold.Themed("MatButton.Icon");
        _version.Content = _versionText;
        _update.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new MatIcon { Icon = "download", Size = 16 }, _updateText } };
        _version.Click += (_, _) => AboutRequested?.Invoke(this, EventArgs.Empty);
        _update.Click += (_, _) => UpdateRequested?.Invoke(this, EventArgs.Empty);
        _fold.Click += (_, _) => IsFolded = !IsFolded;
        _foot.Children.Add(_version);
        Grid.SetColumn(_fold, 1);
        _foot.Children.Add(_fold);

        _scroll = new ScrollViewer
        {
            Content = _repositoryHost,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, -8, 0),
            Padding = new Thickness(0, 0, 8, 0),
        };
        // the fixed part kept short (the repository's groups above need the room): Einstellungen follows the pages without a line of its own
        var bottom = new StackPanel { Spacing = 2, Children = { _itemsLine, _items, _settingsHost, _footHost, _update, _foot } };
        var dock = new DockPanel { Margin = new Thickness(12, 14, 12, 12) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(_scroll);
        Child = dock;
        AutomationProperties.SetName(this, T("Menü", "Menu"));
        Refresh();
    }

    /// <summary>An item of <see cref="Items"/> or <see cref="Settings"/> was chosen; it is the current one now.</summary>
    public event EventHandler<MatNavItem>? ItemInvoked;

    public event EventHandler? AboutRequested;

    public event EventHandler? UpdateRequested;

    /// <summary>The menu was folded or opened (remember it).</summary>
    public event EventHandler<bool>? FoldChanged;

    /// <summary>The pages below the repository's part (Repositories, Profile, Konten), in their order.</summary>
    public IReadOnlyList<MatNavItem> Items => _itemList;

    public MatNavItem? Settings
    {
        get => _settings;
        set
        {
            if (_settings is not null)
            {
                _settings.Click -= OnItemClick;
            }

            _settings = value;
            if (_settings is not null)
            {
                _settings.Click += OnItemClick;
                _settings.IsFolded = _isFolded;
            }

            _settingsHost.Content = _settings;
        }
    }

    /// <summary>The part of the open repository at the top (it scrolls); null: none open.</summary>
    public Control? RepositoryContent
    {
        get => _repositoryHost.Content as Control;
        set
        {
            _repositoryHost.Content = value;
            _itemsLine.IsVisible = value is not null;
            _scroll.Offset = default;
        }
    }

    /// <summary>The program's own part above the version (the state of the repository and of the cloud).</summary>
    public Control? Foot
    {
        get => _footHost.Content as Control;
        set => _footHost.Content = value;
    }

    public MatTitleBar? TitleBar { get; set; }

    public string AppName { get; set; } = "ThixGit";

    public string Version
    {
        get => _version.Tag as string ?? "0.0.0";
        set
        {
            _version.Tag = value;
            Refresh();
        }
    }

    public string Channel
    {
        get => _channel;
        set
        {
            _channel = value;
            Refresh();
        }
    }

    public string? FoldShortcut
    {
        get => _foldShortcut;
        set
        {
            _foldShortcut = value;
            Refresh();
        }
    }

    public Button VersionButton => _version;

    public Button FoldButton => _fold;

    public Button UpdateButton => _update;

    /// <summary>The version of an update that waits (a link above the version), or null.</summary>
    public string? UpdateVersion
    {
        get => _updateVersion;
        set
        {
            _updateVersion = value;
            Refresh();
        }
    }

    public bool IsFolded
    {
        get => _isFolded;
        set
        {
            if (_isFolded == value)
            {
                return;
            }

            _isFolded = value;
            Refresh();
            FoldChanged?.Invoke(this, value);
        }
    }

    /// <summary>The current page item, or null (the repository shows: its own part marks what is current).</summary>
    public MatNavItem? Current => _itemList.Append(_settings).FirstOrDefault(item => item?.IsCurrent == true);

    public void SetItems(params MatNavItem[] items)
    {
        foreach (var item in _itemList)
        {
            item.Click -= OnItemClick;
        }

        _itemList.Clear();
        _items.Children.Clear();
        foreach (var item in items)
        {
            item.Click += OnItemClick;
            item.IsFolded = _isFolded;
            _itemList.Add(item);
            _items.Children.Add(item);
        }
    }

    /// <summary>Makes <paramref name="item"/> the current page item (null: none).</summary>
    public void Select(MatNavItem? item)
    {
        foreach (var each in _itemList.Append(_settings).OfType<MatNavItem>())
        {
            each.IsCurrent = each == item;
        }
    }

    public void ApplyWindowWidth(double windowWidth)
    {
        _windowWidth = windowWidth;
        Width = MatNav.WidthFor(_isFolded, windowWidth);
        if (TitleBar is not null)
        {
            TitleBar.BrandWidth = Width;
            TitleBar.IsNameVisible = !_isFolded || OperatingSystem.IsMacOS();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.SizeChanged += OnTopLevelSizeChanged;
            ApplyWindowWidth(_topLevel.ClientSize.Width > 0 ? _topLevel.ClientSize.Width : _windowWidth);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
        {
            _topLevel.SizeChanged -= OnTopLevelSizeChanged;
            _topLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelSizeChanged(object? sender, SizeChangedEventArgs e) => ApplyWindowWidth(e.NewSize.Width);

    private void OnItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MatNavItem item)
        {
            Select(item);
            ItemInvoked?.Invoke(this, item);
        }
    }

    /// <summary>The foot (as MatDesktop's menu): open, the version and the fold button side by side; folded, an info icon above the fold button.</summary>
    private void Refresh()
    {
        var folded = _isFolded;
        foreach (var item in _itemList.Append(_settings).OfType<MatNavItem>())
        {
            item.IsFolded = folded;
        }

        var version = MatVersion.Format(Version, Channel);
        var about = MatText.Format("nav.about", AppName);
        _versionText.Text = version;
        _version.Content = folded ? new MatIcon { Icon = "info", Size = 18 } : _versionText;
        ToolTip.SetTip(_version, $"{about} – {version}");
        AutomationProperties.SetName(_version, folded ? about : version);
        _version.HorizontalAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        _version.Margin = folded ? new Thickness(0) : new Thickness(8, 0, 0, 0);
        Grid.SetColumnSpan(_version, folded ? 2 : 1);

        var update = string.IsNullOrWhiteSpace(_updateVersion) ? null : _updateVersion.Trim();
        _update.IsVisible = update is not null;
        _updateText.Text = update is null ? string.Empty : MatText.Format("nav.update", update);
        _updateText.IsVisible = !folded;
        var available = update is null ? null : MatText.Format("nav.updateAvailable", update);
        ToolTip.SetTip(_update, available);
        AutomationProperties.SetName(_update, available ?? string.Empty);
        _update.HorizontalAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        _update.Margin = folded ? new Thickness(0, 0, 0, 6) : new Thickness(8, 0, 0, 6);

        _fold.Content = new MatIcon { Icon = "sidebar", Size = 18 };
        var action = MatText.Get(folded ? "nav.unfold" : "nav.fold");
        ToolTip.SetTip(_fold, string.IsNullOrWhiteSpace(FoldShortcut) ? action : $"{action} ({FoldShortcut.Trim()})");
        AutomationProperties.SetName(_fold, action);
        Grid.SetRow(_fold, folded ? 1 : 0);
        Grid.SetColumn(_fold, folded ? 0 : 1);
        Grid.SetColumnSpan(_fold, folded ? 2 : 1);
        _fold.HorizontalAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        _fold.Margin = folded ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        ApplyWindowWidth(_windowWidth);
    }

    private static Border Line() => new Border { Height = 1, Margin = new Thickness(12, 8, 12, 8) }.Use(Border.BackgroundProperty, "Mat.Border");
}
