using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Graph;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Platform;
using ThixGit.Dialogs;
using ThixGit.Views;
using static ThixGit.Tests.UiLoop;

namespace ThixGit.Tests;

/// <summary>
/// Layout 2 (15.12.2026): the reusable tab strip (open, the same key again, close by ×, middle click and Ctrl/Cmd+W, Ctrl+PageUp/PageDown,
/// at most eight closable tabs, two strips side by side), the tab Änderungen like SourceTree's File Status (a hunk staged from the diff
/// beside the lists, the commit with "Sofort pushen", the clean state), the toolbar's new buttons (Merge …, Tag …, Im Ordner, Terminal),
/// the WIP row leading to Änderungen and the folded menu.
/// </summary>
public sealed class LayoutUiTests
{
    [AvaloniaFact]
    public void The_tab_strip_opens_selects_closes_and_keeps_at_most_eight_closable_tabs()
    {
        using var data = new TestData();
        var left = new ContentTabs();
        var right = new ContentTabs { MaxClosable = 2 };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { left } };
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        var window = Show(grid);
        var history = left.Add(new ContentTab("history", "commit-graph", "Verlauf", new TextBlock { Text = "Graph" }, isClosable: false));
        var changes = left.Add(new ContentTab("changes", "edit", "Änderungen", new TextBlock { Text = "Dateien" }, isClosable: false), select: false);
        var selections = new List<string>();
        var closed = new List<string>();
        left.SelectionChanged += (_, tab) => selections.Add(tab.Key);
        left.TabClosed += (_, tab) => closed.Add(tab.Key);
        Settle(window);
        Assert.Same(history, left.Selected);
        Assert.True(history.Content.IsVisible);
        Assert.False(changes.Content.IsVisible);
        Assert.False(history.CloseButton.IsVisible);

        // closable tabs: the same key again shows the tab open already (its content stays)
        var commit = left.Add(new ContentTab("commit:1", "commit-graph", "Commit 1", new TextBlock(), isClosable: true));
        Assert.Same(commit, left.Selected);
        Assert.Same(commit, left.Add(new ContentTab("commit:1", "commit-graph", "Commit 1", new TextBlock(), isClosable: true)));
        Assert.Equal(3, left.Tabs.Count);
        commit.Badge = "3";
        commit.BadgeState = TabBadgeState.Warning;
        Assert.Equal("Commit 1 (3)", Avalonia.Automation.AutomationProperties.GetName(commit.Header));

        // more than eight closable tabs: the oldest one goes
        for (var number = 2; number <= 9; number++)
        {
            left.Add(new ContentTab($"commit:{number}", "commit-graph", $"Commit {number}", new TextBlock(), isClosable: true));
        }

        Assert.Equal(ContentTabs.DefaultMaxClosable, left.Tabs.Count(tab => tab.IsClosable));
        Assert.Null(left.Find("commit:1"));
        Assert.Contains("commit:1", closed);
        Assert.NotNull(left.Find("history"));

        // Ctrl+PageUp / PageDown switch round, Ctrl/Cmd+W closes the selected closable tab – never a fixed one – and goes back to the tab before
        left.Select(changes);
        left.Select(left.Find("commit:5")!);
        Assert.True(left.HandleKey(Press(Avalonia.Input.Key.W, CommandModifier)));
        Assert.Null(left.Find("commit:5"));
        Assert.Same(changes, left.Selected);
        Assert.False(left.HandleKey(Press(Avalonia.Input.Key.W, CommandModifier)));
        Assert.Same(changes, left.Selected);
        Assert.True(left.HandleKey(Press(Avalonia.Input.Key.PageDown, KeyModifiers.Control)));
        Assert.Equal("commit:2", left.Selected!.Key);
        Assert.True(left.HandleKey(Press(Avalonia.Input.Key.PageUp, KeyModifiers.Control)));
        Assert.True(left.HandleKey(Press(Avalonia.Input.Key.PageUp, KeyModifiers.Control)));
        Assert.Same(history, left.Selected);
        Assert.True(left.HandleKey(Press(Avalonia.Input.Key.PageUp, KeyModifiers.Control)));
        Assert.Equal("commit:9", left.Selected!.Key);
        Assert.False(left.HandleKey(Press(Avalonia.Input.Key.A, KeyModifiers.Control)));

