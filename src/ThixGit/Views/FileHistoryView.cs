using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Controls.Graph;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>
/// The history of one file: the commits that changed it (<c>GitService.LogAsync</c> with the path – git follows renames) in the table of the
/// app with search and sort above and the pager below, and the diff of the selected commit beside it. A double click (or "Im Graphen zeigen")
/// raises <see cref="CommitActivated"/>. Several per window work.
/// </summary>
public sealed class FileHistoryView : UserControl
{
    /// <summary>How many commits of a file are loaded at most.</summary>
    public const int MaxCommits = 1000;

    private readonly ListToolbar _toolbar = new(T("Commits durchsuchen", "Search commits"), sorts: [T("Neueste zuerst", "Newest first"), T("Älteste zuerst", "Oldest first")]);
    private readonly DataTable _table;
    private readonly DiffView _diff = new();
    private readonly TextBlock _commitTitle = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _commitMeta = new() { FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _showInGraph;
    private readonly GitErrorBar _error = new() { Margin = new Thickness(0, 0, 0, 10) };
    private IReadOnlyList<CommitInfo> _commits = [];
    private int _loadVersion;
    private int _historyVersion;

    public FileHistoryView(string root)
    {
        Root = root;
        _table = new DataTable(
        [
            new TableColumn("Commit", new GridLength(1, GridUnitType.Star), item => Subject((CommitInfo)item)),
            new TableColumn(T("Datum", "Date"), new GridLength(96), item => Muted(GraphText.Relative(((CommitInfo)item).Author.When, Now ?? AppClock.Now))),
        ], T("Commits der Datei", "Commits of the file"), pageSize: 50)
        {
            KeyOf = item => ((CommitInfo)item).Sha,
            EmptyText = T("Keine Commits gefunden.", "No commits found."),
        };
        _table.List.SelectionMode = SelectionMode.Single;
        _table.SelectionChanged += (_, _) => _ = ShowSelectedAsync();
        _table.RowActivated += (_, item) => CommitActivated?.Invoke(this, ((CommitInfo)item).Sha);
        _toolbar.Changed += (_, _) => Fill();
        _toolbar.Search.Width = 220;
        _toolbar.Sort!.MinWidth = 150;

        _showInGraph = PageLayout.Button("commit-graph", T("Im Graphen zeigen", "Show in graph")).Themed("MatButton.Ghost");
        _showInGraph.IsEnabled = false;
        _showInGraph.Click += (_, _) =>
        {
            if (SelectedSha is { } sha)
            {
                CommitActivated?.Invoke(this, sha);
            }
        };

        var left = new DockPanel { Margin = new Thickness(20, 16, 12, 16) };
        DockPanel.SetDock(_toolbar, Dock.Top);
        left.Children.Add(_toolbar);
        left.Children.Add(_table);

        _commitMeta.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        var titles = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _commitTitle, _commitMeta } };
        var head = new DockPanel { Margin = new Thickness(16, 12, 12, 12) };
        DockPanel.SetDock(_showInGraph, Dock.Right);
        head.Children.Add(_showInGraph);
        head.Children.Add(titles);
        var headBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = head }.Use(Border.BorderBrushProperty, "Mat.Border");

        var right = new DockPanel();
        DockPanel.SetDock(headBorder, Dock.Top);
        right.Children.Add(headBorder);
        DockPanel.SetDock(_error, Dock.Top);
        right.Children.Add(_error);
        right.Children.Add(_diff);
        var rightCard = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Child = right }.Use(Border.BorderBrushProperty, "Mat.Border");

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("440,Auto,*") };
        grid.Children.Add(left);
        var splitter = new GridSplitter { Width = 4, ResizeDirection = GridResizeDirection.Columns, Background = null };
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);
        Grid.SetColumn(rightCard, 2);
        grid.Children.Add(rightCard);
        Content = grid;
    }

    public string Root { get; }

    /// <summary>The file whose history is shown (repo-relative).</summary>
    public string? Path { get; private set; }

    /// <summary>A commit was picked (double click, "Im Graphen zeigen"): select it in the graph.</summary>
    public event EventHandler<string>? CommitActivated;

    /// <summary>The commits loaded (newest first).</summary>
    public IReadOnlyList<CommitInfo> Commits => _commits;

    public string? SelectedSha => (_table.SelectedItem as CommitInfo)?.Sha;

    /// <summary>The diff of the selected commit.</summary>
    public DiffView DiffView => _diff;

    internal DataTable Table => _table;

    /// <summary>"Now" for the relative dates (snapshots pin it).</summary>
    public DateTimeOffset? Now { get; set; }

    /// <summary>
    /// Loads the commits of <paramref name="path"/> and selects the newest; GitException/BusinessException go to the caller. False when a newer
    /// load started meanwhile (or the token was cancelled): its result is dropped, the newer one stays.
    /// </summary>
    public async Task<bool> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        var version = ++_historyVersion;
        Path = path;
        _error.Hide();
        var commits = await GitService.LogAsync(Root, new LogQuery { Path = path, AllRefs = false, Count = MaxCommits }, cancellationToken);
        if (version != _historyVersion || cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        _commits = commits;
        Fill();
        if (_table.PageItems.FirstOrDefault() is { } first)
        {
            _table.SelectedItem = first;
        }

        await ShowSelectedAsync();
        return version == _historyVersion;
    }

    /// <summary>Selects a commit by its sha and shows its diff.</summary>
    public async Task SelectAsync(string sha)
    {
        if (_commits.FirstOrDefault(commit => commit.Sha == sha) is { } commit)
        {
            _table.SelectedItem = commit;
            await ShowSelectedAsync();
        }
    }

    private void Fill()
    {
        var rows = _commits.Where(commit => _toolbar.Matches(commit.Subject, commit.Author.Name, commit.Sha));
        if (_toolbar.SortIndex == 1)
        {
            rows = rows.Reverse();
        }

        _table.Items = rows.Cast<object>().ToList();
    }

    private async Task ShowSelectedAsync()
    {
        var version = ++_loadVersion;
        var commit = _table.SelectedItem as CommitInfo;
        _showInGraph.IsEnabled = commit is not null;
        if (commit is null || Path is null)
        {
            _commitTitle.Text = _commits.Count == 0 ? "" : T("Kein Commit gewählt", "No commit chosen");
            _commitMeta.Text = "";
            _diff.Diff = null;
            return;
        }

        _commitTitle.Text = commit.Subject;
        _commitMeta.Text = $"{commit.ShortSha} · {commit.Author.Name} · {GraphText.Numeric(commit.Author.When)}";
        try
        {
            var details = await GitService.CommitDetailsAsync(Root, commit.Sha);
            var file = FileOf(details.Files, Path);
            var diff = await GitService.DiffAsync(Root, new DiffRequest(DiffSource.Commit, file?.Path ?? Path, file?.OldPath, Sha: commit.Sha));
            if (version == _loadVersion)
            {
                _error.Hide();
                _diff.Diff = diff;
            }
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException)
        {
            if (version == _loadVersion)
            {
                _diff.Diff = null;
                _error.Show(exception);
            }
        }
    }

    /// <summary>The entry of the followed file in a commit (its name there may differ after a rename).</summary>
    private static FileChange? FileOf(IReadOnlyList<FileChange> files, string path) =>
        files.FirstOrDefault(file => file.Path == path)
        ?? files.FirstOrDefault(file => file.OldPath == path)
        ?? (files.Count == 1 ? files[0] : null)
        ?? files.FirstOrDefault(file => System.IO.Path.GetFileName(file.Path) == System.IO.Path.GetFileName(path));

    private static Control Subject(CommitInfo commit)
    {
        // the subject, below it the short sha and the author
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        meta.Children.Add(new TextBlock { Text = commit.ShortSha, FontFamily = MatTheme.MonoFont(), FontSize = MatTokens.Type.FsXs, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Mat.AccentText"));
        meta.Children.Add(new TextBlock { Text = commit.Author.Name, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted"));
        return new StackPanel
        {
            Spacing = 3,
            Children = { new TextBlock { Text = commit.Subject, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.Medium }, meta },
        };
    }

    private static Control Muted(string text) =>
        new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted");
}
