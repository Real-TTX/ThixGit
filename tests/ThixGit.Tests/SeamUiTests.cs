using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Views;

namespace ThixGit.Tests;

/// <summary>
/// What crosses the seams of wave B (merge step): the settings reach the open repository views (chips of remote branches, tags and stashes,
/// the layout and tab width of new diff panes, context lines and white space of a diff), "Öffnen" on a worktree opens a tab of the main
/// window, and the one sample of the snapshots builds what the pictures show (real git, its made-up GitHub answers – no network).
/// </summary>
public sealed class SeamUiTests
{
    [AvaloniaFact]
    public void The_settings_reach_the_open_views_and_a_worktree_opens_as_a_tab()
    {
        using var repo = Repo(r =>
        {
            r.Commit("Erste Version", ("a.txt", "eins\nzwei\ndrei\n"));
            r.AddOrigin();
            r.Git("push", "-u", "origin", "main");
            r.Git("tag", "-a", "v1.0", "-m", "Eins");
            r.Write("a.txt", "eins\nZWEI\ndrei\n");
            r.Git("stash", "push", "-m", "Zwischenstand");
            r.Git("worktree", "add", "-b", "seite", Path.Combine(r.Base, "seite"));
        });
        var window = Open();
        try
        {
            var view = window.OpenRepository(repo.Root);
            Wait(view.Loading);
            Settle(window);
            var labels = Labels(view);
            Assert.Contains(labels, label => label.Kind == RefKind.RemoteBranch);
            Assert.Contains(labels, label => label is { Kind: RefKind.Tag, Name: "v1.0" });
            Assert.Contains(labels, label => label.Kind == RefKind.Stash);

            // Einstellungen › Darstellung: the graph hides remote branches, tags and stashes; diffs open side by side with 7 lines of context
            SettingsService.Update(settings => settings with
            {
                GraphShowRemoteBranches = false, GraphShowTags = false, GraphShowStashes = false,
                DiffSideBySide = true, DiffContextLines = 7, DiffIgnoreWhitespace = true, DiffTabWidth = 2,
            });
            WaitUntil(window, () => !Labels(view).Any(label => label.Kind is RefKind.RemoteBranch or RefKind.Tag or RefKind.Stash));
            Assert.Contains(Labels(view), label => label is { Kind: RefKind.LocalBranch, Name: "main" });
            Assert.Equal(DiffLayout.SideBySide, DiffPane.DefaultLayout);
            Assert.Equal(2, DiffPane.DefaultTabWidth);

            Wait(view.ShowFileDiffAsync(new FileChange { Path = "a.txt", Kind = FileChangeKind.Added, Additions = 3 }, ChangeListKind.Commit, repo.Head()));
            Settle(window);
            Assert.True(view.IsDiffShown);
            Assert.Equal(DiffLayout.SideBySide, view.DiffPane.Layout);
            Assert.Equal(7, view.DiffPane.Request?.ContextLines);
            Assert.True(view.DiffPane.Request?.IgnoreWhitespace);
            view.CloseDiff();

            // "Öffnen" on the worktree of the sidebar: a tab of its own in the main window
            var worktree = Assert.Single(view.Worktrees, item => item.Path.TrimEnd('/', '\\').EndsWith("seite", StringComparison.OrdinalIgnoreCase));
            view.OpenRepository(worktree.Path);
            WaitUntil(window, () => window.OpenRepositories.Count == 2);
            Assert.NotNull(window.ViewOf(worktree.Path));
            foreach (var root in window.OpenRepositories)
            {
                window.CloseRepository(root);
            }
        }
        finally
        {
            DiffPane.DefaultLayout = DiffLayout.Unified;
            DiffPane.DefaultTabWidth = 4;
            CommitGraphView.UseAbsoluteDates = false;
            window.IsExiting = true;
            window.Close();
        }
    }

