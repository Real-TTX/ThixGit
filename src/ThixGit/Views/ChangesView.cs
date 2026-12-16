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
/// The tab Änderungen of a repository – SourceTree's "File Status": the banner of a merge / rebase on top, at the left the file lists of the
/// <see cref="StagingPanel"/> (conflicts, staged, unstaged), at the right the diff of the chosen file with hunk and line staging
/// (<see cref="DiffPane"/>), across the bottom the commit area. A clean working tree shows "Keine Änderungen" with a check instead of the
/// lists. The width of the lists is remembered (<c>AppSettings.ChangesFilesWidth</c>).
/// </summary>
public sealed class ChangesView : UserControl
{
    private readonly Grid _work;
    private readonly StackPanel _clean;

    public ChangesView(StagingPanel staging, OperationBanner banner, DiffPane diff)
    {
        Staging = staging;
        Banner = banner;
        Diff = diff;
        Diff.CanClose = false;
        Diff.EmptyText = T("Wähle links eine Datei, um ihre Änderungen zu sehen – und einzelne Abschnitte oder Zeilen zu stagen.", "Choose a file on the left to see its changes – and to stage single hunks or lines.");
        Staging.Use(BackgroundProperty, "Mat.Surface2");

        _work = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(SettingsService.Get().ChangesFilesWidth, GridUnitType.Pixel) { MinWidth = SettingsService.MinChangesFilesWidth },
                new ColumnDefinition(5, GridUnitType.Pixel),
                new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 320 },
            },
        };
        _work.Children.Add(Staging);
        var splitter = new GridSplitter
        {
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Width = 5,
            MinWidth = 5,
        }.Use(GridSplitter.BackgroundProperty, "Mat.Surface2");
        AutomationProperties.SetName(splitter, T("Breite der Dateilisten", "Width of the file lists"));
        splitter.DragCompleted += (_, _) => RememberWidth();
        Grid.SetColumn(splitter, 1);
        _work.Children.Add(splitter);
        var line = RepoUi.Line(vertical: true);
        line.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(line, 1);
        _work.Children.Add(line);
        Grid.SetColumn(Diff, 2);
        _work.Children.Add(Diff);
        // a conflicted file: its blocks and the ways to solve them instead of git's combined diff
        Conflict = new ConflictPreview(Diff.Root) { IsVisible = false };
        Grid.SetColumn(Conflict, 2);
        _work.Children.Add(Conflict);

        var check = new Border
        {
            Width = 64,
            Height = 64,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new MatIcon { Icon = "check", Size = 30, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                .Use(MatIcon.ForegroundProperty, "Mat.SuccessText"),
        }.Use(Border.BackgroundProperty, "Mat.SuccessBg").Use(Border.CornerRadiusProperty, "Mat.RadiusPill");
        var title = new TextBlock { Text = T("Keine Änderungen", "No changes"), FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }
            .Use(TextBlock.FontSizeProperty, "Mat.FontSizeLg").Use(TextBlock.ForegroundProperty, "Mat.Text");
        CleanText.HorizontalAlignment = HorizontalAlignment.Center;
        CleanText.TextAlignment = TextAlignment.Center;
        _clean = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Children = { check, title, CleanText },
        };
        AutomationProperties.SetName(_clean, T("Keine Änderungen – die Arbeitskopie ist sauber", "No changes – the working tree is clean"));

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        layout.Children.Add(Banner);
        var main = new Panel { Children = { _work, _clean } };
        Grid.SetRow(main, 1);
        layout.Children.Add(main);
        Grid.SetRow(Staging.CommitArea, 2);
        layout.Children.Add(Staging.CommitArea);
        Content = layout;
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(this, T("Änderungen", "Changes"));
    }

    public StagingPanel Staging { get; }

    public OperationBanner Banner { get; }

    /// <summary>The diff of the chosen file (stage, unstage, discard hunks and lines).</summary>
    public DiffPane Diff { get; }

    /// <summary>A conflicted file instead of the diff (its blocks, Konflikt lösen …, ours / theirs, gelöst).</summary>
    public ConflictPreview Conflict { get; }

    /// <summary>A conflicted file shows beside the lists (not the diff).</summary>
    public bool IsConflictShown => Conflict.IsVisible && Conflict.File is not null;

    /// <summary>Shows a conflicted file beside the lists (the diff is cleared).</summary>
    public Task ShowConflictAsync(FileChange file)
    {
        Diff.Clear();
        Diff.IsVisible = false;
        Conflict.IsVisible = true;
        return Conflict.ShowAsync(file);
    }

    /// <summary>The diff stands beside the lists again (a file that is not conflicted, or none).</summary>
    public void HideConflict()
    {
        Conflict.Clear();
        Conflict.IsVisible = false;
        Diff.IsVisible = true;
    }

    /// <summary>The words under "Keine Änderungen".</summary>
    public TextBlock CleanText { get; } = RepoUi.Muted(T("Die Arbeitskopie ist sauber – alles ist committet.", "The working tree is clean – everything is committed."), small: false);

    /// <summary>The working tree is clean: "Keine Änderungen" stands instead of the lists and the diff.</summary>
    public bool IsClean => _clean.IsVisible;

    /// <summary>The width of the file lists now (tests).</summary>
    public double FilesWidth => _work.ColumnDefinitions[0].Width.Value;

    /// <summary>Sets the width of the file lists as dragging the splitter does, and remembers it.</summary>
    public void SetFilesWidth(double width)
    {
        RememberWidth(Math.Clamp(width, SettingsService.MinChangesFilesWidth, SettingsService.MaxRepositoryPartSize));
    }

    /// <summary>Shows the state of the working tree: the lists, or "Keine Änderungen" (a merge or rebase in progress always shows the lists).</summary>
    public void Update(WorkingTreeStatus status)
    {
        var clean = status.IsClean && status.Operation == RepositoryOperation.None;
        _clean.IsVisible = clean;
        _work.IsVisible = !clean;
        CleanText.Text = status.Branch is { } branch
            ? F("Die Arbeitskopie auf „{0}“ ist sauber – alles ist committet.", "The working tree on “{0}” is clean – everything is committed.", branch)
            : T("Die Arbeitskopie ist sauber – alles ist committet.", "The working tree is clean – everything is committed.");
    }

    private void RememberWidth(double? given = null)
    {
        var column = _work.ColumnDefinitions[0];
        var width = given ?? (column.ActualWidth > 0 ? column.ActualWidth : column.Width.Value);
        column.Width = new GridLength(width);
        _work.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        SettingsService.Remember(settings => settings with { ChangesFilesWidth = width });
    }
}
