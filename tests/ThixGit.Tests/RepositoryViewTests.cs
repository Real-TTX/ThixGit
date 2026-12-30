using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Graph;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Dialogs;
using ThixGit.Views;
using static ThixGit.Tests.UiLoop;

namespace ThixGit.Tests;

/// <summary>
/// The repository view (B2) headless with Skia against real git in temp repositories (TestRepo): loading graph, refs and panels, the WIP
/// row and the staging panel (stage, commit with Ctrl/Cmd+Enter, discard with its question), the menus (branch, hard reset + undo, drag and
/// drop), a merge conflict with the banner, errors in the message with git's details, the sidebar (sections, ahead/behind, filter, double
/// click), the search, the watcher, paging, the dialogs, pull requests (FakeHoster), two views side by side, remembered columns, light/dark.
/// </summary>
public sealed class RepositoryViewTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXGIT_SCREENSHOTS");

    [AvaloniaFact]
    public void The_view_loads_graph_refs_and_details_and_selects_HEAD()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Erster Commit", ("README.md", "# Demo\n")));
        Run(GitService.CreateBranchAsync(repo.Root, "feature/login", "HEAD", checkout: false));
        var tagged = Sync(() => repo.Head());
        Run(GitService.CreateTagAsync(repo.Root, "v1.0", tagged, "Erste Version"));
        var head = Sync(() => repo.Commit("Zweiter Commit\n\nMit einer Beschreibung.", ("src/app.txt", "eins\nzwei\n")));
        var (view, window) = Open(repo.Root);

        Assert.Equal("repo", view.Title);
        Assert.Equal("main", view.CurrentBranch);
        Assert.Equal(2, view.Graph.Items.Count);
        Assert.Equal(head, view.Graph.SelectedSha);
        Pump(window, () => view.DetailsPanel.SubjectText == "Zweiter Commit");
        Assert.True(view.DetailsPanel.IsVisible);
        Assert.False(view.IsStagingShown);
        Assert.Equal("Zweiter Commit", view.DetailsPanel.SubjectText);
        Assert.Equal("Mit einer Beschreibung.", view.DetailsPanel.BodyText);
        Assert.Equal("src/app.txt", Assert.Single(view.DetailsPanel.Files.Files).Path);
        Assert.True(view.IsHistoryShown);
        Assert.Equal(2, view.Nav.Counts[SidebarSection.Local]);
        Assert.Equal(1, view.Nav.Counts[SidebarSection.Tags]);
        Assert.Equal(0, view.Nav.Counts[SidebarSection.Stashes]);
        Assert.False(view.Nav.Shown.ContainsKey(SidebarSection.PullRequests));
        Assert.Equal(["main", "feature/login"], view.Nav.Shown[SidebarSection.Local].Select(item => item.Name));
        Assert.True(view.Nav.HistoryItem.IsCurrent);
        // below the graph like SourceTree: the header and files at the left, the diff of the first file at the right
        Pump(window, () => view.HistoryInspector.Diff.Request?.Path == "src/app.txt");
        Assert.Equal(DiffPaneMode.Diff, view.HistoryInspector.Diff.Mode);
        Assert.Equal("src/app.txt", view.DetailsPanel.Files.SelectedPath);
        var labels = view.Graph.Items.Single(entry => entry.Sha == head).Refs;
        Assert.Contains(labels, label => label is { Name: "main", Kind: RefKind.LocalBranch, IsCurrent: true });
        Assert.Contains(view.Graph.Items[1].Refs, label => label is { Name: "v1.0", Kind: RefKind.Tag });

        // a parent link selects the parent
        view.SelectCommit(view.Graph.Items[1].Sha);
        Pump(window, () => view.DetailsPanel.SubjectText == "Erster Commit");
        Close(view, window);
    }

    [AvaloniaFact]
    public void A_dirty_working_tree_shows_the_WIP_row_and_the_staging_panel_stages_and_commits_with_the_command_key()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n"), ("b.txt", "zwei\n")));
        repo.Write("a.txt", "eins\ngeändert\n");
        repo.Write("neu.txt", "neu\n");
        var (view, window) = Open(repo.Root);

        Assert.Equal(GraphLayout.WorkInProgressSha, view.Graph.SelectedSha);
        Assert.True(view.Graph.Items[0].IsWorkInProgress);
        Assert.Equal("// WIP   ✎ 1   + 1", view.Graph.Items[0].WorkInProgressText);
        Assert.True(view.IsStagingShown);
        Assert.Equal(["a.txt", "neu.txt"], view.StagingPanel.Unstaged.Files.Select(file => file.Path).Order());
        Assert.False(view.StagingPanel.CommitButton.IsEnabled);

        // stage one file with its row button, then all
        view.StagingPanel.Unstaged.RaisePrimary(view.StagingPanel.Unstaged.Files.First(file => file.Path == "a.txt"));
        Pump(window, () => view.StagingPanel.Staged.Files.Count == 1);
        Assert.Equal("a.txt", view.StagingPanel.Staged.Files[0].Path);
        Click(view.StagingPanel.StageAllButton);
        Pump(window, () => view.StagingPanel.Staged.Files.Count == 2);

        // the message: the counter, then Ctrl/Cmd+Enter commits
        view.StagingPanel.SummaryBox.Text = new string('x', 80);
        Settle(window);
        Assert.Equal("80 / 72", view.StagingPanel.Counter.Text);
        view.StagingPanel.SummaryBox.Text = "Änderungen übernehmen";
        view.StagingPanel.DescriptionBox.Text = "Mit Beschreibung.";
        Settle(window);
        Assert.True(view.StagingPanel.CommitButton.IsEnabled);
        Assert.Equal("2 Dateien committen", AutomationName(view.StagingPanel.CommitButton));
        view.StagingPanel.SummaryBox.Focus();
        window.KeyPress(Key.Enter, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.Enter, null);
        Pump(window, () => view.Commits.Count == 2 && view.Status is { IsClean: true } && view.StagingPanel.SummaryBox.Text == "");

        Assert.Equal("Änderungen übernehmen", view.Commits[0].Subject);
        Assert.Equal("Mit Beschreibung.", view.Commits[0].Body.Trim());
        Assert.Equal("", view.StagingPanel.SummaryBox.Text);
        Assert.DoesNotContain(view.Graph.Items, entry => entry.IsWorkInProgress);
        Assert.Equal(view.Commits[0].Sha, view.Graph.SelectedSha);
        Close(view, window);
    }

    [AvaloniaFact]
    public void Amend_loads_the_last_message_and_changes_the_last_commit()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        Sync(() => repo.Commit("Tippfeler\n\nText.", ("a.txt", "zwei\n")));
        repo.Write("a.txt", "drei\n");
        var (view, window) = Open(repo.Root);

        view.StagingPanel.AmendBox.IsChecked = true;
        Pump(window, () => view.StagingPanel.SummaryBox.Text == "Tippfeler");
        Assert.Equal("Text.", view.StagingPanel.DescriptionBox.Text);
        Assert.True(view.StagingPanel.CommitButton.IsEnabled);
        view.StagingPanel.SummaryBox.Text = "Tippfehler";
        Run(view.Actions.StageAllAsync());
        view.StagingPanel.RequestCommit();
        Pump(window, () => view.Commits.Count == 2 && view.Commits[0].Subject == "Tippfehler" && view.Status is { IsClean: true });
        Assert.Equal("drei\n", repo.Read("a.txt"));
        Close(view, window);
    }

    [AvaloniaFact]
    public void Discard_asks_first_and_only_a_yes_throws_the_change_away()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        repo.Write("a.txt", "kaputt\n");
        var (view, window) = Open(repo.Root);
        var questions = new List<(string Title, string Message, bool Destructive)>();
        var answer = false;
        view.Actions.Confirm = (title, message, _, destructive) =>
        {
            questions.Add((title, message, destructive));
            return Task.FromResult(answer);
        };

        view.StagingPanel.Unstaged.RaiseDiscard(view.StagingPanel.Unstaged.Files[0]);
        Pump(window, () => questions.Count == 1);
        Settle(window);
        Assert.Equal("kaputt\n", repo.Read("a.txt"));
        Assert.Equal("Änderungen verwerfen?", questions[0].Title);
        Assert.Contains("„a.txt“", questions[0].Message);
        Assert.True(questions[0].Destructive);

        answer = true;
        view.StagingPanel.Unstaged.RaiseDiscard(view.StagingPanel.Unstaged.Files[0]);
        Pump(window, () => view.Status is { IsClean: true });
        Assert.Equal("eins\n", repo.Read("a.txt"));
        Close(view, window);
    }

    [AvaloniaFact]
    public void The_commit_menu_has_the_items_of_the_concept_and_Branch_hier_erstellen_creates_one_through_the_dialog()
    {
        using var repo = Sync(() => new TestRepo());
        var first = Sync(() => repo.Commit("Erster", ("a.txt", "eins\n")));
        Sync(() => repo.Commit("Zweiter", ("a.txt", "zwei\n")));
        var (view, window) = Open(repo.Root);
        var entry = view.Graph.Items.Single(item => item.Sha == first);

        view.ShowContextMenu(entry, null);
        var headers = Headers(view.LastMenu!);
        foreach (var expected in new[]
                 {
                     "Checkout (losgelöster HEAD)", "Branch hier erstellen …", "Tag hier erstellen …", "Cherry-Pick", "Revert", "In „main“ mergen",
                     "„main“ hierauf rebasen", "Interaktives Rebase ab hier …", "„main“ auf diesen Commit zurücksetzen", "Mit HEAD vergleichen",
                     "SHA kopieren", "Nachricht kopieren",
                 })
        {
            Assert.Contains(expected, headers);
        }

        var reset = Item(view.LastMenu!, "„main“ auf diesen Commit zurücksetzen");
        Assert.Equal(["Soft – Änderungen bleiben gestaged", "Mixed – Änderungen bleiben in der Arbeitskopie", "Hard – Änderungen verwerfen …", "Erklärt …"],
            reset.Items.OfType<MenuItem>().Select(item => (string)item.Header!));

        RepositoryDialog? shown = null;
        view.Actions.ShowDialog = async dialog =>
        {
            shown = dialog;
            ((BranchDialog)dialog).NameBox.Text = "feature/neu";
            ((BranchDialog)dialog).CheckoutBox.IsChecked = false;
            return await dialog.AcceptAsync();
        };
        ClickItem(Item(view.LastMenu!, "Branch hier erstellen …"));
        Pump(window, () => view.Refs.Any(item => item.Name == "feature/neu"));
        Assert.IsType<BranchDialog>(shown);
        Assert.Equal(first, view.Refs.Single(item => item.Name == "feature/neu").TargetSha);
        Assert.Equal("main", view.CurrentBranch);

        // SHA kopieren goes through the copy hook
        string? copied = null;
        view.Actions.CopyText = text =>
        {
            copied = text;
            return Task.CompletedTask;
        };
        view.ShowContextMenu(entry, null);
        ClickItem(Item(view.LastMenu!, "SHA kopieren"));
        Pump(window, () => copied is not null);
        Assert.Equal(first, copied);
        Close(view, window);
    }

    [AvaloniaFact]
    public void A_hard_reset_asks_first_and_Rueckgaengig_brings_the_commit_back()
    {
        using var repo = Sync(() => new TestRepo());
        var first = Sync(() => repo.Commit("Erster", ("a.txt", "eins\n")));
        var second = Sync(() => repo.Commit("Zweiter", ("a.txt", "zwei\n")));
        var (view, window) = Open(repo.Root);
        var asked = 0;
        view.Actions.Confirm = (title, _, confirm, destructive) =>
        {
            asked++;
            Assert.Equal("Hart zurücksetzen?", title);
            Assert.True(destructive);
            return Task.FromResult(true);
        };

        view.ShowContextMenu(view.Graph.Items.Single(item => item.Sha == first), null);
        var reset = Item(view.LastMenu!, "„main“ auf diesen Commit zurücksetzen");
        ClickItem(reset.Items.OfType<MenuItem>().Single(item => ((string)item.Header!).StartsWith("Hard", StringComparison.Ordinal)));
        Pump(window, () => view.Status?.HeadSha == first);
        Assert.Equal(1, asked);
        Assert.Single(view.Commits);

        Pump(window, () => view.Toolbar.UndoButton.IsEnabled);
        Assert.StartsWith("Rückgängig: ", ToolTip.GetTip(view.Toolbar.UndoButton) as string);
        Click(view.Toolbar.UndoButton);
        Pump(window, () => view.Status?.HeadSha == second);
        Assert.Equal(2, view.Commits.Count);
        Pump(window, () => view.Toolbar.RedoButton.IsEnabled);
        Close(view, window);
    }

    [AvaloniaFact]
    public void A_merge_with_a_conflict_shows_the_banner_and_the_conflicted_file_and_Ours_then_Fortsetzen_finishes_it()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        Run(GitService.CreateBranchAsync(repo.Root, "feature", "HEAD", checkout: true));
        Sync(() => repo.Commit("Feature", ("a.txt", "feature\n")));
        Run(GitService.CheckoutAsync(repo.Root, "main"));
        Sync(() => repo.Commit("Main", ("a.txt", "main\n")));
        var (view, window) = Open(repo.Root);
        view.Actions.Confirm = (_, _, _, _) => Task.FromResult(true);

        Run(view.Actions.MergeAsync("feature"));
        Settle(window);
        Assert.True(view.Banner.IsVisible);
        Assert.Equal("Merge läuft", view.Banner.Title);
        Assert.False(view.Banner.ContinueButton.IsEnabled);
        Assert.False(view.Banner.SkipButton.IsVisible);
        Assert.Equal(InfoSeverity.Warning, view.Message.Severity);
        Assert.Contains("Konflikte", view.Message.Text);
        Assert.Equal(GraphLayout.WorkInProgressSha, view.Graph.SelectedSha);
        Assert.True(view.IsStagingShown);
        var conflicted = Assert.Single(view.StagingPanel.Conflicts.Files);
        Assert.Equal("a.txt", conflicted.Path);
        Assert.False(view.StagingPanel.CommitButton.IsEnabled);

        // "Lösen …" opens the conflict editor (B3) for that file
        var opened = new List<string>();
        view.Actions.ResolveConflict = path =>
        {
            opened.Add(path);
            return Task.FromResult(false);
        };
        view.StagingPanel.Conflicts.RaisePrimary(conflicted);
        Pump(window, () => opened.Count == 1);
        Assert.Equal("a.txt", opened[0]);

        Run(view.Actions.ResolveWithAsync("a.txt", ConflictSide.Ours));
        Assert.False(view.Message.IsVisible, view.Message.Text);
        Assert.Empty(view.StagingPanel.Conflicts.Files);
        Assert.True(view.IsStagingShown);
        Assert.True(view.StagingPanel.CommitButton.IsEnabled);
        Assert.Equal("Merge committen", AutomationName(view.StagingPanel.CommitButton));
        Assert.True(view.Banner.ContinueButton.IsEnabled);
        Click(view.Banner.ContinueButton);
        Pump(window, () => !view.Banner.IsVisible && view.Commits[0].IsMerge);
        Assert.Equal("main\n", repo.Read("a.txt"));
        Close(view, window);
    }

    [AvaloniaFact]
    public void Git_errors_show_in_the_message_with_the_details_and_nothing_crashes()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        var bare = Sync(() => repo.AddOrigin());
        TestRepo.DeleteFolder(bare);
        var (view, window) = Open(repo.Root);

        Run(view.Actions.FetchAsync());
        Settle(window);
        Assert.True(view.Message.IsVisible);
        Assert.Equal(InfoSeverity.Error, view.Message.Severity);
        Assert.False(string.IsNullOrWhiteSpace(view.Message.Text));
        Assert.False(string.IsNullOrWhiteSpace(view.Message.Details));
        Assert.False(view.Toolbar.IsProgressVisible);
        Assert.True(view.Toolbar.PullButton.IsEnabled);

        // a business error (a branch that does not exist) – a message, no details
        Run(view.Actions.CheckoutAsync("gibt-es-nicht"));
        Assert.True(view.Message.IsVisible);
        Assert.Equal(InfoSeverity.Error, view.Message.Severity);
        Close(view, window);
    }

    [AvaloniaFact]
    public void The_menu_shows_the_groups_with_ahead_and_behind_filters_big_groups_selects_checks_out_and_opens_menus()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        var bare = Sync(() => repo.AddOrigin());
        Sync(() => repo.Git("push", "-u", "origin", "main"));
        var other = Path.Combine(repo.Base, "other");
        Sync(() => repo.GitIn(repo.Base, "clone", TestRepo.FileUrl(bare), other));
        Sync(() => repo.Commit(other, "Von woanders", ("b.txt", "b\n")));
        Sync(() => repo.GitIn(other, "push", "origin", "main"));
        Sync(() => repo.Git("fetch", "origin"));
        Sync(() => repo.Commit("Lokal", ("c.txt", "c\n")));
        Run(GitService.CreateBranchAsync(repo.Root, "feature/login", "HEAD", checkout: false));
        for (var number = 1; number <= 15; number++)
        {
            Run(GitService.CreateBranchAsync(repo.Root, $"topic/{number:00}", "HEAD", checkout: false));
        }

        repo.Write("a.txt", "zwei\n");
        Run(GitService.StashAsync(repo.Root, "Halbfertig", includeUntracked: false));
        var (view, window) = Open(repo.Root);
        var titleChanges = 0;
        view.TitleChanged += (_, _) => titleChanges++;

        var main = view.Refs.Single(item => item is { Kind: RefKind.LocalBranch, Name: "main" });
        Assert.Equal((1, 1), (main.Ahead, main.Behind));
        Assert.Equal("Pull ↓1", ToolLabel(view.Toolbar.PullButton));
        Assert.Equal("Push ↑1", ToolLabel(view.Toolbar.PushButton));
        Assert.Equal(1, view.Nav.Counts[SidebarSection.Remote]);
        Assert.Equal(1, view.Nav.Counts[SidebarSection.Stashes]);
        Assert.True(view.Nav.IsCollapsed(SidebarSection.Stashes)); // folded by default
        Assert.Null(view.Nav.FilterOf(SidebarSection.Remote)); // a small group has no filter
        Assert.True(view.Toolbar.PopButton.IsEnabled);
        Assert.Contains(view.Graph.Items, entry => entry.Refs.Any(label => label.Kind == RefKind.Stash));
        var mainItem = view.Nav.Shown[SidebarSection.Local].Single(item => item.Name == "main");
        Assert.Equal(mainItem, view.Nav.Shown[SidebarSection.Local][0]); // the current branch first
        var mainRow = view.Nav.RowOf(mainItem)!;
        Assert.Equal(FontWeight.SemiBold, mainRow.FontWeight);
        Assert.Equal("check", mainRow.Icon);
        Assert.Contains(TextsOf(mainRow), text => text == "↑1");
        Assert.Contains(TextsOf(mainRow), text => text == "↓1");

        // 17 branches: the group gets a filter (the number stays the whole group's)
        var filter = view.Nav.FilterOf(SidebarSection.Local);
        Assert.NotNull(filter);
        filter!.Text = "feat";
        Settle(window);
        Assert.Equal(["feature/login"], view.Nav.Shown[SidebarSection.Local].Select(item => item.Name));
        Assert.Equal(17, view.Nav.Counts[SidebarSection.Local]);

        // folding is remembered per repository
        view.Nav.SetCollapsed(SidebarSection.Tags, false);
        view.Nav.SetCollapsed(SidebarSection.Remote, true);
        Assert.True(view.Nav.IsCollapsed(SidebarSection.Remote));
        Assert.Contains("Remote", RepositoryService.CollapsedNavGroups(repo.Root)!);
        Assert.DoesNotContain("Tags", RepositoryService.CollapsedNavGroups(repo.Root)!);
        Assert.True(new RepositoryNav(repo.Root).IsCollapsed(SidebarSection.Remote));
        view.Nav.SetCollapsed(SidebarSection.Remote, false);

        // the context menu of a branch is the one of its chip
        var feature = view.Nav.Shown[SidebarSection.Local][0];
        view.Nav.RowOf(feature)!.RaiseEvent(new ContextRequestedEventArgs());
        Assert.Contains("„feature/login“ auschecken", Headers(view.LastMenu!));
        view.LastMenu!.Close();

        // a double click checks out
        view.Nav.Activate(feature);
        Pump(window, () => view.CurrentBranch == "feature/login");
        Assert.Equal(1, titleChanges);

        // a click on a branch shows its commit in Verlauf (from Änderungen too)
        filter.Text = "";
        Settle(window);
        view.ShowChanges();
        Assert.True(view.Nav.ChangesItem.IsCurrent);
        var remote = view.Nav.Shown[SidebarSection.Remote].Single();
        view.Nav.Choose(remote);
        Settle(window);
        Assert.True(view.IsHistoryShown);
        Assert.Equal(remote.Sha, view.Graph.SelectedSha);
        Assert.True(view.Nav.RowOf(remote)!.IsCurrent);
        Assert.False(view.Nav.HistoryItem.IsCurrent);

        // a click on a stash opens it in a tab of its own; "Änderungen" in the menu shows that tab
        var stash = view.Nav.Shown[SidebarSection.Stashes].Single();
        view.Nav.Choose(stash);
        Pump(window, () => view.Tabs.Selected?.Key.StartsWith("stash:", StringComparison.Ordinal) == true
                           && view.Tabs.Selected.Content is CommitInspector { Details.Details: not null });
        view.Nav.ChangesItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(view.IsStagingShown);
        Close(view, window);
    }

    [AvaloniaFact]
    public void The_search_dims_what_does_not_match_highlights_and_Enter_jumps_to_the_next_match()
    {
        using var repo = Sync(() => new TestRepo());
        var first = Sync(() => repo.Commit("Anmeldung mit E-Mail", ("a.txt", "1\n")));
        Sync(() => repo.Commit("Kopfzeile", ("a.txt", "2\n")));
        var third = Sync(() => repo.Commit("Anmeldung: Fehlermeldungen", ("a.txt", "3\n")));
        var (view, window) = Open(repo.Root);

        view.Toolbar.SearchBox.Text = "anmeldung";
        Settle(window);
        Assert.Equal("anmeldung", view.Graph.Highlight);
        Assert.Equal([false, true, false], view.Graph.Items.Select(entry => entry.IsDimmed));
        view.SelectNextMatch();
        Assert.Equal(first, view.Graph.SelectedSha);
        view.SelectNextMatch();
        Assert.Equal(third, view.Graph.SelectedSha);
        view.SelectNextMatch(backwards: true);
        Assert.Equal(first, view.Graph.SelectedSha);

        view.Toolbar.SearchBox.Text = "nichts davon";
        Settle(window);
        view.SelectNextMatch();
        Assert.Contains("Kein Commit", view.Message.Text);
        view.Toolbar.SearchBox.Text = "";
        Settle(window);
        Assert.All(view.Graph.Items, entry => Assert.False(entry.IsDimmed));
        Assert.Null(view.Graph.Highlight);
        Close(view, window);
    }

    [AvaloniaFact]
    public void A_change_outside_ThixGit_refreshes_the_view_and_keeps_the_selection()
    {
        using var repo = Sync(() => new TestRepo());
        var first = Sync(() => repo.Commit("Erster", ("a.txt", "eins\n")));
        Sync(() => repo.Commit("Zweiter", ("a.txt", "zwei\n")));
        var (view, window) = Open(repo.Root);
        view.SelectCommit(first);
        Settle(window);

        // git in a terminal (not through GitService): the watcher sees the new file and the new branch
        File.WriteAllText(Path.Combine(repo.Root, "neu.txt"), "neu\n");
        Sync(() => repo.Git("branch", "von-aussen", first));
        Pump(window, () => view.Graph.Items.Count > 0 && view.Graph.Items[0].IsWorkInProgress && view.Refs.Any(item => item.Name == "von-aussen"), seconds: 15);
        Assert.Equal(first, view.Graph.SelectedSha);
        Close(view, window);
    }

    [AvaloniaFact]
    public void The_graph_loads_the_next_page_of_2000_commits_near_its_end()
    {
        using var repo = Sync(() => new TestRepo());
        FastImport(repo.Root, 2_150);
        var (view, window) = Open(repo.Root);
        Assert.Equal(RepositoryView.PageSize, view.Commits.Count);

        view.Graph.ScrollIntoView(view.Graph.Items[^1].Sha);
        Pump(window, () => view.Commits.Count == 2_150, seconds: 30);
        Assert.Equal(2_150, view.Graph.Items.Count);
        Assert.Equal("Commit 1", view.Commits[^1].Subject);

        // a refresh keeps every page that was loaded
        Run(view.RefreshAsync());
        Assert.Equal(2_150, view.Commits.Count);
        Close(view, window);
    }

    [AvaloniaFact]
    public void Dragging_a_branch_onto_another_offers_merge_rebase_and_reset_and_merges()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        Run(GitService.CreateBranchAsync(repo.Root, "feature", "HEAD", checkout: true));
        Sync(() => repo.Commit("Feature", ("b.txt", "b\n")));
        Run(GitService.CheckoutAsync(repo.Root, "main"));
        Sync(() => repo.Commit("Main", ("c.txt", "c\n")));
        var (view, window) = Open(repo.Root);
        var feature = view.Graph.Items.Single(entry => entry.Refs.Any(label => label.Name == "feature"));
        var main = view.Graph.Items.Single(entry => entry.Refs.Any(label => label.Name == "main"));

        view.ShowDropMenu(feature.Refs.Single(label => label.Name == "feature"), main, main.Refs.Single(label => label.Name == "main"));
        var headers = Headers(view.LastMenu!);
        Assert.Contains("„feature“ in „main“ mergen", headers);
        Assert.Contains("„feature“ auf „main“ rebasen (checkt „feature“ aus)", headers);
        Assert.Contains("„main“ auf „feature“ zurücksetzen", headers);

        ClickItem(Item(view.LastMenu!, "„feature“ in „main“ mergen"));
        Pump(window, () => view.Commits.Count > 0 && view.Commits[0].IsMerge);
        Assert.True(repo.Exists("b.txt"));
        Close(view, window);
    }

    [AvaloniaFact]
    public void The_dialogs_check_their_fields_and_do_their_work()
    {
        using var repo = Sync(() => new TestRepo());
        var sha = Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        Run(GitService.CreateBranchAsync(repo.Root, "vorhanden", "HEAD", checkout: false));

        var branch = new BranchDialog(repo.Root, sha, "Basis", ["main", "vorhanden"]);
        branch.NameBox.Text = "vorhanden";
        Run(branch.CheckNameAsync());
        Assert.Contains("gibt es schon", branch.ErrorOf("name"));
        branch.NameBox.Text = "mit leerzeichen";
        Run(branch.CheckNameAsync());
        Assert.NotNull(branch.ErrorOf("name"));
        Assert.False(Run(branch.AcceptAsync()));
        Assert.NotNull(branch.ErrorOf("name"));
        branch.NameBox.Text = "feature/neu";
        branch.CheckoutBox.IsChecked = true;
        Assert.True(Run(branch.AcceptAsync()));
        Assert.Equal("feature/neu", Sync(() => repo.Status().Branch));

        var tag = new TagDialog(repo.Root, sha, "Basis", []);
        Assert.False(tag.PushBox.IsVisible);
        Assert.False(Run(tag.AcceptAsync()));
        Assert.NotNull(tag.ErrorOf("name"));
        tag.NameBox.Text = "v1.0";
        tag.MessageBox.Text = "Erste Version";
        Assert.True(Run(tag.AcceptAsync()));
        Assert.Null(tag.PushRemote);
        Assert.Contains(Run(GitService.RefsAsync(repo.Root)), item => item is { Name: "v1.0", TagMessage: not null });

        repo.Write("a.txt", "zwei\n");
        repo.Write("neu.txt", "neu\n");
        var stash = new StashDialog(repo.Root, 2);
        stash.MessageBox.Text = "Zwischenstand";
        Assert.True(Run(stash.AcceptAsync()));
        Assert.True(Sync(() => repo.Status().IsClean));
        Assert.Contains("Zwischenstand", Assert.Single(Run(GitService.StashesAsync(repo.Root))).Message);

        var reset = new ResetDialog(repo.Root, sha, "Basis", "main");
        Assert.Equal(ResetMode.Mixed, reset.Mode);
        reset.HardButton.IsChecked = true;
        Assert.Equal(ResetMode.Hard, reset.Mode);
        Assert.Equal("Hart zurücksetzen", AutomationName(reset.AcceptButton));

        var push = new PushDialog(repo.Root, ["origin"], "main", null);
        Assert.True(push.UpstreamBox.IsChecked);
        Assert.True(push.ForceBox.IsVisible);
        push.RemoteBranchBox.Text = "";
        Assert.False(Run(push.AcceptAsync()));
        Assert.NotNull(push.ErrorOf("remoteBranch"));
        push.RemoteBranchBox.Text = "main";
        push.ForceBox.IsChecked = true;
        Assert.True(Run(push.AcceptAsync()));
        Assert.Equal(new PushRequest("origin", "main", null, SetUpstream: true, ForceWithLease: true), push.Request);

        // the policy hides force push, and so does a protected branch
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableForcePush");
        Assert.False(new PushDialog(repo.Root, ["origin"], "main", "origin/main").ForceBox.IsVisible);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        var noRemote = new PushDialog(repo.Root, [], "main", null);
        Assert.False(noRemote.AcceptButton.IsEnabled);
    }

    [AvaloniaFact]
    public void Pull_requests_of_a_matching_account_show_in_the_sidebar_and_a_new_one_opens_in_the_browser()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        var hoster = new FakeHoster();
        HttpClients.HandlerForTests = hoster;
        var opened = new List<string>();
        Ui.OpenExternalForTests = opened.Add;
        try
        {
            AccountService.Create(new AccountInput { Name = "GitHub", Kind = HostingKind.GitHub, UserName = "anna", Token = "ghp_test" });
            Run(GitService.AddRemoteAsync(repo.Root, "origin", "https://github.com/Real-TTX/ThixGit.git"));
            const string pull = """
                {"number":42,"title":"Neue Anmeldung","user":{"login":"anna"},"head":{"ref":"feature/login"},"base":{"ref":"main"},"state":"open",
                 "draft":true,"html_url":"https://github.com/Real-TTX/ThixGit/pull/42","updated_at":"2026-12-14T09:00:00Z"}
                """;
            hoster.Respond = request => request.Uri.AbsolutePath switch
            {
                "/repos/Real-TTX/ThixGit/pulls" when request.Method == HttpMethod.Get => FakeHoster.Ok($"[{pull}]"),
                "/repos/Real-TTX/ThixGit/pulls" => FakeHoster.Json(System.Net.HttpStatusCode.Created, pull),
                _ => FakeHoster.Json(System.Net.HttpStatusCode.NotFound, """{"message":"Not Found"}"""),
            };
            var (view, window) = Open(repo.Root);
            Pump(window, () => view.PullRequests is { Count: 1 });
            Assert.NotNull(view.Hosted);
            var item = Assert.Single(view.Nav.Shown[SidebarSection.PullRequests]);
            Assert.Equal("#42 Neue Anmeldung", item.Name);
            view.Nav.Activate(item);
            Assert.Equal("https://github.com/Real-TTX/ThixGit/pull/42", opened.Last());

            // a click opens it in a tab ("PR #42") with the link
            view.Nav.Choose(item);
            Assert.Equal("PR #42", view.Tabs.Selected!.Title);
            var details = Assert.IsType<PullRequestView>(view.Tabs.Selected.Content);
            opened.Clear();
            Click(details.OpenButton);
            Assert.Equal("https://github.com/Real-TTX/ThixGit/pull/42", Assert.Single(opened));
            Assert.False(details.CheckoutButton.IsEnabled); // feature/login is on no remote yet

            view.Actions.ShowDialog = async dialog =>
            {
                var create = (PullRequestDialog)dialog;
                create.TitleBox.Text = "";
                Assert.False(await create.AcceptAsync());
                Assert.NotNull(create.ErrorOf(nameof(PullRequestInput.Title)));
                create.TitleBox.Text = "Neue Anmeldung";
                return await create.AcceptAsync();
            };
            Run(view.Actions.CreatePullRequestAsync("feature/login"));
            Assert.Contains(hoster.Requests, request => request.Method == HttpMethod.Post && request.Body.Contains("Neue Anmeldung", StringComparison.Ordinal));
            Assert.Equal(InfoSeverity.Success, view.Message.Severity);
            Assert.Equal("https://github.com/Real-TTX/ThixGit/pull/42", opened.Last());
            Close(view, window);
        }
        finally
        {
            HttpClients.HandlerForTests = null;
        }
    }

    [AvaloniaFact]
    public void Two_views_keep_their_own_state_sizes_are_remembered_and_Detach_stops_refreshing()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Links", ("a.txt", "eins\n")));
        var second = Sync(() => repo.Init("zweites"));
        Sync(() => repo.Commit(second, "Rechts 1", ("b.txt", "b\n")));
        Sync(() => repo.Commit(second, "Rechts 2", ("b.txt", "c\n")));
        var left = new RepositoryView(repo.Root, null);
        var right = new RepositoryView(second, null);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        var window = Show(grid, 2400, 800);
        Run(left.Loading);
        Run(right.Loading);
        Settle(window);

        Assert.Single(left.Commits);
        Assert.Equal(2, right.Commits.Count);
        right.SelectCommit(right.Commits[1].Sha);
        left.Toolbar.SearchBox.Text = "Links";
        Settle(window);
        Assert.Equal(right.Commits[1].Sha, right.Graph.SelectedSha);
        Assert.Equal(left.Commits[0].Sha, left.Graph.SelectedSha);
        Assert.Equal("Links", left.Graph.Highlight);
        Assert.Null(right.Graph.Highlight);

        // the splitters: the height of the details below the graph, the width of the files beside the diffs – remembered for new views
        Assert.Equal(0.4, left.DetailsShare, 3); // the details take 40 % of the tab by default – a share, not pixels
        left.SetDetailsShare(0.3);
        left.HistoryInspector.SetFilesWidth(333);
        right.Changes.SetFilesWidth(350);
        right.SetDetailsShare(0.01); // clamped to the smallest share
        Assert.Equal(SettingsService.MinHistoryDetailsShare, SettingsService.Get().HistoryDetailsShare);
        left.SetDetailsShare(0.3);
        Assert.Equal(0.3, SettingsService.Get().HistoryDetailsShare, 3);
        Assert.Equal(333, SettingsService.Get().CommitFilesWidth);
        Assert.Equal(350, SettingsService.Get().ChangesFilesWidth);
        var third = new RepositoryView(repo.Root, new RepositoryRecord { Name = "Mein Repo" });
        Assert.Equal(0.3, third.DetailsShare, 3);
        Assert.Equal(333, third.HistoryInspector.FilesWidth);
        Assert.Equal(350, third.Changes.FilesWidth);
        Assert.Equal("Mein Repo", third.Title);
        Run(third.Loading);
        third.Detach();

        // after Detach a view no longer follows its repository
        right.Detach();
        Sync(() => repo.Commit(second, "Rechts 3", ("b.txt", "d\n")));
        Run(left.RefreshAsync());
        Pump(window, () => false, seconds: 1);
        Assert.Equal(2, right.Commits.Count);
        left.Detach();
        window.Close();
    }

    [AvaloniaFact]
    public void The_view_renders_in_light_and_dark()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Erster", ("a.txt", "eins\n")));
        Run(GitService.CreateBranchAsync(repo.Root, "feature", "HEAD", checkout: true));
        Sync(() => repo.Commit("Feature", ("b.txt", "b\n")));
        Run(GitService.CheckoutAsync(repo.Root, "main"));
        Sync(() => repo.Commit("Main", ("c.txt", "c\n")));
        repo.Write("a.txt", "zwei\n");
        var (view, window) = Open(repo.Root);
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current!.RequestedThemeVariant = theme;
                Settle(window);
                Save(window, $"repository-view-{theme}");
                view.SelectCommit(view.Commits[0].Sha);
                Settle(window);
                Save(window, $"repository-view-details-{theme}");
                view.SelectWorkInProgress();
                Settle(window);
            }
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = null;
        }

        Close(view, window);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------

    private static (RepositoryView View, Window Window) Open(string root)
    {
        var view = new RepositoryView(root, null);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("260,*") };
        grid.Children.Add(new ScrollViewer { Content = view.Nav });
        Grid.SetColumn(view, 1);
        grid.Children.Add(view);
        var window = Show(grid, 1620);
        Run(view.Loading);
        Settle(window);
        return (view, window);
    }

    private static void Close(RepositoryView view, Window window)
    {
        view.Detach();
        window.Close();
        Settle(window);
    }

    private static Window Show(Control content, double width = 1360, double height = 820)
    {
        var window = new Window { Width = width, Height = height, Content = content };
        window.Show();
        Settle(window);
        return window;
    }

    /// <summary>
    /// Runs TestRepo's blocking helpers (they wait for GitService with GetResult) without the dispatcher's synchronization context – on the
    /// UI thread its continuations would wait for the blocked thread itself.
    /// </summary>
    private static T Sync<T>(Func<T> work)
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return work();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    /// <summary>Runs a task of the UI thread to its end while the dispatcher keeps running (its continuations come back here).</summary>
    private static void Run(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            RunFor(TimeSpan.FromMilliseconds(5));
        }

        Assert.True(task.IsCompleted, "the task did not finish within 60 s");
        task.GetAwaiter().GetResult();
    }

    private static T Run<T>(Task<T> task)
    {
        Run((Task)task);
        return task.Result;
    }

    /// <summary>Lets the dispatcher run until the condition holds (git and the watcher take their time).</summary>
    private static void Pump(Window window, Func<bool> condition, int seconds = 20)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            RunFor(TimeSpan.FromMilliseconds(10));
        }

        Settle(window);
        if (seconds > 1)
        {
            Assert.True(condition(), "the view did not get there in time");
        }
    }

    private static void Settle(Window window)
    {
        for (var round = 0; round < 4; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }

    private static void Click(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    private static void ClickItem(MenuItem item) => item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

    private static List<string> Headers(ContextMenu menu) => menu.Items.OfType<MenuItem>().Select(item => (string)item.Header!).ToList();

    private static MenuItem Item(ContextMenu menu, string header) => menu.Items.OfType<MenuItem>().Single(item => (string)item.Header! == header);

    private static string? AutomationName(Control control) => Avalonia.Automation.AutomationProperties.GetName(control);

    private static string ToolLabel(Button button) => ((TextBlock)((StackPanel)button.Content!).Children[1]).Text!;

    private static List<string> TextsOf(Control root) =>
        root.GetLogicalDescendants().OfType<TextBlock>().Concat(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<TextBlock>())
            .Select(text => text.Text ?? "").ToList();

    /// <summary>A long linear history in one git call (fast-import), oldest "Commit 1".</summary>
    private static void FastImport(string root, int count)
    {
        var script = new StringBuilder();
        for (var index = 1; index <= count; index++)
        {
            var message = $"Commit {index}";
            script.Append("commit refs/heads/main\n");
            script.Append($"committer Anna Berger <anna@example.com> {1_764_000_000 + index * 60} +0100\n");
            script.Append($"data {Encoding.UTF8.GetByteCount(message)}\n{message}\n");
            if (index > 1)
            {
            }

            script.Append($"M 644 inline file.txt\ndata {Encoding.UTF8.GetByteCount(index + "\n")}\n{index}\n\n");
        }

        Run(GitCli.RunAsync(root, ["fast-import", "--quiet"], new GitRunOptions { Input = script.ToString() }));
        Run(GitCli.RunAsync(root, ["reset", "--hard", "main"]));
    }
}
