using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Graph;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Views;
using static ThixGit.Tests.UiLoop;

namespace ThixGit.Tests;

/// <summary>
/// How the repository view runs its work against real git (TestRepo): one queue for every write (two stages at once, a double commit, the
/// background fetch kept out), one read per action, a refresh that keeps the history when no ref moved, the next page and a refresh at the
/// same time, an open diff that follows the repository, details that fail to load, the comparison given back by a click, the menu key,
/// a renamed record, "Alle Änderungen verwerfen" saying that the staged changes go too, the row's discard keeping the staged part, a stash
/// picked from a stale list, and Abbrechen once a pull merges.
/// </summary>
public sealed class RepositoryViewFlowTests
{
    [AvaloniaFact]
    public void Every_write_of_the_view_waits_its_turn_and_the_commit_button_waits_with_it()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n"), ("b.txt", "zwei\n")));
        repo.Write("a.txt", "eins\nA\n");
        repo.Write("b.txt", "zwei\nB\n");
        repo.Write("c.txt", "drei\n");
        var (view, window) = Open(repo.Root);
        Run(view.Actions.StageAsync(["c.txt"]));
        view.StagingPanel.SummaryBox.Text = "Bereit";
        Settle(window);
        Assert.True(view.StagingPanel.CommitButton.IsEnabled);

        // two stages right after each other: both run, one after the other – no index.lock error; the commit button waits meanwhile
        var first = view.Actions.StageAsync(["a.txt"]);
        var second = view.Actions.StageAsync(["b.txt"]);
        Assert.True(view.Actions.IsWriting);
        Assert.False(view.StagingPanel.CommitButton.IsEnabled);
        Assert.False(view.Toolbar.UndoButton.IsEnabled);
        Run(first);
        Run(second);
        Pump(window, () => view.StagingPanel.Staged.Files.Count == 3);
        Assert.Null(view.Message.Text);
        Assert.False(view.Actions.IsWriting);
        Assert.True(view.StagingPanel.CommitButton.IsEnabled);