        // × and a middle click close a tab
        var six = left.Find("commit:6")!;
        six.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Null(left.Find("commit:6"));
        Settle(window);
        var seven = left.Find("commit:7")!;
        var center = seven.Header.TranslatePoint(new Point(10, seven.Header.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Middle);
        window.MouseUp(center, MouseButton.Middle);
        Settle(window);
        Assert.Null(left.Find("commit:7"));
        var eight = left.Find("commit:8")!;
        center = eight.Header.TranslatePoint(new Point(10, eight.Header.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Settle(window);
        Assert.Same(eight, left.Selected);
        Assert.False(left.Close(history));

        // a second strip has its own tabs and its own limit
        right.Add(new ContentTab("a", "file", "A", new TextBlock(), isClosable: true));
        right.Add(new ContentTab("b", "file", "B", new TextBlock(), isClosable: true));
        right.Add(new ContentTab("c", "file", "C", new TextBlock(), isClosable: true));
        Assert.Equal(["b", "c"], right.Tabs.Select(tab => tab.Key));
        Assert.Same(eight, left.Selected);
        Assert.Contains("commit:8", selections);
        window.Close();
    }

    [AvaloniaFact]
    public void The_changes_tab_shows_a_file_beside_the_lists_stages_a_hunk_commits_pushes_right_after_and_then_is_clean()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Zahlen", ("zahlen.txt", "eins\nzwei\ndrei\nvier\nfünf\nsechs\nsieben\nacht\nneun\nzehn\n")));
        Sync(() => repo.AddOrigin());
        Sync(() => repo.Git("push", "-u", "origin", "main"));
        repo.Write("zahlen.txt", "eins\nZWEI\ndrei\nvier\nfünf\nsechs\nsieben\nacht\nneun\nZEHN\n");
        var (view, window) = Open(repo.Root);

        // a dirty working tree opens on Änderungen: the WIP row is selected, the tab and the menu say how many files changed
        Assert.True(view.IsStagingShown);
        Assert.Equal(GraphLayout.WorkInProgressSha, view.Graph.SelectedSha);
        Assert.Equal("1", view.Tabs.Find(RepositoryView.ChangesTabKey)!.Badge);
        Assert.Equal("1", view.Nav.ChangesText);
        Assert.True(view.Nav.ChangesItem.IsCurrent);
        Assert.False(view.Changes.IsClean);
        Assert.False(view.Toolbar.SearchBox.IsVisible); // the search belongs to Verlauf

        // a click on the file: its diff beside the lists, with staging
        var file = view.StagingPanel.Unstaged.Files.Single();
        view.StagingPanel.Unstaged.Activate(file);
        Pump(window, () => view.Changes.Diff.Mode == DiffPaneMode.Diff && view.Changes.Diff.DiffView.Diff is { Hunks.Count: 2 });
        Assert.Same(view.Changes.Diff, view.DiffPane);
        Assert.Equal((file, ChangeListKind.Unstaged), view.StagingPanel.ActiveFile);
        Assert.Equal(DiffActions.Stage | DiffActions.Discard, view.Changes.Diff.DiffView.Actions);

        // the first hunk staged from the diff: the file is in both lists now
        Run(view.Changes.Diff.ApplyAsync(DiffActions.Stage, new PatchSelection([0], [])));
        Pump(window, () => view.StagingPanel.Staged.Files.Count == 1 && view.StagingPanel.Unstaged.Files.Count == 1);
        Assert.Contains("+ZWEI", Sync(() => repo.Git("diff", "--cached")));
        Assert.DoesNotContain("ZEHN", Sync(() => repo.Git("diff", "--cached")));

        // commit with "Sofort pushen": the branch is on the remote right after (and the choice is remembered)
        view.StagingPanel.PushAfterCommitBox.IsChecked = true;
        Assert.True(SettingsService.Get().PushAfterCommit);
        view.StagingPanel.SummaryBox.Text = "Zwei groß";
        Settle(window);
        Assert.Equal("1 Datei committen", Avalonia.Automation.AutomationProperties.GetName(view.StagingPanel.CommitButton));
        view.StagingPanel.RequestCommit();
        Pump(window, () => view.Commits.Count == 2 && view.Status is { Ahead: 0, Upstream: not null } && !view.Actions.IsBusy, seconds: 30);
        Assert.Equal(view.Commits[0].Sha, Sync(() => repo.Git("rev-parse", "origin/main")).Trim());

        // the rest discarded: "Keine Änderungen" with a check instead of the lists; the menu's number goes
        view.Actions.Confirm = (_, _, _, _) => Task.FromResult(true);
        Run(view.Actions.DiscardAsync(view.StagingPanel.Unstaged.Files.ToList()));
        Pump(window, () => view.Changes.IsClean);
        Assert.Null(view.Nav.ChangesText);
        Assert.Null(view.Tabs.Find(RepositoryView.ChangesTabKey)!.Badge);
        Assert.Contains("ist sauber", view.Changes.CleanText.Text);
        view.StagingPanel.PushAfterCommitBox.IsChecked = false;
        Close(view, window);
    }

    [AvaloniaFact]
    public void The_toolbar_merges_tags_opens_the_folder_and_a_terminal_and_the_WIP_row_leads_to_Änderungen()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        Run(GitService.CreateBranchAsync(repo.Root, "feature", "HEAD", checkout: true));
        Sync(() => repo.Commit("Feature", ("b.txt", "b\n")));
        Run(GitService.CheckoutAsync(repo.Root, "main"));
        var (view, window) = Open(repo.Root);
        Assert.True(view.IsHistoryShown);
        Assert.True(view.Toolbar.SearchBox.IsVisible);

        // Merge …: the dialog offers the other branches; its choice is merged
        var dialogs = new List<RepositoryDialog>();
        view.Actions.ShowDialog = async dialog =>
        {
            dialogs.Add(dialog);
            if (dialog is MergeDialog merge)
            {
                Assert.Equal(["feature"], merge.BranchBox.ItemsSource!.Cast<string>());
                merge.ModeBox.SelectedIndex = 2; // always a merge commit
                return await merge.AcceptAsync();
            }

            return false;
        };
        Click(view.Toolbar.MergeButton);
        Pump(window, () => view.Commits.Count == 3 && view.Commits[0].IsMerge);
        Assert.IsType<MergeDialog>(dialogs[0]);

        // Tag …: at the commit selected in the graph
        view.SelectCommit(view.Commits[2].Sha);
        Settle(window);
        Click(view.Toolbar.TagButton);
        Pump(window, () => dialogs.Count == 2);
        Assert.IsType<TagDialog>(dialogs[1]);

        // Im Ordner and Terminal: the folder of the repository (through the business layer for the terminal)
        var opened = new List<string>();
        var started = new List<(string Verb, string Target)>();
        Ui.OpenExternalForTests = opened.Add;
        FileSystemActions.ForTests = (verb, target) => started.Add((verb, target));
        Click(view.Toolbar.RevealButton);
        Click(view.Toolbar.TerminalButton);
        Assert.Equal(view.Root, Assert.Single(opened));
        var terminal = Assert.Single(started);
        Assert.Equal("terminal", terminal.Verb);
        Assert.EndsWith(GitParsers.NormalizePath(view.Root), terminal.Target, StringComparison.OrdinalIgnoreCase);

        // the WIP row: a click on it shows the tab Änderungen
        repo.Write("a.txt", "zwei\n");
        Run(view.RefreshAsync());
        Pump(window, () => view.Graph.IndexOf(GraphLayout.WorkInProgressSha) == 0);
        var point = view.Graph.TranslatePoint(new Point(300, CommitGraphView.HeaderHeight + 0.5 * CommitGraphView.RowHeight), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Settle(window);
        Assert.True(view.IsStagingShown);
        Close(view, window);
    }

    [AvaloniaFact]
    public void The_folded_menu_shows_the_repository_as_icons_and_the_toolbar_only_icons_in_a_narrow_window()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        repo.Write("a.txt", "zwei\n");
        var record = Run(RepositoryService.AddExistingAsync(repo.Root));
        var window = new MainWindow { Width = 960, Height = 700 };
        window.ShowFromTray();
        var view = window.OpenRepository(record)!;
        Run(view.Loading);
        Settle(window);
        Assert.True(view.Toolbar.IsCompact); // 960 px: the toolbar shows only its icons

        window.ToggleSidebar();
        Settle(window);
        Assert.True(view.Nav.IsFolded);
        Assert.True(view.Nav.ChangesItem.IsFolded);
        Assert.True(view.Nav.HeaderOf(SidebarSection.Local)!.IsFolded);
        Assert.Null(view.Nav.RowOf(view.Nav.Shown[SidebarSection.Local].Single())); // the entries need the open menu
        Assert.True(SettingsService.Get().IsSidebarCollapsed);
        window.ToggleSidebar();
        Settle(window);
        Assert.False(view.Nav.IsFolded);
        Assert.NotNull(view.Nav.RowOf(view.Nav.Shown[SidebarSection.Local].Single()));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public void A_jump_to_a_commit_from_a_tab_shows_Verlauf_closing_a_tab_gives_back_the_keyboard_and_stash_tabs_follow_the_stashes()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Erster", ("a.txt", "eins\n")));
        Sync(() => repo.Commit("Zweiter", ("a.txt", "zwei\n")));
        var (view, window) = Open(repo.Root);
        Assert.False(view.Toolbar.FetchButton.IsEnabled); // no remote: nothing to fetch (like Pull and Push)

        // a file's history in its own tab – the tab's × is enough, the pane has none; a commit picked there shows Verlauf with it
        Run(view.ShowFileHistoryAsync("a.txt"));
        Settle(window);
        Assert.False(view.IsHistoryShown);
        Assert.False(view.DiffPane.CanClose);
        var first = view.Commits[1].Sha;
        view.SelectCommit(first);
        Settle(window);
        Assert.True(view.IsHistoryShown);
        Assert.Equal(first, view.Graph.SelectedSha);

        // a commit tab closed with Ctrl/Cmd+W: Verlauf shows again and the graph has the keyboard (↑/↓ work on at once)
        Run(view.OpenCommitTabAsync(view.Commits[0].Sha));
        Settle(window);
        Assert.Equal("circle", view.Tabs.Selected!.Icon);
        view.Tabs.Selected.Content.Focus();
        Assert.True(view.Tabs.HandleKey(Press(Key.W, CommandModifier)));
        Settle(window);
        Assert.True(view.IsHistoryShown);
        Assert.True(view.Graph.IsFocused);

        // a stash in a tab: a newer stash moves its number (the title follows), dropped it closes
        repo.Write("a.txt", "drei\n");
        Run(GitService.StashAsync(repo.Root, "Erster Stash", includeUntracked: false));
        Run(view.RefreshAsync());
        Pump(window, () => view.Stashes.Count == 1);
        var stash = view.Stashes[0];
        Run(view.ShowStashAsync(stash));
        var tab = view.Tabs.Find($"stash:{stash.Sha}")!;
        Assert.Equal("stash@{0}", tab.Title);
        repo.Write("a.txt", "vier\n");
        Run(GitService.StashAsync(repo.Root, "Zweiter Stash", includeUntracked: false));
        Run(view.RefreshAsync());
        Pump(window, () => view.Stashes.Count == 2);
        Assert.Equal("stash@{1}", tab.Title);
        Run(GitService.StashDropAsync(repo.Root, view.Stashes.Single(each => each.Sha == stash.Sha)));
        Run(view.RefreshAsync());
        Pump(window, () => view.Stashes.Count == 1);
        Assert.Null(view.Tabs.Find($"stash:{stash.Sha}"));
        Close(view, window);
    }