    [Fact]
    public async Task The_sample_of_the_snapshots_builds_its_repositories_and_records_without_the_network()
    {
        using var data = new TestData();
        var previousHandler = HttpClients.HandlerForTests;
        HttpClients.HandlerForTests = new SampleRepositories.Hoster();
        try
        {
            using (var sample = await SampleRepositories.CreateAsync(Path.Combine(data.Folder, "sample")))
            {
                Assert.True(sample.HasRepositories);
                await sample.RegisterAsync();

                // atlas-web: three branches, one ahead and one behind origin/main, a stash, the working tree with a staged, a changed and a new file
                var refs = await GitService.RefsAsync(sample.AtlasRoot);
                Assert.Equal(["feature/login", "fix/header", "main"], refs.Where(item => item.Kind == RefKind.LocalBranch).Select(item => item.Name).Order());
                var status = await GitService.StatusAsync(sample.AtlasRoot);
                Assert.Equal((1, 1), (status.Ahead, status.Behind));
                Assert.Equal(["src/login.js"], status.Staged.Select(file => file.Path));
                Assert.Equal(["docs/suche.md", "src/header.css"], status.Unstaged.Select(file => file.Path).Order());
                Assert.Single(await GitService.StashesAsync(sample.AtlasRoot));
                Assert.Equal("Anmeldeformular", (await GitService.CommitDetailsAsync(sample.AtlasRoot, sample.DetailsSha)).Commit.Subject);

                // the records point at the repositories; origin on GitHub matches the account and the made-up GitHub answers
                Assert.True(GitParsers.SamePath(sample.AtlasRoot, RepositoryService.LocalPath(sample.Atlas!)!));
                Assert.Equal(["Atlas Web", "Begrüßer"], sample.OpenTabs.Select(record => record.Name));
                var hosted = HostingService.Match(SampleRepositories.AtlasRemoteUrl);
                Assert.NotNull(hosted);
                var pulls = await HostingService.PullRequestsAsync(hosted);
                Assert.Equal([14, 13], pulls.Select(pull => pull.Number));

                // begruesser: an uncommitted change of the class and the logo; konflikt stopped in a merge
                Assert.Equal([SampleRepositories.BinaryFile, SampleRepositories.CodeFile], (await GitService.StatusAsync(sample.GreeterRoot)).Unstaged.Select(file => file.Path).Order());
                Assert.Equal(RepositoryOperation.Merge, (await GitService.StatusAsync(sample.ConflictRoot)).Operation);

                // the Projektordner: Source brought atlas-web, begruesser and konflikt (archiv/prototyp on its ignored list); Kunden found
                // shop-api in the background but did not take it in
                Assert.Equal(["Atlas Web", "Begrüßer", "konflikt"], RepositoryFolderService.Repositories(sample.Source!.Id).Select(record => record.Name).Order());
                Assert.Equal([SampleRepositories.PrototypeRelative], RepositoryFolderService.LastScan(sample.Source.Id)!.Ignored);
                var customers = RepositoryFolderService.LastScan(sample.Customers!.Id)!;
                Assert.True(customers.IsBackground);
                Assert.True(GitParsers.SamePath(sample.ShopRoot, customers.NotAdded.Single()));
                Assert.Empty(RepositoryFolderService.Repositories(sample.Customers.Id));
                Assert.Null(RepositoryService.FindByPath(sample.DotfilesRoot)!.FolderId);
                Assert.Equal(OperatingSystem.IsMacOS() ? "/Users/anna/Source/atlas-web" : OperatingSystem.IsLinux() ? "/home/anna/Source/atlas-web" : @"C:\Users\Anna\Source\atlas-web", sample.Display(sample.AtlasRoot));
            }

            Assert.Null(GitCli.EnvironmentForTests);
        }
        finally
        {
            HttpClients.HandlerForTests = previousHandler;
            AppClock.Pin(null);
        }
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private static List<GraphRefLabel> Labels(RepositoryView view) => view.Graph.Items.SelectMany(entry => entry.Refs).ToList();

    /// <summary>A TestRepo made without the UI thread's synchronization context (its helpers block on git).</summary>
    private static TestRepo Repo(Action<TestRepo> setup)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            var repo = new TestRepo();
            setup(repo);
            return repo;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static MainWindow Open()
    {
        var window = new MainWindow { Width = 1400, Height = 860 };
        window.ShowFromTray();
        Settle(window);
        return window;
    }

    private static void Wait(Task task)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && watch.Elapsed < TimeSpan.FromMinutes(1))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        task.GetAwaiter().GetResult();
    }

    private static void WaitUntil(Window window, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            Settle(window);
        }

        Assert.True(condition());
    }

    private static void Settle(Window window)
    {
        for (var round = 0; round < 8; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