        // while a write runs the background fetch keeps out of the repository
        var busyDuringWrite = false;
        Run(view.Actions.RunAsync("Probe", _ =>
        {
            busyDuringWrite = AutoFetchService.IsBusy(repo.Root);
            return Task.CompletedTask;
        }));
        Assert.True(busyDuringWrite);
        Assert.False(AutoFetchService.IsBusy(repo.Root));
        Close(view, window);
    }

    [AvaloniaFact]
    public void A_second_commit_request_while_one_runs_is_ignored_and_text_typed_meanwhile_stays()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        repo.Write("a.txt", "zwei\n");
        var (view, window) = Open(repo.Root);
        Run(view.Actions.StageAllAsync());
        Settle(window);
        view.StagingPanel.SummaryBox.Text = "Erster Versuch";
        Settle(window);

        // a double Ctrl/Cmd+Enter: one commit; the person starts the next message before the refresh came back
        view.StagingPanel.RequestCommit();
        view.StagingPanel.RequestCommit();
        view.StagingPanel.SummaryBox.Text = "Nächster Commit";
        Pump(window, () => view.Commits.Count == 2 && view.Status is { IsClean: true } && !view.Actions.IsWriting);
        Wait(window, 600);

        Assert.Equal(2, view.Commits.Count);
        Assert.Equal("Erster Versuch", view.Commits[0].Subject);
        Assert.Null(view.Message.Text);
        Assert.Equal("Nächster Commit", view.StagingPanel.SummaryBox.Text);
        Close(view, window);
    }

    [AvaloniaFact]
    public void One_action_reads_the_repository_once()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        repo.Write("a.txt", "zwei\n");
        var (view, window) = Open(repo.Root);
        Wait(window, 1200); // the watcher's events of opening are over

        var before = view.LoadCount;
        Run(view.Actions.StageAsync(["a.txt"]));
        Wait(window, 1500); // GitService's change (120 ms) and the watcher's burst (300 ms) would come by now
        Assert.Equal(before + 1, view.LoadCount);
        Assert.Single(view.StagingPanel.Staged.Files);
        Close(view, window);
    }

    [AvaloniaFact]
    public void A_refresh_without_moved_refs_keeps_the_history_and_reads_the_status()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Erster", ("a.txt", "eins\n")));
        var head = Sync(() => repo.Commit("Zweiter", ("a.txt", "zwei\n")));
        var (view, window) = Open(repo.Root);
        var loaded = view.Commits[0];

        // only the working tree changed: the WIP row comes, the commits are the ones read before (no git log)
        repo.Write("neu.txt", "neu\n");
        Run(view.RefreshAsync());
        Assert.True(view.Graph.Items[0].IsWorkInProgress);
        Assert.Same(loaded, view.Commits[0]);

        // a new branch moves the refs: the history is read again
        Sync(() => repo.Git("branch", "seite", head));
        Run(view.RefreshAsync());
        Assert.NotSame(loaded, view.Commits[0]);
        Assert.Contains(view.Graph.Items.Single(entry => entry.Sha == head).Refs, label => label.Name == "seite");
        Close(view, window);
    }

    [AvaloniaFact]
    public void The_next_page_and_a_refresh_at_the_same_time_keep_every_page()
    {
        using var repo = Sync(() => new TestRepo());
        FastImport(repo.Root, 2_150);
        var (view, window) = Open(repo.Root);
        Assert.Equal(RepositoryView.PageSize, view.Commits.Count);

        // the graph asks for the next page and a refresh starts before it is there
        view.Graph.ScrollIntoView(view.Graph.Items[^1].Sha);
        Dispatcher.UIThread.RunJobs();
        var refresh = view.RefreshAsync();
        Pump(window, () => refresh.IsCompleted && view.Commits.Count == 2_150, seconds: 30);
        Wait(window, 500);
        Assert.Equal(2_150, view.Commits.Count);
        Assert.Equal(2_150, view.Commits.Select(commit => commit.Sha).Distinct().Count());
        Close(view, window);
    }

    [AvaloniaFact]
    public void A_page_asked_for_after_the_history_moved_is_read_with_the_whole_history()
    {
        using var repo = Sync(() => new TestRepo());
        FastImport(repo.Root, 2_150);
        var (view, window) = Open(repo.Root);

        // a commit in a terminal, then the graph scrolls to its end before any refresh: --skip would no longer continue the loaded rows
        Sync(() => repo.Git("commit", "-q", "--allow-empty", "-m", "Neu von außen"));
        view.Graph.ScrollIntoView(view.Graph.Items[^1].Sha);
        Pump(window, () => view.Commits.Count == 2_151, seconds: 30);
        Wait(window, 800);
        Assert.Equal(2_151, view.Commits.Count);
        Assert.Equal(2_151, view.Commits.Select(commit => commit.Sha).Distinct().Count());
        Assert.Equal("Neu von außen", view.Commits[0].Subject);
        Assert.Equal("Commit 1", view.Commits[^1].Subject);
        Close(view, window);
    }

    [AvaloniaFact]
    public void An_open_diff_follows_the_repository_and_closes_when_its_file_is_gone()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\nzwei\n"), ("b.txt", "b\n")));
        repo.Write("a.txt", "eins\nzwei\nneu\n");
        var (view, window) = Open(repo.Root);
        var file = view.StagingPanel.Unstaged.Files.Single(change => change.Path == "a.txt");
        Run(view.ShowFileDiffAsync(file, ChangeListKind.Unstaged, null));
        Assert.True(view.IsDiffShown);
        var pane = view.DiffPane;
        var shown = pane.DiffView.Diff;
        Assert.NotNull(shown);

        // another file changes: the diff is the same, it stays as it is (selection, scroll position)
        pane.DiffView.SelectAll();
        repo.Write("b.txt", "b\nanders\n");
        Run(view.RefreshAsync());
        Wait(window, 300);
        Assert.Same(shown, pane.DiffView.Diff);
        Assert.NotNull(pane.DiffView.SelectedPatch);

        // the file itself changes in an editor: the diff shows the new lines
        repo.Write("a.txt", "eins\nzwei\nneu\nnoch eine\n");
        Run(view.RefreshAsync());
        Pump(window, () => pane.DiffView.Diff!.Hunks.SelectMany(hunk => hunk.Lines).Any(line => line.Text == "noch eine"));
        Assert.True(view.IsDiffShown);

        // everything staged in the panel beside it: no unstaged change of a.txt is left – the diff closes, its Discard cannot hit stale lines
        Run(view.Actions.StageAllAsync());
        Pump(window, () => !view.IsDiffShown);
        Assert.True(view.IsStagingShown);
        Assert.Equal(DiffPaneMode.Empty, view.Changes.Diff.Mode);
        Assert.Null(view.StagingPanel.ActiveFile);
        Close(view, window);
    }

    [AvaloniaFact]
    public void Details_that_fail_to_load_show_no_old_commit_and_load_again_next_time()
    {
        using var repo = Sync(() => new TestRepo());
        var head = Sync(() => repo.Commit("Erster", ("a.txt", "eins\n")));
        var (view, window) = Open(repo.Root);
        Pump(window, () => view.DetailsPanel.SubjectText == "Erster");
        var failures = 0;
        view.DetailsPanel.Failed += (_, _) => failures++;

        const string missing = "0123456789abcdef0123456789abcdef01234567";
        Run(view.DetailsPanel.ShowAsync(missing, 0));
        Assert.Equal(1, failures);
        Assert.Null(view.DetailsPanel.Details);
        Assert.Empty(view.DetailsPanel.Files.Files);
        Assert.Equal("Der Commit ließ sich nicht laden.", view.DetailsPanel.SubjectText);

        // asked again for the same commit: it tries again (no early return on the failed one)
        Run(view.DetailsPanel.ShowAsync(missing, 0));
        Assert.Equal(2, failures);
        Run(view.DetailsPanel.ShowAsync(head, 0));
        Assert.Equal("Erster", view.DetailsPanel.SubjectText);
        Close(view, window);
    }

    [AvaloniaFact]
    public void A_comparison_opens_in_a_tab_of_its_own_and_the_graph_keeps_the_commit_below_it()
    {
        using var repo = Sync(() => new TestRepo());
        var first = Sync(() => repo.Commit("Erster", ("a.txt", "eins\n")));
        Sync(() => repo.Commit("Zweiter", ("a.txt", "zwei\n")));
        var (view, window) = Open(repo.Root);
        view.SelectCommit(first);
        Pump(window, () => view.DetailsPanel.SubjectText == "Erster");

        Run(view.Actions.CompareWithHeadAsync(first));
        var tab = view.Tabs.Selected!;
        Assert.True(tab.IsClosable);
        Assert.Equal($"{first[..7]} ↔ HEAD", tab.Title);
        var comparison = Assert.IsType<CommitInspector>(tab.Content);
        Assert.Equal((first, "HEAD"), comparison.Details.Comparison);
        Pump(window, () => comparison.Diff.Request is { Source: DiffSource.Range, Path: "a.txt" });
        Assert.Null(view.DetailsPanel.Comparison); // below the graph the commit stays

        // a double click on the row opens the commit in a tab too; Ctrl/Cmd+W closes it and the comparison is shown again
        view.ShowHistory();
        var index = view.Graph.IndexOf(first);
        var point = view.Graph.TranslatePoint(new Point(300, CommitGraphView.HeaderHeight + (index + 0.5) * CommitGraphView.RowHeight), window)!.Value;
        for (var click = 0; click < 2; click++)
        {
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
        Pump(window, () => view.Tabs.Selected is { Content: CommitInspector { Details.SubjectText: "Erster" } } selected && selected.Key == $"commit:{first}");
        view.Focus();
        window.KeyPressQwerty(PhysicalKey.W, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        Settle(window);
        Assert.Null(view.Tabs.Find($"commit:{first}"));
        Assert.True(view.IsHistoryShown); // back where the double click came from
        Assert.Equal("Erster", view.DetailsPanel.SubjectText);
        Close(view, window);
    }

    [AvaloniaFact]
    public void The_menu_key_opens_the_menu_of_the_selected_row()
    {
        using var repo = Sync(() => new TestRepo());
        var first = Sync(() => repo.Commit("Erster", ("a.txt", "eins\n")));
        Sync(() => repo.Commit("Zweiter", ("a.txt", "zwei\n")));
        var (view, window) = Open(repo.Root);
        view.SelectCommit(first);
        view.Graph.Focus();
        Settle(window);

        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        Settle(window);
        Assert.NotNull(view.LastMenu);
        Assert.Contains("Mit HEAD vergleichen", Headers(view.LastMenu!));
        view.LastMenu!.Close();

        var requests = new List<GraphEntry>();
        view.Graph.ContextRequested += (_, request) => requests.Add(request.Entry);
        window.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
        Settle(window);
        Assert.Equal(first, Assert.Single(requests).Sha);
        view.LastMenu?.Close();
        Close(view, window);
    }

    [AvaloniaFact]
    public void A_changed_record_renames_the_view_and_moves_the_pull_request_target()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Erster", ("a.txt", "eins\n")));
        var record = new RepositoryRecord { Name = "Atlas Web", DefaultBranch = "main" };
        var view = new RepositoryView(repo.Root, record);
        var window = Show(view);
        Run(view.Loading);
        var renamed = 0;
        view.TitleChanged += (_, _) => renamed++;

        view.UpdateRecord(record with { Name = "Atlas", DefaultBranch = "develop" });
        Assert.Equal("Atlas", view.Title);
        Assert.Equal("Atlas", Avalonia.Automation.AutomationProperties.GetName(view));
        Assert.Equal("develop", view.Record!.DefaultBranch);
        Assert.Equal(1, renamed);
        view.UpdateRecord(view.Record with { Description = "nur die Beschreibung" });
        Assert.Equal(1, renamed);
        Close(view, window);
    }

    [AvaloniaFact]
    public void Discarding_everything_says_that_the_staged_changes_go_too()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        repo.Write("a.txt", "zwei\n");
        repo.Write("b.txt", "neu\n");
        Sync(() => repo.Git("add", "a.txt", "b.txt"));
        var (view, window) = Open(repo.Root);
        var questions = new List<(string Title, string Message)>();
        view.Actions.Confirm = (title, message, _, _) =>
        {
            questions.Add((title, message));
            return Task.FromResult(false);
        };

        view.ShowContextMenu(view.Graph.Items[0], null);
        var item = view.LastMenu!.Items.OfType<MenuItem>().Single(entry => (string)entry.Header! == "Alle Änderungen verwerfen (auch gestagte) …");
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Pump(window, () => questions.Count == 1);
        Assert.Equal("Alle Änderungen verwerfen?", questions[0].Title);
        Assert.Contains("2 Dateien – gestagte und nicht gestagte", questions[0].Message);
        Assert.Contains("neue Dateien werden gelöscht", questions[0].Message);
        Assert.Equal(2, view.StagingPanel.Staged.Files.Count); // answered no: nothing happened
        Close(view, window);
    }

    [AvaloniaFact]
    public void Abbrechen_goes_away_once_the_action_says_it_cannot_be_cancelled_and_closing_the_tab_lets_it_finish()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        var (view, window) = Open(repo.Root);
        var merging = new TaskCompletionSource();
        var cancelled = false;
        var run = view.Actions.RunAsync("Pull", async (token, progress) =>
        {
            progress!.Report(new GitProgress("Receiving objects", 40, ""));
            await Task.Delay(200, CancellationToken.None);
            progress.Report(new GitProgress("Führe origin/main zusammen …", null, "") { CanCancel = false });
            await merging.Task;
            cancelled = token.IsCancellationRequested;
        }, network: true);

        Pump(window, () => view.Toolbar.ProgressText.Text?.Contains("zusammen") == true);
        Assert.False(view.Toolbar.CancelButton.IsVisible);
        view.Actions.Cancel(); // a click that came late: ignored
        view.Detach(); // the tab is closed: the action is not cancelled either
        merging.SetResult();
        Run(run);
        Assert.False(cancelled);
        window.Close();
        Settle(window);
    }

    [AvaloniaFact]
    public void Discarding_an_unstaged_row_keeps_what_is_staged_of_the_same_file()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        repo.Write("a.txt", "zwei\n");
        Sync(() => repo.Git("add", "a.txt"));
        repo.Write("a.txt", "drei\n");
        var (view, window) = Open(repo.Root);
        view.Actions.Confirm = (_, _, _, _) => Task.FromResult(true);

        view.StagingPanel.Unstaged.RaiseDiscard(view.StagingPanel.Unstaged.Files[0]);
        Pump(window, () => view.Status is { Unstaged.Count: 0 });
        Assert.Equal("zwei\n", repo.Read("a.txt"));
        Assert.Single(view.StagingPanel.Staged.Files);
        Close(view, window);
    }

    [AvaloniaFact]
    public void A_stash_picked_from_a_list_that_moved_meanwhile_is_not_applied()
    {
        using var repo = Sync(() => new TestRepo());
        Sync(() => repo.Commit("Basis", ("a.txt", "eins\n")));
        repo.Write("a.txt", "alt\n");
        Sync(() => repo.Git("stash", "push", "-m", "alt"));
        var (view, window) = Open(repo.Root);
        var stale = view.Stashes.Single();
        view.Actions.Confirm = (_, _, _, _) => Task.FromResult(true);

        // another git (a terminal) pushes a stash meanwhile: stash@{0} is now another one
        repo.Write("a.txt", "neu\n");
        Sync(() => repo.Git("stash", "push", "-m", "neu"));
        Run(view.Actions.DropStashAsync(stale));
        Pump(window, () => view.Stashes.Count == 2);
        Assert.Contains("neu", Sync(() => repo.Git("stash", "list")));
        Assert.Contains("alt", Sync(() => repo.Git("stash", "list")));
        Close(view, window);
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------

    private static (RepositoryView View, Window Window) Open(string root)
    {
        var view = new RepositoryView(root, null);
        var window = Show(view);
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

    /// <summary>TestRepo's blocking helpers without the dispatcher's synchronization context (see RepositoryViewTests).</summary>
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

    /// <summary>Lets the dispatcher run for a while (what would come late has come).</summary>
    private static void Wait(Window window, int milliseconds)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            RunFor(TimeSpan.FromMilliseconds(10));
        }

        Settle(window);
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

    private static List<string> Headers(ContextMenu menu) => menu.Items.OfType<MenuItem>().Select(item => (string)item.Header!).ToList();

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
            script.Append($"M 644 inline file.txt\ndata {Encoding.UTF8.GetByteCount(index + "\n")}\n{index}\n\n");
        }

        Run(GitCli.RunAsync(root, ["fast-import", "--quiet"], new GitRunOptions { Input = script.ToString() }));
        Run(GitCli.RunAsync(root, ["reset", "--hard", "main"]));
    }
}