    [AvaloniaFact]
    public void The_menu_folds_with_the_right_number_hides_empty_groups_and_keeps_the_cursor_in_a_filter_during_a_refresh()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        for (var number = 1; number <= RepositoryNav.FilterThreshold + 1; number++)
        {
            Sync(() => repo.Git("branch", $"feature/{number}"));
        }

        repo.Write("a.txt", "zwei\n");
        var (view, window) = Open(repo.Root);

        // no tags, no stashes, no remote: no empty groups – one quiet line for the remote
        Assert.Null(view.Nav.HeaderOf(SidebarSection.Tags));
        Assert.Null(view.Nav.HeaderOf(SidebarSection.Stashes));
        Assert.Null(view.Nav.HeaderOf(SidebarSection.Remote));
        Assert.Equal(0, view.Nav.Counts[SidebarSection.Tags]);
        Assert.NotNull(view.Nav.HeaderOf(SidebarSection.Local));

        // folded, a refresh with changes leaves the number out of the rail (the dot stands for it); unfolded it is back – never a "0"
        view.Nav.IsFolded = true;
        view.Nav.ChangesItem.IsFolded = true;
        Run(view.RefreshAsync());
        Settle(window);
        Assert.False(IsShown(view.Nav.ChangesItem, "1"));
        view.Nav.IsFolded = false;
        Settle(window);
        Assert.True(IsShown(view.Nav.ChangesItem, "1"));
        Assert.Equal("1", view.Nav.ChangesText);

