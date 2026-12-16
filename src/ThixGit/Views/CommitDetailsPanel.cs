using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Core.Business;
using ThixGit.Core.Git;

namespace ThixGit.Views;

/// <summary>
/// The right panel for a commit: its subject and body, the author with an initials avatar (the lane colour of the graph), the dates, the
/// SHA with "Kopieren", the parents as links, and the changed files (flat or as a tree, +/− counts). A click on a file raises
/// <see cref="FileActivated"/> – the view shows its diff in the centre. Also shows a comparison of two commits (<see cref="ShowComparison"/>).
/// </summary>
public sealed class CommitDetailsPanel : UserControl
{
    private readonly string _root;
    private readonly TextBlock _caption = RepoUi.Caption("Commit");
    private readonly SelectableTextBlock _sha = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _copy = RepoUi.IconButton("copy", T("SHA kopieren", "Copy SHA"), 26, 14);
    private readonly SelectableTextBlock _subject = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly SelectableTextBlock _body = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ContentControl _avatar = new();
    private readonly TextBlock _author = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _authored = RepoUi.Muted();
    private readonly TextBlock _committed = RepoUi.Muted();
    private readonly WrapPanel _parents = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _parentsRow;
    private readonly StackPanel _person;
    private readonly TextBlock _filesSummary = RepoUi.Muted();
    private readonly Button _flat = RepoUi.IconButton("list", T("Als Liste", "As list"), 26, 14);
    private readonly Button _tree = RepoUi.IconButton("folder", T("Als Baum (nach Ordnern)", "As tree (by folder)"), 26, 14);
    private readonly TextBlock _loading = RepoUi.Muted(T("Lädt …", "Loading …"));
    private int _version;

