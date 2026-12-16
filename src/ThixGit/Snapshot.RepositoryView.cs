using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using MatDesktop;
using ThixGit.Core.Git;
using ThixGit.Core.Models;
using ThixGit.Views;

namespace ThixGit;

/// <summary>
/// The pictures of the repository view (B2) from atlas-web of <see cref="SampleRepositories"/> (the main window draws the view itself:
/// main-repository, main-repository-wip): repo-merge-conflict (the banner, the conflicted files) and the dialogs Branch, Tag, Push, Reset,
/// Stash, Pull Request; light and dark.
/// </summary>
internal static partial class Snapshot
{
    /// <summary>Every file <see cref="DrawRepositoryViewAsync"/> writes.</summary>
    public static IReadOnlyList<string> RepositoryViewFileNames =>
    [
        .. new[]
        {
            "repo-merge-conflict", "dialog-branch", "dialog-tag", "dialog-push", "dialog-reset", "dialog-stash", "dialog-merge", "dialog-pull-request",
        }.SelectMany(name => new[] { $"{name}-light.png", $"{name}-dark.png" }),
    ];

    /// <summary>
    /// Draws the dialogs of the repository view and – after starting a conflicting merge in atlas-web – the view with the conflict, in light and
    /// dark into <paramref name="folder"/>; returns the files written.
    /// </summary>
    public static async Task<IReadOnlyList<string>> DrawRepositoryViewAsync(string folder, SampleRepositories sample)
    {
        Directory.CreateDirectory(folder);
        var written = new List<string>();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        var view = new RepositoryView(sample.AtlasRoot, sample.Atlas);
        var window = new Window { Width = 1360, Height = 820, Content = view };
        window.Use(Window.BackgroundProperty, "Mat.Surface");
        try
        {
            window.Show();
            await view.Loading;
            Settle(window, waitLonger: true);

            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                written.AddRange(DrawDialogs(view, sample, folder, theme));
            }

            // the merge of fix/header into main runs into a conflict in src/header.css
            await sample.StartConflictingMergeAsync();
            await view.RefreshAsync();
            view.SelectWorkInProgress();
            if (view.Status?.Conflicted.FirstOrDefault() is { } conflicted)
            {
                await view.ShowFileDiffAsync(conflicted, ChangeListKind.Conflicted, null);
            }

            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                await Settled(window, view);
                written.Add(SaveTo(window, folder, $"repo-merge-conflict-{theme}.png"));
            }
        }
        finally
        {
            view.Detach();
            window.Close();
            Settle(window);
            Application.Current.RequestedThemeVariant = previousTheme;
        }

        return written;
    }

    private static IEnumerable<string> DrawDialogs(RepositoryView view, SampleRepositories sample, string folder, string theme)
    {
        var commit = view.Commits.First(item => item.Sha == sample.DetailsSha);
        var label = F("{0} „{1}“", "{0} “{1}”", commit.ShortSha, commit.Subject);
        var remotes = view.Remotes.Select(remote => remote.Name).ToList();
        var locals = view.Refs.Where(item => item.Kind == RefKind.LocalBranch).Select(item => item.Name).ToList();

        var branch = new Dialogs.BranchDialog(view.Root, commit.Sha, label, locals);
        branch.NameBox.Text = "feature/suche";
        yield return DrawDialog(branch, folder, $"dialog-branch-{theme}.png");

        var tag = new Dialogs.TagDialog(view.Root, commit.Sha, label, remotes);
        tag.NameBox.Text = "v0.3.0";
        tag.MessageBox.Text = "Anmeldung mit E-Mail und Passwort";
        tag.PushBox.IsChecked = true;
        yield return DrawDialog(tag, folder, $"dialog-tag-{theme}.png");

        var push = new Dialogs.PushDialog(view.Root, remotes, "fix/header", null);
        push.ForceBox.IsChecked = true;
        yield return DrawDialog(push, folder, $"dialog-push-{theme}.png");

        var reset = new Dialogs.ResetDialog(view.Root, commit.Sha, label, view.CurrentBranch);
        yield return DrawDialog(reset, folder, $"dialog-reset-{theme}.png");

        var stash = new Dialogs.StashDialog(view.Root, 3);
        stash.MessageBox.Text = "Halbfertige Suche";
        yield return DrawDialog(stash, folder, $"dialog-stash-{theme}.png");

        var merge = new Dialogs.MergeDialog(view.Root, view.CurrentBranch ?? "main", locals.Where(name => name != view.CurrentBranch).ToList());
        yield return DrawDialog(merge, folder, $"dialog-merge-{theme}.png");

        var account = new HostingAccount { Name = "GitHub (Anna)", Kind = HostingKind.GitHub, UserName = "anna-berger" };
        var hosted = new HostedRepository(account, "anna-berger", "atlas-web");
        var pull = new Dialogs.PullRequestDialog(view.Root, hosted, ["main", "feature/login", "fix/header"], "feature/login", "main", "Anmeldung: Passwort vergessen");
        pull.DescriptionBox.Text = "Fügt „Passwort vergessen“ zur Anmeldung hinzu.\n\nTesten: Abmelden, auf „Passwort vergessen“ klicken, Mail prüfen.";
        yield return DrawDialog(pull, folder, $"dialog-pull-request-{theme}.png");
    }

    private static string DrawDialog(Window dialog, string folder, string file)
    {
        dialog.Show();
        Settle(dialog, waitLonger: true);
        var name = SaveTo(dialog, folder, file);
        dialog.Close();
        Settle(dialog);
        return name;
    }

    /// <summary>Lets the view finish what it loads (details, refreshes after the watcher) and the layout settle.</summary>
    private static async Task Settled(Window window, RepositoryView view)
    {
        for (var round = 0; round < 3; round++)
        {
            Settle(window, waitLonger: true);
            await view.RefreshAsync();
        }

        Settle(window, waitLonger: true);
    }

    private static string SaveTo(TopLevel topLevel, string folder, string name)
    {
        var report = new SnapshotReport();
        Save(topLevel, folder, name, report);
        return name;
    }

}