        // the branches' filter keeps the cursor while a background refresh rebuilds the menu
        var filter = view.Nav.FilterOf(SidebarSection.Local)!;
        filter.Focus();
        filter.Text = "feature/1";
        Settle(window);
        Sync(() => repo.Git("branch", "neu"));
        Run(view.RefreshAsync());
        Settle(window);
        Assert.True(filter.IsFocused);
        Close(view, window);
    }

    [AvaloniaFact]
    public void A_conflicted_file_shows_its_blocks_and_the_ways_to_solve_them_instead_of_the_combined_diff()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\nzwei\ndrei\n")));
        Run(GitService.CreateBranchAsync(repo.Root, "seite", "HEAD", checkout: true));
        Sync(() => repo.Commit("Seite", ("a.txt", "eins\nZWEI seite\ndrei\n")));
        Run(GitService.CheckoutAsync(repo.Root, "main"));
        Sync(() => repo.Commit("Haupt", ("a.txt", "eins\nZWEI main\ndrei\n")));
        Assert.True(Run(GitService.MergeAsync(repo.Root, new MergeRequest("seite"))).HasConflicts);
        var (view, window) = Open(repo.Root);
        Assert.True(view.IsStagingShown);
        var conflicted = view.StagingPanel.Conflicts.Files.Single();

        view.StagingPanel.Conflicts.Activate(conflicted);
        Pump(window, () => view.Changes.IsConflictShown && view.Changes.Conflict.BlockCount == 1);
        Assert.False(view.Changes.Diff.IsVisible);
        Assert.Equal("1 Konfliktblock · beide geändert", view.Changes.Conflict.SummaryText);

        // "Ihre Seite nehmen" solves it: the preview goes, the diff stands beside the lists again
        view.Actions.Confirm = (_, _, _, _) => Task.FromResult(true);
        Click(view.Changes.Conflict.TheirsButton);
        Pump(window, () => view.StagingPanel.Conflicts.Files.Count == 0 && !view.Changes.IsConflictShown, seconds: 30);
        Assert.True(view.Changes.Diff.IsVisible);
        Assert.Contains("ZWEI seite", File.ReadAllText(Path.Combine(repo.Root, "a.txt")));
        Close(view, window);
    }

    [AvaloniaFact]
    public void The_open_repository_closes_from_the_picker_and_with_Ctrl_Shift_W()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        var record = Run(RepositoryService.AddExistingAsync(repo.Root));
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.ShowFromTray();
        var view = window.OpenRepository(record)!;
        Run(view.Loading);
        Settle(window);

        window.OpenPicker();
        Settle(window);
        Assert.True(window.RepositoryPicker.CloseButton.IsVisible);
        Click(window.RepositoryPicker.CloseButton);
        Settle(window);
        Assert.False(window.IsPickerOpen);
        Assert.Null(window.CurrentView);
        Assert.True(view.IsDetached);
        Assert.Equal("", SettingsService.Get().CurrentRepository);
        Assert.IsType<Pages.RepositoriesPage>(window.CurrentPage);

        // opened again: Ctrl/Cmd+Shift+W closes it as well
        view = window.OpenRepository(record)!;
        Run(view.Loading);
        Settle(window);
        window.Activate();
        window.KeyPressQwerty(PhysicalKey.W, (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control) | RawInputModifiers.Shift);
        Settle(window);
        Assert.Null(window.CurrentView);
        window.IsExiting = true;
        window.Close();
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------

    /// <summary>The menu item shows <paramref name="text"/> at its right (visible all the way up).</summary>
    private static bool IsShown(Control item, string text) =>
        item.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == text && block.IsEffectivelyVisible);

    private static KeyModifiers CommandModifier => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private static KeyEventArgs Press(Key key, KeyModifiers modifiers) => new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };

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

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Runs TestRepo's blocking helpers without the dispatcher's synchronization context.</summary>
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
        Assert.True(condition(), "the view did not get there in time");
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
}