    public CommitDetailsPanel(string root)
    {
        _root = root;
        _sha.Use(SelectableTextBlock.FontFamilyProperty, "Mat.Mono").Use(SelectableTextBlock.FontSizeProperty, "Mat.FontSizeSm")
            .Use(SelectableTextBlock.ForegroundProperty, "Mat.TextMuted");
        _subject.Use(SelectableTextBlock.FontSizeProperty, "Mat.FontSizeLg").Use(SelectableTextBlock.ForegroundProperty, "Mat.Text");
        _body.Use(SelectableTextBlock.FontSizeProperty, "Mat.FontSizeSm").Use(SelectableTextBlock.ForegroundProperty, "Mat.TextMuted");
        _author.Use(TextBlock.FontSizeProperty, "Mat.FontSizeSm");
        _copy.Click += async (_, _) =>
        {
            if (Sha is { } sha)
            {
                await Ui.CopyTextAsync(this, sha);
            }
        };
        _flat.Click += (_, _) => SetTree(false);
        _tree.Click += (_, _) => SetTree(true);
        Files.FileActivated += (_, file) => FileActivated?.Invoke(this, file);

        OpenInTabButton.IsVisible = false;
        OpenInTabButton.Click += (_, _) => OpenInTabRequested?.Invoke(this, EventArgs.Empty);
        // the parents beside the SHA, the author with the date on one line, the body last: the header stays short below the graph
        var shaRow = new DockPanel { Children = { _caption } };
        DockPanel.SetDock(_caption, Dock.Left);
        _caption.Margin = new Thickness(0, 0, 10, 0);
        var shaButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _copy, OpenInTabButton } };
        DockPanel.SetDock(shaButtons, Dock.Right);
        shaRow.Children.Add(shaButtons);
        _parentsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { RepoUi.Muted(T("Eltern", "Parents")), _parents },
        };
        shaRow.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _sha, _parentsRow } });

        var names = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { _author, _authored, _committed } };
        _person = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _avatar, names } };

        var header = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(18, 10, 14, 10),
            Children = { shaRow, _subject, _person, _body },
        };

        var filesHead = new DockPanel { Margin = new Thickness(18, 8, 12, 4) };
        var switches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _flat, _tree } };
        DockPanel.SetDock(switches, Dock.Right);
        filesHead.Children.Add(switches);
        filesHead.Children.Add(_filesSummary);

        // the header takes at most half of the panel (a long message scrolls): the files keep their room below
        var headerScroll = new ScrollViewer { Content = header, MaxHeight = 320, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        SizeChanged += (_, e) => headerScroll.MaxHeight = Math.Max(110, e.NewSize.Height * 0.55);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") };
        layout.Children.Add(headerScroll);
        var line = RepoUi.Line();
        Grid.SetRow(line, 1);
        layout.Children.Add(line);
        Grid.SetRow(filesHead, 2);
        layout.Children.Add(filesHead);
        Files.Margin = new Thickness(8, 0, 8, 8);
        Grid.SetRow(Files, 3);
        layout.Children.Add(Files);
        _loading.Margin = new Thickness(18);
        _loading.IsVisible = false;
        Grid.SetRow(_loading, 3);
        layout.Children.Add(_loading);
        Content = layout;
        AutomationProperties.SetName(this, T("Commit-Details", "Commit details"));
        SetTree(false);
    }

    /// <summary>The commit shown (null: nothing yet, or a comparison).</summary>
    public string? Sha { get; private set; }

    /// <summary>The comparison shown (from, to) – null for a single commit.</summary>
    public (string From, string To)? Comparison { get; private set; }

    public CommitDetails? Details { get; private set; }

    public ChangeList Files { get; } = new(ChangeListKind.Commit);

    /// <summary>
    /// "In neuem Tab öffnen" beside "SHA kopieren" (shown where the details stand below the graph) – a small text button: the diff beside
    /// uses the "external" icon for "Mit Standardprogramm öffnen".
    /// </summary>
    public Button OpenInTabButton { get; } = OpenInTab();

    /// <summary>"In neuem Tab öffnen" was clicked.</summary>
    public event EventHandler? OpenInTabRequested;

    public string SubjectText => _subject.Text ?? "";

    public string BodyText => _body.Text ?? "";

    /// <summary>A file of the commit was clicked.</summary>
    public event EventHandler<FileChange>? FileActivated;

    /// <summary>A parent was clicked: select it in the graph.</summary>
    public event EventHandler<string>? ParentActivated;

    /// <summary>Loading failed (the view shows the error).</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>Loads and shows a commit (nothing happens when it is shown already, unless <paramref name="force"/>).</summary>
    public async Task ShowAsync(string sha, int laneColor, bool force = false)
    {
        if (!force && Sha == sha && Comparison is null && Details is not null)
        {
            return;
        }

        var version = ++_version;
        Sha = sha;
        Comparison = null;
        _loading.IsVisible = Details is null;
        try
        {
            var details = await GitService.CommitDetailsAsync(_root, sha);
            if (version == _version)
            {
                Show(details, laneColor);
            }
        }
        catch (Exception exception) when (exception is GitException or Core.Models.BusinessException)
        {
            if (version == _version)
            {
                // never the old commit's message and files under the new sha – and the next ShowAsync of this sha tries again
                Details = null;
                ShowFailed(sha);
                Failed?.Invoke(this, exception);
            }
        }
        finally
        {
            if (version == _version)
            {
                _loading.IsVisible = false;
            }
        }
    }

    /// <summary>Shows loaded details (tests, snapshots).</summary>
    public void Show(CommitDetails details, int laneColor)
    {
        var commit = details.Commit;
        Details = details;
        Sha = commit.Sha;
        Comparison = null;
        _caption.Text = commit.IsMerge ? T("MERGE-COMMIT", "MERGE COMMIT") : "COMMIT";
        // the short SHA as everywhere else (graph, tab, diff); the copy button copies all 40 characters
        _sha.Text = Short(commit.Sha);
        ToolTip.SetTip(_sha, commit.Sha);
        ToolTip.SetTip(_copy, F("SHA kopieren: {0}", "Copy SHA: {0}", commit.Sha));
        _subject.Text = commit.Subject;
        _body.Text = commit.Body.Trim();
        _body.IsVisible = _body.Text.Length > 0;
        _avatar.Content = RepoUi.Avatar(commit.Author.Name, laneColor, 30);
        _author.Text = $"{commit.Author.Name} · {Ui.FormatDateTime(commit.Author.When)}";
        ToolTip.SetTip(_author, commit.Author.Email);
        _authored.Text = commit.Author.Email;
        var committedApart = commit.Committer.Name != commit.Author.Name || commit.Committer.When != commit.Author.When;
        _committed.Text = committedApart ? F("Committet von {0} · {1}", "Committed by {0} · {1}", commit.Committer.Name, Ui.FormatDateTime(commit.Committer.When)) : "";
        _committed.IsVisible = committedApart;
        _person.IsVisible = true;
        _parents.Children.Clear();
        foreach (var parent in commit.Parents)
        {
            var link = new Button { Content = parent[..Math.Min(7, parent.Length)], FontFamily = MatTheme.MonoFont() }.Themed("MatButton.Link");
            AutomationProperties.SetName(link, T("Eltern-Commit ", "Parent commit ") + parent);
            ToolTip.SetTip(link, T("Diesen Commit zeigen", "Show this commit"));
            link.Click += (_, _) => ParentActivated?.Invoke(this, parent);
            _parents.Children.Add(link);
        }

        _parentsRow.IsVisible = commit.Parents.Count > 0;
        ShowFiles(details.Files);
    }

    /// <summary>Shows the files that differ between two commits ("Mit HEAD vergleichen").</summary>
    public void ShowComparison(string from, string to, IReadOnlyList<FileChange> files)
    {
        ++_version;
        Sha = null;
        Details = null;
        Comparison = (from, to);
        _caption.Text = T("VERGLEICH", "COMPARISON");
        _sha.Text = $"{Short(from)} ↔ {Short(to)}";
        _subject.Text = F("Unterschiede zwischen {0} und {1}", "Differences between {0} and {1}", Short(from), Short(to));
        _body.IsVisible = false;
        _person.IsVisible = false;
        _parentsRow.IsVisible = false;
        ShowFiles(files);
    }

    /// <summary>Loading a commit failed: its short sha, no message, no person, no files (the view's message says why).</summary>
    private void ShowFailed(string sha)
    {
        _caption.Text = "COMMIT";
        _sha.Text = Short(sha);
        ToolTip.SetTip(_sha, sha);
        _subject.Text = T("Der Commit ließ sich nicht laden.", "The commit could not be loaded.");
        _body.Text = "";
        _body.IsVisible = false;
        _person.IsVisible = false;
        _parentsRow.IsVisible = false;
        _parents.Children.Clear();
        _filesSummary.Text = "";
        Files.Files = [];
    }

    private void ShowFiles(IReadOnlyList<FileChange> files)
    {
        var additions = files.Where(file => file.Additions > 0).Sum(file => file.Additions);
        var deletions = files.Where(file => file.Deletions > 0).Sum(file => file.Deletions);
        _filesSummary.Text = files.Count == 0
            ? T("Keine Dateien geändert", "No files changed")
            : F("{0} geändert{1}{2}", "{0} changed{1}{2}", Texts.Count(files.Count, T("Datei", "file"), T("Dateien", "files")), additions > 0 ? $"   +{additions}" : "", deletions > 0 ? $"  −{deletions}" : "");
        Files.Files = files;
    }

    private void SetTree(bool tree)
    {
        Files.IsTree = tree;
        _flat.Opacity = tree ? 0.55 : 1;
        _tree.Opacity = tree ? 1 : 0.55;
    }

    private static string Short(string sha) => sha.Length > 7 && sha.All(Uri.IsHexDigit) ? sha[..7] : sha;

    private static Button OpenInTab()
    {
        var button = new Button
        {
            Content = new Controls.IconLabel { Icon = "plus", Text = T("Als Tab", "As tab"), IconSize = 13, Spacing = 5 },
            Padding = new Thickness(8, 0),
            Height = 26,
            MinHeight = 26,
            VerticalAlignment = VerticalAlignment.Center,
        }.Themed("MatButton.Ghost").Use(Button.FontSizeProperty, "Mat.FontSizeXs");
        AutomationProperties.SetName(button, T("In neuem Tab öffnen", "Open in new tab"));
        ToolTip.SetTip(button, T("In neuem Tab öffnen (Doppelklick auf den Commit im Graph)", "Open in new tab (double-click the commit in the graph)"));
        return button;
    }
}
