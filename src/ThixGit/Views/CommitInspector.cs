using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;

namespace ThixGit.Views;

/// <summary>
/// A commit (or a stash, or a comparison of two commits) like SourceTree shows it below its graph: at the left the header (subject, text,
/// author, dates, parents, SHA kopieren) and the changed files (list or tree), at the right the diff of the chosen file, read only – the first
/// file is chosen when the commit loads. The width of the left part is remembered (<c>AppSettings.CommitFilesWidth</c>). Used below the graph
/// (tab Verlauf) and in a tab of its own; every instance is independent.
/// </summary>
public sealed class CommitInspector : UserControl
{
    private readonly Grid _grid;
    private int _fileVersion;

    public CommitInspector(string root)
    {
        Root = root;
        Details = new CommitDetailsPanel(root);
        Diff = new DiffPane(root) { CanClose = false, IsCompactHeader = true, EmptyText = T("Wähle eine Datei, um ihre Änderungen zu sehen.", "Choose a file to see its changes.") };
        Details.FileActivated += (_, file) => _ = ShowFileAsync(file);
        Details.Use(BackgroundProperty, "Mat.Surface2");

        var width = SettingsService.Get().CommitFilesWidth;
        _grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(width, GridUnitType.Pixel) { MinWidth = SettingsService.MinCommitFilesWidth },
                new ColumnDefinition(5, GridUnitType.Pixel),
                new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 280 },
            },
        };
        _grid.Children.Add(Details);
        var splitter = new GridSplitter
        {
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Width = 5,
            MinWidth = 5,
        }.Use(GridSplitter.BackgroundProperty, "Mat.Surface2");
        AutomationProperties.SetName(splitter, T("Breite der Dateiliste", "Width of the file list"));
        splitter.DragCompleted += (_, _) => RememberWidth();
        Grid.SetColumn(splitter, 1);
        _grid.Children.Add(splitter);
        var line = RepoUi.Line(vertical: true);
        line.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(line, 1);
        _grid.Children.Add(line);
        Grid.SetColumn(Diff, 2);
        _grid.Children.Add(Diff);
        Content = _grid;
        AutomationProperties.SetName(this, "Commit");
    }

    public string Root { get; }

    /// <summary>The header and the files.</summary>
    public CommitDetailsPanel Details { get; }

    /// <summary>The diff of the chosen file (read only).</summary>
    public DiffPane Diff { get; }

    /// <summary>The width of the left part now (tests).</summary>
    public double FilesWidth => _grid.ColumnDefinitions[0].Width.Value;

    /// <summary>Sets the width of the left part as dragging the splitter does, and remembers it.</summary>
    public void SetFilesWidth(double width)
    {
        RememberWidth(Math.Clamp(width, SettingsService.MinCommitFilesWidth, SettingsService.MaxRepositoryPartSize));
    }

    /// <summary>Loads and shows a commit with the diff of its first file (nothing happens when it is shown already, unless <paramref name="force"/>).</summary>
    public async Task ShowAsync(string sha, int laneColor, bool force = false)
    {
        if (!force && Details.Sha == sha && Details.Comparison is null && Details.Details is not null)
        {
            return;
        }

        await Details.ShowAsync(sha, laneColor, force);
        if (Details.Sha == sha)
        {
            await ShowFirstFileAsync();
        }
    }

    /// <summary>Shows loaded details (snapshots, tests) with the diff of the first file.</summary>
    public Task ShowAsync(CommitDetails details, int laneColor)
    {
        Details.Show(details, laneColor);
        return ShowFirstFileAsync();
    }

    /// <summary>The files that differ between two commits, with the diff of the first.</summary>
    public Task ShowComparisonAsync(string from, string to, IReadOnlyList<FileChange> files)
    {
        Details.ShowComparison(from, to, files);
        return ShowFirstFileAsync();
    }

    /// <summary>The diff of one file of the commit (or the comparison) shown.</summary>
    public async Task ShowFileAsync(FileChange file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var version = ++_fileVersion;
        Details.Files.Select(file.Path);
        DiffRequest request;
        if (Details.Comparison is { } comparison)
        {
            request = new DiffRequest(DiffSource.Range, file.Path, file.OldPath, Sha: comparison.To, FromSha: comparison.From);
        }
        else if (Details.Sha is { } sha)
        {
            request = new DiffRequest(DiffSource.Commit, file.Path, file.OldPath, Sha: sha);
        }
        else
        {
            Diff.Clear();
            return;
        }

        // Einstellungen › Git: context lines and "Leerzeichen ignorieren" of a new diff (the pane can change both for the file it shows)
        var settings = SettingsService.Get();
        request = request with { ContextLines = settings.DiffContextLines, IgnoreWhitespace = settings.DiffIgnoreWhitespace };
        if (version == _fileVersion)
        {
            await Diff.ShowAsync(request, DiffActions.None);
        }
    }

    private Task ShowFirstFileAsync()
    {
        var files = Details.Files.Files;
        if (files.Count == 0)
        {
            ++_fileVersion;
            Diff.Clear();
            Diff.EmptyText = Details.Details is null && Details.Comparison is null ? T("Der Commit ließ sich nicht laden.", "The commit could not be loaded.") : T("Dieser Commit ändert keine Dateien.", "This commit changes no files.");
            return Task.CompletedTask;
        }

        Diff.EmptyText = T("Wähle eine Datei, um ihre Änderungen zu sehen.", "Choose a file to see its changes.");
        var keep = Details.Files.SelectedPath is { } path ? files.FirstOrDefault(file => file.Path == path) : null;
        return ShowFileAsync(keep ?? files[0]);
    }

    private void RememberWidth(double? given = null)
    {
        var column = _grid.ColumnDefinitions[0];
        var width = given ?? (column.ActualWidth > 0 ? column.ActualWidth : column.Width.Value);
        column.Width = new GridLength(width);
        _grid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        SettingsService.Remember(settings => settings with { CommitFilesWidth = width });
    }
}
