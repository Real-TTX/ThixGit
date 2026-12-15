using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Git;
using ThixGit.Views;

namespace ThixGit;

/// <summary>
/// The pictures of the diff, blame, file history, conflict editor and interactive rebase (owner B3), drawn from the repositories begruesser and
/// konflikt of <see cref="SampleRepositories"/>:<c>diff-unified</c>, <c>diff-split</c> (a change with marked words and a selected range),
/// <c>diff-binary</c>, <c>blame</c>, <c>file-history</c>, <c>conflict-editor</c> (diff3, two regions, one resolved), <c>interactive-rebase</c>
/// (reorder, squash, reword, drop) – each light and dark.
/// </summary>
internal static partial class Snapshot
{
    /// <summary>The pictures <see cref="DrawDiffAsync"/> writes, without the theme suffix.</summary>
    public static IReadOnlyList<string> DiffPictures =>
        ["diff-unified", "diff-split", "diff-binary", "blame", "file-history", "conflict-editor", "interactive-rebase"];

    /// <summary>Every file <see cref="DrawDiffAsync"/> writes.</summary>
    public static IReadOnlyList<string> DiffFileNames => [.. DiffPictures.SelectMany(name => new[] { $"{name}-light.png", $"{name}-dark.png" })];

    /// <summary>
    /// Draws the diff pictures (light and dark) into <paramref name="folder"/> from begruesser and konflikt of <paramref name="repository"/>;
    /// returns the names written. Needs git.
    /// </summary>
    public static async Task<IReadOnlyList<string>> DrawDiffAsync(string folder, SampleRepositories repository)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                await DrawDiffPanesAsync(repository, folder, theme, report);
                await DrawConflictEditorAsync(repository, folder, theme, report);
                await DrawInteractiveRebaseAsync(repository, folder, theme, report);
            }
        }
        finally
        {
            Application.Current.RequestedThemeVariant = previousTheme;
        }

        return report.Written;
    }

    private static async Task DrawDiffPanesAsync(SampleRepositories repository, string folder, string theme, SnapshotReport report)
    {
        var pane = new DiffPane(repository.GreeterRoot);
        var window = new Window { Width = 1180, Height = 720, Content = pane };
        window.Use(Window.BackgroundProperty, "Mat.Surface");
        window.Show();

        await pane.ShowAsync(new DiffRequest(DiffSource.WorkingTree, SampleRepositories.CodeFile), DiffActions.Stage | DiffActions.Discard);
        pane.Layout = DiffLayout.Unified;
        SelectChangedBlock(pane.DiffView, hunk: 1);
        Settle(window, waitLonger: true);
        Save(window, folder, $"diff-unified-{theme}.png", report);

        pane.Layout = DiffLayout.SideBySide;
        SelectChangedBlock(pane.DiffView, hunk: 1);
        Settle(window, waitLonger: true);
        Save(window, folder, $"diff-split-{theme}.png", report);
        pane.Layout = DiffLayout.Unified;

        await pane.ShowAsync(new DiffRequest(DiffSource.WorkingTree, SampleRepositories.BinaryFile), DiffActions.Stage | DiffActions.Discard);
        Settle(window, waitLonger: true);
        Save(window, folder, $"diff-binary-{theme}.png", report);

        await pane.ShowBlameAsync(SampleRepositories.CodeFile, "HEAD");
        Settle(window, waitLonger: true);
        Save(window, folder, $"blame-{theme}.png", report);

        await pane.ShowHistoryAsync(SampleRepositories.CodeFile);
        if (pane.HistoryView.Commits.Count > 1)
        {
            await pane.HistoryView.SelectAsync(pane.HistoryView.Commits[1].Sha);
        }

        Settle(window, waitLonger: true);
        Save(window, folder, $"file-history-{theme}.png", report);
        window.Close();
        Settle(window);
    }

    /// <summary>Selects the first block of removed and added lines of a hunk (the picture shows a selected range).</summary>
    private static void SelectChangedBlock(DiffView view, int hunk)
    {
        var lines = view.Diff?.Hunks.ElementAtOrDefault(hunk)?.Lines;
        if (lines is null)
        {
            return;
        }

        var first = -1;
        var last = -1;
        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].Kind is DiffLineKind.Added or DiffLineKind.Removed)
            {
                first = first < 0 ? index : first;
                last = index;
            }
            else if (first >= 0)
            {
                break;
            }
        }

        if (first >= 0)
        {
            view.SelectLines(hunk, first, last);
            var header = view.Rows.ToList().FindIndex(row => row.Kind == DiffRowKind.HunkHeader && row.Hunk == hunk);
            view.ScrollToRow(Math.Max(0, header - 6));
        }
    }

    private static async Task DrawConflictEditorAsync(SampleRepositories repository, string folder, string theme, SnapshotReport report)
    {
        var window = Dialogs.ConflictEditorDialog.Create(repository.ConflictRoot, SampleRepositories.ConflictFile);
        await window.LoadAsync();
        window.Choose(0, ConflictChoice.Theirs);
        window.NextConflict();
        window.Show();
        Settle(window, waitLonger: true);
        Save(window, folder, $"conflict-editor-{theme}.png", report);
        window.Close();
        Settle(window);
    }

    private static async Task DrawInteractiveRebaseAsync(SampleRepositories repository, string folder, string theme, SnapshotReport report)
    {
        var window = Dialogs.InteractiveRebaseDialog.Create(repository.GreeterRoot, repository.RebaseBase);
        await window.LoadAsync();
        // the plan: Ben's greeting, Clara's change reworded, the logo, the README typo moved up and squashed into it, the phrases dropped
        window.Move(4, 3);
        await window.SetActionAsync(1, RebaseAction.Reword);
        window.SetMessage(1, "Namen aus der Konfiguration lesen\n\nOhne Eintrag begrüßt der Begrüßer die ganze Welt.");
        await window.SetActionAsync(3, RebaseAction.Squash);
        await window.SetActionAsync(4, RebaseAction.Drop);
        window.Show();
        Settle(window, waitLonger: true);
        Save(window, folder, $"interactive-rebase-{theme}.png", report);
        window.Close();
        Settle(window);
    }

}
