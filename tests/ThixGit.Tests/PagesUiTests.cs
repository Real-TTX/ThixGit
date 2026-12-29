using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Dialogs;
using ThixGit.Pages;
using ThixGit.Views;

namespace ThixGit.Tests;

/// <summary>
/// The shell and its pages (wave B1) driven like a person would, against real git in temp folders (TestRepo): the open repositories in the
/// menu (kept alive, closed by ×, middle click and Ctrl/Cmd+W, back at the next start), the list, form and dialogs of repositories, profiles and
/// accounts, the settings tabs Git and Darstellung, "Git einrichten", the dialogs Klonen / Neues Repository / Anmeldung and the tray's own items.
/// Screenshots of every page and dialog in light and dark (THIXGIT_SCREENSHOTS keeps them).
/// </summary>
public sealed class PagesUiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXGIT_SCREENSHOTS");

    [AvaloniaFact]
    public void One_repository_is_open_at_a_time_the_title_bar_picks_another_Ctrl_Tab_goes_back_and_it_returns_at_the_next_start()
    {
        string other = "", third = "", fourth = "";
        using var repo = Repo(r =>
        {
            r.Commit("Erste Version", ("a.txt", "a\n"));
            other = r.Init("other");
            r.Commit(other, "Andere", ("b.txt", "b\n"));
            third = r.Init("drei");
            r.Commit(third, "Drei", ("c.txt", "c\n"));
            fourth = r.Init("vier");
            r.Commit(fourth, "Vier", ("d.txt", "d\n"));
            r.Git("checkout", "-b", "feature/login");
        });
        var first = Wait(RepositoryService.AddExistingAsync(repo.Root));
        var second = Wait(RepositoryService.AddExistingAsync(other));
        var window = Open();
        var page = window.RepositoriesPage;
        Assert.Equal(2, page.Table.Items.OfType<RepositoryRecord>().Count());
        Assert.Equal(("Repository wählen", (string?)null), window.RepositoryHeader);
        Assert.Equal("Mat.TextFaint", window.RepositoryDotState);

        // "Öffnen" (double click): the open repository – its name and branch in the title bar, its groups at the top of the menu
        Wait(window, page.OpenOrCloneAsync(first));
        var view = Assert.IsType<RepositoryView>(window.CurrentPage);
        Assert.True(SamePath(repo.Root, view.Root));
        Assert.Equal(["Repositories", "Profile", "Konten"], window.NavItems.Select(item => item.Label));
        Assert.Same(view.Nav, window.Nav.RepositoryContent);
        Assert.Null(window.Nav.Current); // the repository shows: no page item is current, its own tab is
        WaitUntil(window, () => window.RepositoryHeader == ("repo", "feature/login") && window.RepositoryDotState == "Mat.Success");
        Assert.True(view.Nav.HistoryItem.IsCurrent);
        Assert.Contains(AutoFetchService.WatchedRoots, root => SamePath(root, repo.Root));
        Assert.NotNull(RepositoryService.Get(first.Id)!.LastOpened);
        Assert.True(SamePath(SettingsService.Get().CurrentRepository, repo.Root));

        // another page: the repository's part of the menu stays, nothing of it is current; a click on "Verlauf" brings the repository back
        window.ShowProfiles();
        Assert.False(view.Nav.HistoryItem.IsCurrent);
        Assert.True(window.ProfilesNavItem.IsCurrent);
        view.Nav.HistoryItem.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Same(view, window.CurrentPage);
        Assert.True(view.Nav.HistoryItem.IsCurrent);
        Assert.False(window.ProfilesNavItem.IsCurrent);

        // the picker: Ctrl/Cmd+O opens it, Escape closes it; it lists both, the open one ticked
        window.Activate();
        window.KeyPressQwerty(PhysicalKey.O, CommandModifier);
        Settle(window);
        Assert.True(window.IsPickerOpen);
        Assert.Equal(2, window.RepositoryPicker.Shown.Count);
        Assert.False(window.RepositoryPicker.SearchBox.IsVisible); // few repositories: no search box
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Settle(window);
        Assert.False(window.IsPickerOpen);

        // a click on the title bar's button opens it; choosing another repository switches (the first view stays alive)
        Click(window.RepositoryPickerButton);
        Settle(window);
        Assert.True(window.IsPickerOpen);
        window.RepositoryPicker.Choose(window.RepositoryPicker.Shown.Single(record => record.Id == second.Id));
        Settle(window);
        Assert.False(window.IsPickerOpen);
        Assert.Same(window.ViewOf(other), window.CurrentPage);
        WaitUntil(window, () => window.RepositoryHeader.Name == "other");
        Assert.Same(window.ViewOf(other)!.Nav, window.Nav.RepositoryContent);
        Assert.Same(view, window.ViewOf(repo.Root));
        Assert.False(view.IsDetached);
        Assert.True(SamePath(SettingsService.Get().CurrentRepository, other));

        // Ctrl+Tab: back to the one used before – the same view, not loaded again
        var loads = view.LoadCount;
        window.KeyPress(Key.Tab, RawInputModifiers.Control, PhysicalKey.Tab, null);
        Settle(window);
        Assert.Same(view, window.CurrentPage);
        Assert.Equal(loads, view.LoadCount);
        Assert.Equal([Normalize(repo.Root), Normalize(other)], window.OpenRepositories.Select(Normalize));

        // the next start brings the open repository back
        var again = Open();
        Assert.True(SamePath(again.CurrentRepository!, repo.Root));
        Assert.Same(again.ViewOf(repo.Root), again.CurrentPage);
        again.IsExiting = true;
        again.Close();

        // at most three views stay alive: the oldest is let go of (no watcher, no auto fetch)
        var otherView = window.ViewOf(other)!;
        window.OpenRepository(third);
        window.OpenRepository(fourth);
        Settle(window);
        Assert.Equal(MainWindow.KeptAlive, window.OpenRepositories.Count);
        Assert.True(otherView.IsDetached);
        Assert.Null(window.ViewOf(other));
        Assert.DoesNotContain(AutoFetchService.WatchedRoots, root => SamePath(root, other));
        Assert.False(view.IsDetached);

        // closing the open repository: none is open, the list shows
        window.CloseRepository(fourth);
        Settle(window);
        Assert.Same(page, window.CurrentPage);
        Assert.Null(window.CurrentRepository);
        Assert.Null(window.Nav.RepositoryContent);
        Assert.Equal("", SettingsService.Get().CurrentRepository);
        Assert.True(window.RepositoriesNavItem.IsCurrent);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public void The_picker_searches_many_repositories_and_offers_to_clone_one_that_is_not_here()
    {
        using var repo = Repo(r => r.Commit("Erste Version", ("a.txt", "a\n")));
        var local = Wait(RepositoryService.AddExistingAsync(repo.Root));
        for (var number = 1; number <= 9; number++)
        {
            Wait(RepositoryService.CreateAsync(new RepositoryInput { Name = $"Projekt {number}", RemoteUrl = $"https://example.com/projekt-{number}.git", IsFavorite = number == 3 }));
        }

        var window = Open();
        window.OpenPicker();
        Settle(window);
        var picker = window.RepositoryPicker;
        Assert.True(picker.SearchBox.IsVisible);
        Assert.Equal(10, picker.Shown.Count);
        Assert.Equal("Projekt 3", picker.Shown[0].Name); // favourites first
        Assert.Contains(TextsOf(picker), text => text == "Nicht auf diesem Computer");

        picker.SearchBox.Text = "repo";
        Settle(window);
        Assert.Equal([local.Id], picker.Shown.Select(record => record.Id));
        picker.SearchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Settle(window);
        Assert.False(window.IsPickerOpen);
        Assert.True(SamePath(window.CurrentRepository!, repo.Root));

        // a repository that is not on this computer: "Klonen …" instead of opening it
        window.OpenPicker();
        Settle(window);
        RepositoryRecord? cloned = null;
        picker.CloneRequested += (_, record) => cloned = record;
        CloneDialog? dialog = null;
        window.RepositoriesPage.DialogOpening = shown => dialog = (CloneDialog)shown;
        picker.Choose(picker.Shown.First(record => record.Name == "Projekt 5"));
        Settle(window);
        Assert.Equal("Projekt 5", cloned?.Name);
        Assert.False(window.IsPickerOpen);
        Assert.Same(window.RepositoriesPage, window.CurrentPage);
        Assert.Equal("https://example.com/projekt-5.git", dialog?.UrlBox.Text);
        dialog!.Close();
        Settle(window);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public void The_repositories_page_searches_filters_sorts_and_clones_what_is_not_on_this_computer()
    {
        var bare = "";
        using var repo = Repo(r =>
        {
            r.Commit("Erste Version", ("a.txt", "a\n"));
            bare = r.AddOrigin();
            r.Git("push", "-u", "origin", "main");
        });
        SettingsService.Update(settings => settings with { CloneFolder = Path.Combine(repo.Base, "clones") });
        var local = Wait(RepositoryService.AddExistingAsync(repo.Root));
        var away = Wait(RepositoryService.CreateAsync(new RepositoryInput
        {
            Name = "Website", Group = "Privat", IsFavorite = true, RemoteUrl = TestRepo.FileUrl(bare), Color = "3",
        }));
        var window = Open();
        var page = window.RepositoriesPage;
        Assert.Equal("2 Repositories", page.CountText);
        Assert.Equal(["Website", "repo"], page.Table.Items.OfType<RepositoryRecord>().Select(record => record.Name)); // favourites first
        Assert.Contains("Nicht auf diesem Computer", TextsOf(page));

        // search, filter, sort (by group: a heading per group)
        page.Toolbar.Search.Text = "web";
        Settle(window);
        Assert.Equal(["Website"], page.Table.Items.OfType<RepositoryRecord>().Select(record => record.Name));
        Assert.Equal("1 von 2", page.CountText);
        page.Toolbar.Search.Text = "";
        page.Toolbar.FilterIndex = 2; // on this computer
        Settle(window);
        Assert.Equal(["repo"], page.Table.Items.OfType<RepositoryRecord>().Select(record => record.Name));
        Assert.Contains("Gruppe: Privat", (IEnumerable<string>)page.Toolbar.Filter!.ItemsSource!);
        page.Toolbar.FilterIndex = 3;
        Settle(window);
        Assert.Equal(["Website"], page.Table.Items.OfType<RepositoryRecord>().Select(record => record.Name));
        page.Toolbar.FilterIndex = 0;
        page.Toolbar.SortIndex = 2;
        Settle(window);
        Assert.Equal(["Privat", "Ohne Gruppe"], page.Table.Items.OfType<TableGroup>().Select(group => group.Title));
        page.Toolbar.SortIndex = 0;
        Settle(window);

        // a repository of another computer: "Hier klonen" instead of "Öffnen"
        page.Table.SelectedItem = page.Table.Items.OfType<RepositoryRecord>().First(record => record.Id == away.Id);
        Settle(window);
        Assert.Equal("Hier klonen", ((IconLabel)page.OpenButton.Content!).Text);
        page.Table.SelectedItem = page.Table.Items.OfType<RepositoryRecord>().First(record => record.Id == local.Id);
        Settle(window);
        Assert.Equal("Öffnen", ((IconLabel)page.OpenButton.Content!).Text);

        // cloning it: the dialog knows the address and the folder; afterwards the repository is here and opens
        CloneDialog? dialog = null;
        page.DialogOpening = shown => dialog = (CloneDialog)shown;
        var cloning = page.OpenOrCloneAsync(away);
        Settle(window);
        Assert.NotNull(dialog);
        Assert.Equal(TestRepo.FileUrl(bare), dialog.UrlBox.Text);
        Assert.Equal(Path.Combine(repo.Base, "clones", "origin"), dialog.TargetBox.Text);
        Assert.True(Wait(window, dialog.CloneAsync()));
        Wait(window, cloning);
        var cloned = Path.Combine(repo.Base, "clones", "origin");
        Assert.True(File.Exists(Path.Combine(cloned, "a.txt")));
        Assert.Contains(RepositoryService.List(), record => RepositoryService.LocalPath(record) is { } path && SamePath(path, cloned));
        Assert.Contains(window.OpenRepositories, root => SamePath(root, cloned));
        Assert.IsType<RepositoryView>(window.CurrentPage);
        window.Close();
    }

    [AvaloniaFact]
    public void The_clone_dialog_shows_errors_at_their_field_and_refuses_under_the_network_policy()
    {
        var bare = "";
        using var repo = Repo(r =>
        {
            r.Commit("Erste Version", ("a.txt", "a\n"));
            bare = r.AddOrigin();
            r.Git("push", "-u", "origin", "main");
        });
        var window = Open();
        var dialog = new CloneDialog(TestRepo.FileUrl(bare), repo.Root); // the target is not empty
        dialog.Show();
        Settle(dialog);
        Assert.False(Wait(window, dialog.CloneAsync()));
        Assert.NotNull(FieldError(dialog, "targetFolder"));
        Assert.False(dialog.IsCloning);
        Assert.True(dialog.CloneButton.IsEnabled);

        dialog.UrlBox.Text = "kein url";
        dialog.TargetBox.Text = Path.Combine(repo.Base, "neu");
        Assert.False(Wait(window, dialog.CloneAsync()));
        Assert.NotNull(FieldError(dialog, "url"));

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableNetwork");
        dialog.UrlBox.Text = TestRepo.FileUrl(bare);
        Assert.False(Wait(window, dialog.CloneAsync()));
        Assert.Contains("DisableNetwork", dialog.Message.Text ?? FieldError(dialog, "url") ?? "");
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        dialog.Close();

        // the folder follows the address until the person types one
        var fresh = new CloneDialog();
        fresh.UrlBox.Text = "https://github.com/anna/matcloud.git";
        Assert.Equal(Path.Combine(RepositoryService.CloneFolder(), "matcloud"), fresh.TargetBox.Text);
        fresh.TargetBox.Text = Path.Combine(repo.Base, "eigener-ordner");
        fresh.UrlBox.Text = "git@github.com:anna/notizen.git";
        Assert.Equal(Path.Combine(repo.Base, "eigener-ordner"), fresh.TargetBox.Text);
        Assert.Equal("notizen", CloneDialog.NameFromUrl("git@github.com:anna/notizen.git"));
        Assert.Equal("repo", CloneDialog.NameFromUrl("https://example.com/team/repo/"));

        // the repositories of an account: listed (here from the test), a pick fills the address
        AccountService.Create(new AccountInput { Name = "GitHub", Kind = HostingKind.GitHub, UserName = "anna", Token = "t" });
        var fromAccount = new CloneDialog
        {
            LoadRepositories = (_, search, _) => Task.FromResult<IReadOnlyList<RemoteRepository>>(
            [
                new RemoteRepository("anna/matcloud", "", "https://github.com/anna/matcloud.git", "git@github.com:anna/matcloud.git", "", false, null),
                new RemoteRepository($"anna/{search ?? "notizen"}", "", "https://github.com/anna/notizen.git", "", "", true, null),
            ]),
        };
        fromAccount.Show();
        fromAccount.Source.SelectedIndex = 1;
        Settle(fromAccount);
        Assert.Equal(2, fromAccount.Repositories.ItemCount);
        fromAccount.Repositories.SelectedIndex = 1;
        Assert.Equal("https://github.com/anna/notizen.git", fromAccount.UrlBox.Text);
        fromAccount.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void The_repository_form_shows_errors_at_their_field_and_tab_and_applies_the_profile()
    {
        using var repo = Repo(r => r.Commit("Erste Version", ("a.txt", "a\n")));
        var record = Wait(RepositoryService.AddExistingAsync(repo.Root));
        var profile = ProfileService.Create(new ProfileInput { DisplayName = "Arbeit", UserName = "Anna Arbeit", Email = "anna@firma.example" });
        var window = Open();
        var page = window.RepositoriesPage;
        page.ShowEdit(record);
        Settle(window);
        var form = page.Form;
        Assert.True(page.IsFormShown);
        Assert.Equal(["Allgemein", "Remote", "Profil"], form.Tabs.Items.OfType<TabItem>().Select(tab => tab.Header as string));
        Assert.True(form.OpenButton.IsVisible && form.DeleteButton.IsVisible);

        // an empty name: the error stands at the name
        form.NameBox.Text = "";
        Assert.Null(Wait(window, form.SaveAsync()));
        Assert.Equal(0, form.Tabs.SelectedIndex);
        Assert.NotNull(FieldError(form, nameof(RepositoryInput.Name)));

        // a password in the remote address: the tab Remote shows with the error
        form.NameBox.Text = "Mein Repo";
        form.RemoteBox.Text = "https://anna:geheim@example.com/team/repo.git";
        Assert.Null(Wait(window, form.SaveAsync()));
        Assert.Equal(1, form.Tabs.SelectedIndex);
        Assert.NotNull(FieldError(form, nameof(RepositoryInput.RemoteUrl)));

        // a folder that is no repository
        form.RemoteBox.Text = "";
        var plain = Directory.CreateDirectory(Path.Combine(repo.Base, "kein-repo")).FullName;
        form.FolderBox.Text = plain;
        Assert.Null(Wait(window, form.SaveAsync()));
        Assert.Equal(0, form.Tabs.SelectedIndex);
        Assert.NotNull(FieldError(form, nameof(RepositoryInput.LocalPath)));

        // saved: group typed, a colour, favourite, the profile
        form.FolderBox.Text = repo.Root;
        form.GroupBox.Text = "Arbeit";
        form.Color = "3";
        form.FavoriteBox.IsChecked = true;
        form.ProfileChoice.SelectedIndex = 1;
        var saved = Wait(window, form.SaveAsync());
        Assert.NotNull(saved);
        Assert.Equal(("Mein Repo", "Arbeit", "3", true, profile.Id), (saved.Name, saved.Group, saved.Color, saved.IsFavorite, saved.ProfileId));

        // "Profil jetzt anwenden" writes the identity into the repository's own config
        Wait(window, form.ApplyProfileAsync());
        Assert.Contains("Arbeit", form.Message.Text);
        Assert.Equal<(string?, string?)>(("Anna Arbeit", "anna@firma.example"), Wait(GitService.IdentityAsync(repo.Root)));

        // a new one: the empty form, no delete
        page.ShowNew();
        Settle(window);
        Assert.False(form.DeleteButton.IsVisible || form.OpenButton.IsVisible);
        Assert.Equal("", form.NameBox.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void The_profile_form_hides_the_key_without_a_signing_format_and_takes_the_global_config()
    {
        using var repo = Repo();
        var window = Open();
        window.ShowProfiles();
        var page = window.ProfilesPage;
        page.ShowNew();
        Settle(window);
        var form = page.Form;
        Assert.Equal(["Allgemein", "Signieren"], form.Tabs.Items.OfType<TabItem>().Select(tab => tab.Header as string));
        Assert.False(form.SigningKeyField.IsVisible);
        form.FormatChoice.SelectedIndex = (int)SigningFormat.Ssh;
        Assert.True(form.SigningKeyField.IsVisible);
        Assert.Contains("SSH", form.SigningKeyField.Hint);
        form.FormatChoice.SelectedIndex = (int)SigningFormat.None;
        Assert.False(form.SigningKeyField.IsVisible);

        // "Aus globaler Git-Konfiguration übernehmen" (TestRepo's isolated global config)
        Wait(window, form.FillFromGlobalAsync());
        Assert.Equal(TestRepo.AuthorName, form.UserNameBox.Text);
        Assert.Equal(TestRepo.AuthorEmail, form.EmailBox.Text);
        Assert.True(form.DefaultBox.IsChecked); // the first profile becomes the default

        // an invalid e-mail stands at its field
        form.EmailBox.Text = "keine-mail";
        Assert.Null(form.Save());
        Settle(window);
        Assert.NotNull(FieldError(form, nameof(ProfileInput.Email)));
        form.EmailBox.Text = TestRepo.AuthorEmail;
        form.DisplayNameBox.Text = "Privat";
        var saved = form.Save();
        Assert.NotNull(saved);
        Assert.True(saved.IsDefault);

        page.ShowList();
        Settle(window);
        Assert.Contains("Standard", TextsOf(page));
        Assert.Contains("1 Profil", TextsOf(page));
        window.Close();
    }

    [AvaloniaFact]
    public void The_account_form_hides_fields_per_kind_says_where_the_token_comes_from_and_keeps_it_out_of_the_record()
    {
        using var data = new TestData();
        var window = Open();
        window.ShowAccounts();
        var page = window.AccountsPage;
        page.ShowNew();
        Settle(window);
        var form = page.Form;
        Assert.Equal(["Allgemein", "Zugang"], form.Tabs.Items.OfType<TabItem>().Select(tab => tab.Header as string));

        // GitHub: no address; the token comes from Developer settings › Fine-grained tokens
        Assert.False(form.BaseUrlField.IsVisible);
        Assert.Contains("Fine-grained tokens", form.TokenHint);
        Assert.Contains("Pull requests", form.TokenHint);

        // GitLab: gitlab.com prefilled, the name follows the kind
        form.KindChoice.SelectedIndex = (int)HostingKind.GitLab;
        Assert.True(form.BaseUrlField.IsVisible);
        Assert.Equal("https://gitlab.com", form.BaseUrlBox.Text);
        Assert.Equal("GitLab", form.NameBox.Text);
        Assert.Contains("read_repository", form.TokenHint);
        Assert.Contains("write_repository", form.TokenHint);

        // Gitea: an address of its own is needed
        form.KindChoice.SelectedIndex = (int)HostingKind.Gitea;
        Assert.Equal("", form.BaseUrlBox.Text);
        Assert.Contains("Einstellungen › Anwendungen › Zugriffstoken", form.TokenHint);
        Assert.Null(form.Save());
        Settle(window);
        Assert.NotNull(FieldError(form, nameof(AccountInput.BaseUrl)));

        form.BaseUrlBox.Text = "https://git.example.com";
        form.UserNameBox.Text = "anna";
        form.TokenBox.Text = "geheimes-token";
        var account = form.Save();
        Assert.NotNull(account);
        Assert.True(AccountService.HasToken(account));
        Assert.Equal("geheimes-token", AccountService.Token(account));
        Assert.DoesNotContain("geheimes-token", System.Text.Json.JsonSerializer.Serialize(AccountService.Get(account.Id)));

        // edited again: the token stays when the box stays empty; it can be removed
        page.ShowEdit(AccountService.Get(account.Id)!);
        Settle(window);
        Assert.Equal("Token auf diesem Computer gespeichert", form.TokenState);
        Assert.True(form.ForgetTokenBox.IsVisible);
        Assert.NotNull(form.Save());
        Assert.True(AccountService.HasToken(account));
        form.ForgetTokenBox.IsChecked = true;
        Assert.NotNull(form.Save());
        Assert.False(AccountService.HasToken(account));

        // the list says which tokens are missing here
        page.ShowList();
        Settle(window);
        Assert.Contains("Fehlt auf diesem Computer", TextsOf(page));
        Assert.False(page.TestButton.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void A_token_removed_through_Verbindung_testen_leaves_the_token_box_open_for_a_new_one()
    {
        using var data = new TestData();
        var account = AccountService.Create(new AccountInput { Name = "Gitea", Kind = HostingKind.Gitea, BaseUrl = "https://git.example.com", UserName = "anna", Token = "altes-token" });
        var window = Open();
        window.ShowAccounts();
        var page = window.AccountsPage;
        page.ShowEdit(account);
        Settle(window);
        var form = page.Form;

        form.ForgetTokenBox.IsChecked = true;
        Assert.False(form.TokenBox.IsEnabled);
        Wait(window, form.TestAsync()); // saves (the token goes), then the test fails for want of a token
        Assert.False(AccountService.HasToken(account));
        Assert.False(form.ForgetTokenBox.IsVisible);
        Assert.False(form.ForgetTokenBox.IsChecked);
        Assert.True(form.TokenBox.IsEnabled);

        form.TokenBox.Text = "neues-token";
        Assert.NotNull(form.Save());
        Assert.Equal("neues-token", AccountService.Token(account));
        window.Close();
    }

    [AvaloniaFact]
    public void A_renamed_repository_renames_the_title_bar_of_the_open_one()
    {
        using var repo = Repo(r => r.Commit("Erster", ("a.txt", "a\n")));
        var record = Wait(RepositoryService.AddExistingAsync(repo.Root));
        var window = Open();
        var view = window.OpenRepository(record)!;
        Settle(window);
        Assert.Equal("repo", window.RepositoryHeader.Name);

        var input = RepositoryService.ToInput(record) with { Name = "Atlas", DefaultBranch = "develop" };
        Wait(window, RepositoryService.UpdateAsync(record.Id, input));
        WaitUntil(window, () => window.RepositoryHeader.Name == "Atlas");
        Assert.Equal("Atlas", view.Title);
        Assert.Equal("develop", view.Record!.DefaultBranch);
        window.Close();
    }

    [Fact]
    public void Alle_abrufen_says_what_the_round_did()
    {
        Assert.Equal("Kein offenes Repository zum Abrufen – öffne eins in ThixGit.", Tray.TrayIcon.FetchAllText(new AutoFetchRound(0, 0, 0, 0)));
        Assert.StartsWith("Es wird gerade schon abgerufen", Tray.TrayIcon.FetchAllText(new AutoFetchRound(3, 0, 0, 0) { AlreadyRunning = true }));
        Assert.StartsWith("Das Netzwerk ist per Richtlinie", Tray.TrayIcon.FetchAllText(new AutoFetchRound(3, 0, 0, 0) { NetworkDisabled = true }));
        Assert.Equal("2 Repositories abgerufen.", Tray.TrayIcon.FetchAllText(new AutoFetchRound(2, 2, 0, 0)));
        Assert.Equal("1 Repository abgerufen, 1 Repository fehlgeschlagen (Details im Protokoll), 1 Repository übersprungen (kein Remote, oder gerade ein Vorgang).",
            Tray.TrayIcon.FetchAllText(new AutoFetchRound(3, 1, 1, 1)));
        Assert.Equal("2 Repositories fehlgeschlagen (Details im Protokoll).", Tray.TrayIcon.FetchAllText(new AutoFetchRound(2, 0, 2, 0)));
    }

    [AvaloniaFact]
    public void The_settings_tabs_Git_and_Darstellung_apply_at_once_and_refuse_wrong_values_at_their_field()
    {
        using var data = new TestData();
        var window = Open();
        window.ShowSettings(SettingsPage.GitTab);
        Settle(window);
        var page = window.SettingsPage;
        Assert.StartsWith("Git ", page.GitVersionText.Text);
        Assert.Contains(GitService.Installation!.Path, page.GitPathText.Text);

        page.AutoFetchChoice.SelectedIndex = SettingsPage.AutoFetchChoices.ToList().IndexOf(30);
        page.PullModeChoice.SelectedIndex = (int)PullMode.Rebase;
        page.PruneSwitch.IsChecked = false;
        Settle(window);
        var settings = SettingsService.Get();
        Assert.Equal((30, PullMode.Rebase, false), (settings.AutoFetchMinutes, settings.PullMode, settings.PruneOnFetch));
        Assert.Equal(["Aus", "Alle 5 Minuten", "Alle 10 Minuten", "Alle 15 Minuten", "Alle 30 Minuten", "Jede Stunde"], (IEnumerable<string>)page.AutoFetchChoice.ItemsSource!);

        // the first branch of new repositories: checked like git does, the error at its field
        page.DefaultBranchBox.Text = "kein gültiger";
        PressEnter(page.DefaultBranchBox);
        Settle(window);
        Assert.NotNull(FieldError(page, nameof(AppSettings.DefaultBranchName)));
        Assert.Equal("main", SettingsService.Get().DefaultBranchName);
        page.DefaultBranchBox.Text = "trunk";
        PressEnter(page.DefaultBranchBox);
        Settle(window);
        Assert.Equal("trunk", SettingsService.Get().DefaultBranchName);

        // the clone folder must be a full path
        window.ShowSettings(SettingsPage.GeneralTab);
        Settle(window);
        page.CloneFolderBox.Text = "relativ/ordner";
        PressEnter(page.CloneFolderBox);
        Settle(window);
        Assert.NotNull(FieldError(page, nameof(AppSettings.CloneFolder)));

        // Darstellung: dates absolute reach the graph at once; the graph's and the diff's defaults
        window.ShowSettings(SettingsPage.AppearanceTab);
        Settle(window);
        page.DatesChoice.SelectedIndex = 1;
        page.ShowTagsSwitch.IsChecked = false;
        page.DiffLayoutChoice.SelectedIndex = 1;
        page.ContextLinesBox.Value = 7;
        page.IgnoreWhitespaceSwitch.IsChecked = true;
        page.TabWidthBox.Value = 8;
        Settle(window);
        settings = SettingsService.Get();
        Assert.True(settings.UseAbsoluteDates && CommitGraphView.UseAbsoluteDates);
        Assert.Equal((false, true, 7, true, 8), (settings.GraphShowTags, settings.DiffSideBySide, settings.DiffContextLines, settings.DiffIgnoreWhitespace, settings.DiffTabWidth));
        page.DatesChoice.SelectedIndex = 0;
        Settle(window);
        Assert.False(CommitGraphView.UseAbsoluteDates);

        // the business layer refuses values the controls would not offer
        Assert.Equal(nameof(AppSettings.DiffTabWidth), Assert.Throws<BusinessException>(() => SettingsService.Update(s => s with { DiffTabWidth = 0 })).Field);
        Assert.Equal(nameof(AppSettings.DiffContextLines), Assert.Throws<BusinessException>(() => SettingsService.Update(s => s with { DiffContextLines = 51 })).Field);
        foreach (var bad in new[] { "", "a b", "-x", "a..b", "a/", "x.lock", "a~b", ".hidden", "a//b" })
        {
            Assert.False(SettingsService.IsPlausibleBranchName(bad), bad);
        }

        Assert.True(SettingsService.IsPlausibleBranchName("feature/login-2"));

        // locked by the administrator: off
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        SettingsService.Remember(s => s with { WindowWidth = 1282 });
        Settle(window);
        Assert.False(page.AutoFetchChoice.IsEnabled || page.DatesChoice.IsEnabled || page.DefaultBranchBox.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_git_the_page_Git_einrichten_stands_instead_of_everything_until_git_is_found()
    {
        using var data = new TestData();
        var window = Open();
        window.ApplyGitInstallation(null);
        Settle(window);
        Assert.True(window.IsGitMissing);
        Assert.Same(window.GitSetupPage, window.CurrentPage);
        Assert.False(window.ProfilesNavItem.IsEnabled || window.AccountsNavItem.IsEnabled);
        Assert.Contains("Git einrichten", TextsOf(window.GitSetupPage));
        Assert.True(window.GitSetupPage.InstallButton is { IsVisible: true, IsEnabled: true });
        Assert.Contains(TextsOf(window.GitSetupPage), text => text.Contains(OperatingSystem.IsWindows() ? "MinGit" : OperatingSystem.IsMacOS() ? "Xcode" : GitService.LinuxInstallCommand!));
        window.ShowProfiles();
        Assert.Same(window.GitSetupPage, window.CurrentPage);
        window.ShowSettings(SettingsPage.GitTab);
        Settle(window);
        Assert.IsType<SettingsPage>(window.CurrentPage);
        window.ShowRepositories();
        Assert.Same(window.GitSetupPage, window.CurrentPage);

        // "Erneut suchen" finds the git of this machine: everything is back
        Wait(window, window.GitSetupPage.SearchAsync());
        Assert.False(window.IsGitMissing);
        Assert.Same(window.RepositoriesPage, window.CurrentPage);
        Assert.True(window.ProfilesNavItem.IsEnabled && window.AccountsNavItem.IsEnabled);

        // the network policy turns the installation off
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableNetwork");
        window.GitSetupPage.Refresh();
        Assert.False(window.GitSetupPage.InstallButton.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void On_a_Linux_with_an_unknown_package_manager_the_page_says_what_to_do_and_offers_no_button()
    {
        if (!OperatingSystem.IsLinux())
        {
            return; // Windows and macOS always have a way
        }

        using var data = new TestData();
        LinuxPackages.ReleaseForTests = "ID=nixos";
        try
        {
            var window = Open();
            window.ApplyGitInstallation(null);
            Settle(window);
            Assert.False(window.GitSetupPage.InstallButton.IsVisible);
            Assert.Contains(TextsOf(window.GitSetupPage), text => text.Contains("Paketverwaltung"));
            window.Close();
        }
        finally
        {
            LinuxPackages.ReleaseForTests = null;
        }
    }

    [AvaloniaFact]
    public void The_init_dialog_creates_a_repository_with_gitignore_and_readme_and_checks_its_fields()
    {
        using var repo = Repo();
        var window = Open();
        var dialog = new InitDialog(repo.Base);
        dialog.Show();
        Settle(dialog);
        Assert.Equal("main", dialog.BranchBox.Text);

        // a folder that is there and not empty, an invalid branch: at their fields
        dialog.NameBox.Text = "repo";
        Assert.False(Wait(window, dialog.CreateAsync()));
        Assert.NotNull(FieldError(dialog, "Name"));
        dialog.NameBox.Text = "neu";
        dialog.BranchBox.Text = "a b";
        Assert.False(Wait(window, dialog.CreateAsync()));
        Assert.NotNull(FieldError(dialog, "InitialBranch"));

        dialog.BranchBox.Text = "trunk";
        dialog.GitIgnoreChoice.SelectedIndex = RepositoryTemplates.GitIgnores.ToList().FindIndex(template => template.Id == "node");
        dialog.ReadmeBox.IsChecked = true;
        Assert.True(Wait(window, dialog.CreateAsync()));
        var record = Assert.IsType<RepositoryRecord>(dialog.Result);
        var root = RepositoryService.LocalPath(record)!;
        Assert.Equal("neu", record.Name);
        Assert.Contains("node_modules/", File.ReadAllText(Path.Combine(root, ".gitignore")));
        Assert.Equal("# neu\n", File.ReadAllText(Path.Combine(root, "README.md")));
        var status = Wait(GitService.StatusAsync(root));
        Assert.Equal("trunk", status.Branch);
        Assert.Null(status.HeadSha);
        Assert.Equal(2, status.Unstaged.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void The_credential_dialog_asks_the_user_name_or_the_secret_and_remembers_an_account()
    {
        using var data = new TestData();

        // a user name: a plain text box, nothing to remember
        var name = new CredentialDialog(new CredentialPrompt("Username for 'https://git.example.com': ", "git.example.com", false, false));
        name.Show();
        Settle(name);
        Assert.Equal('\0', name.AnswerBox.PasswordChar);
        Assert.False(name.CanRemember || name.RememberBox.IsVisible);
        name.Answer();
        Assert.NotNull(FieldError(name, "Answer"));
        name.AnswerBox.Text = "anna";
        name.Answer();
        Assert.Equal("anna", name.Result);

        // a password of an https host with its user: hidden, and "Als Konto merken" creates the account with the token here
        var secret = new CredentialDialog(new CredentialPrompt("Password for 'https://anna@git.example.com': ", "git.example.com", true, false));
        secret.Show();
        Settle(secret);
        Assert.NotEqual('\0', secret.AnswerBox.PasswordChar);
        Assert.True(secret.CanRemember && secret.RememberBox.IsVisible);
        secret.AnswerBox.Text = "token-123";
        secret.RememberBox.IsChecked = true;
        secret.Answer();
        Assert.Equal("token-123", secret.Result);
        var account = Assert.IsType<HostingAccount>(secret.RememberedAccount);
        Assert.Equal((HostingKind.Gitea, "https://git.example.com", "anna"), (account.Kind, account.BaseUrl, account.UserName));
        Assert.Equal("token-123", AccountService.Token(account));

        // now the account answers git itself (git's credential helper request for that host)
        Assert.Equal(("anna", "token-123"), CredentialService.AnswerCredential(new CredentialRequest("https", "git.example.com", null, "anna")));

        // an ssh passphrase: hidden, nothing to remember
        var passphrase = new CredentialDialog(new CredentialPrompt("Enter passphrase for key '/home/anna/.ssh/id_ed25519': ", null, true, true));
        Assert.False(passphrase.CanRemember);
        Assert.NotEqual('\0', passphrase.AnswerBox.PasswordChar);
    }

    [AvaloniaFact]
    public void The_tray_menu_offers_the_recent_repositories_fetching_all_and_pausing_the_auto_fetch()
    {
        using var repo = Repo(r =>
        {
            r.Commit("Erste Version", ("a.txt", "a\n"));
            r.AddOrigin();
            r.Git("push", "-u", "origin", "main");
        });
        var record = Wait(RepositoryService.AddExistingAsync(repo.Root));
        RepositoryService.MarkOpened(record.Id);
        using var tray = new Tray.TrayIcon(App.Instance);
        var texts = tray.Menu.Build().Where(entry => entry.Role == MatTrayRole.Own).Select(entry => entry.Text).ToList();
        Assert.Equal(["repo", "Alle abrufen", "Auto-Fetch pausieren"], texts);
        Assert.Equal([record.Id], Tray.TrayIcon.RecentRepositories().Select(each => each.Id));

        AutoFetchService.IsPaused = false;
        tray.ToggleAutoFetch();
        Assert.True(AutoFetchService.IsPaused);
        Assert.Contains("Auto-Fetch fortsetzen", tray.Menu.Build().Select(entry => entry.Text));
        tray.ToggleAutoFetch();
        Assert.False(AutoFetchService.IsPaused);

        // "Alle abrufen": one round now, also while paused; the pause stays as it was
        AutoFetchService.Watch(repo.Root);
        try
        {
            AutoFetchService.IsPaused = true;
            var fetching = tray.FetchAllAsync();
            WaitTask(fetching);
            Assert.False(tray.IsFetching);
            Assert.True(AutoFetchService.IsPaused);
        }
        finally
        {
            AutoFetchService.IsPaused = false;
            AutoFetchService.Unwatch(repo.Root);
        }

        // the network policy turns "Alle abrufen" off
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableNetwork");
        tray.SetUpdateAvailable(false);
        Assert.False(tray.Menu.Build().First(entry => entry.Text == "Alle abrufen").IsEnabled);
    }

    [AvaloniaFact]
    public void Every_page_and_dialog_renders_in_light_and_dark_and_two_of_each_work_side_by_side()
    {
        using var repo = Repo(r => r.Commit("Erste Version", ("a.txt", "a\n")));
        var record = Wait(RepositoryService.AddExistingAsync(repo.Root));
        var profile = ProfileService.Create(new ProfileInput { DisplayName = "Privat", UserName = "Anna", Email = "anna@example.com" });
        var account = AccountService.Create(new AccountInput { Name = "GitHub", Kind = HostingKind.GitHub, UserName = "anna" });

        // two of every page in one window, each with its own state
        var left = new RepositoriesPage();
        var right = new RepositoriesPage();
        var host = new Window { Width = 1600, Height = 800, Content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { left, right } } };
        Grid.SetColumn(right, 1);
        host.Show();
        Settle(host);
        right.ShowEdit(record);
        left.Toolbar.Search.Text = "nichts";
        Settle(host);
        Assert.Empty(left.Table.Items);
        Assert.Single(right.Table.Items);
        Assert.Equal("repo", right.Form.NameBox.Text);
        Assert.False(left.IsFormShown);
        host.Content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            Children = { new ProfilesPage(), new AccountsPage() },
        };
        Settle(host);
        host.Close();

        var window = Open();
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            window.OpenRepository(record);
            foreach (var (name, show) in new (string, Action)[]
                     {
                         ("repositories", window.ShowRepositories),
                         ("repository-form", () => window.RepositoriesPage.ShowEdit(record)),
                         ("profiles", window.ShowProfiles),
                         ("profile-form", () => window.ProfilesPage.ShowEdit(profile)),
                         ("accounts", window.ShowAccounts),
                         ("account-form", () => window.AccountsPage.ShowEdit(account)),
                         ("settings-git", () => window.ShowSettings(SettingsPage.GitTab)),
                         ("settings-appearance", () => window.ShowSettings(SettingsPage.AppearanceTab)),
                     })
            {
                show();
                Settle(window);
                Save(window, $"pages-{name}-{theme}");
            }

            window.RepositoriesPage.ShowList();
            window.ProfilesPage.ShowList();
            window.AccountsPage.ShowList();
            window.ApplyGitInstallation(null);
            Settle(window);
            Save(window, $"pages-git-setup-{theme}");
            window.ApplyGitInstallation(GitService.Installation);
            window.CloseRepository(repo.Root);

            foreach (var (name, dialog) in new (string, Window)[]
                     {
                         ("clone", new CloneDialog("https://github.com/anna/matcloud.git")),
                         ("init", new InitDialog(repo.Base)),
                         ("credential", new CredentialDialog(new CredentialPrompt("Password for 'https://anna@github.com': ", "github.com", true, false))),
                     })
            {
                dialog.Show();
                Settle(dialog);
                Save(dialog, $"dialog-{name}-{theme}");
                dialog.Close();
            }
        }

        Application.Current!.RequestedThemeVariant = null;
        window.Close();
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// A TestRepo made off the UI thread: its helpers block on git (GetResult), which would wait for the UI thread forever inside an Avalonia
    /// test (the continuations of the business layer come back to it).
    /// </summary>
    private static TestRepo Repo(Action<TestRepo>? setup = null)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            var repo = new TestRepo();
            setup?.Invoke(repo);
            return repo;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    /// <summary>A folder as git writes it (macOS: /var/folders/… → /private/var/folders/…), case ignored.</summary>
    private static string Normalize(string path) => ThixGit.Core.Infrastructure.GitParsers.NormalizePath(path).ToLowerInvariant();

    private static bool SamePath(string a, string b) => Normalize(a) == Normalize(b);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PressEnter(TextBox box) => box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = box });

    private static List<string> TextsOf(Visual root) =>
        new[] { root }.Concat(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root)).OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.Text is { Length: > 0 })
            .Select(text => text.Text!)
            .ToList();

    private static string? FieldError(Control root, string field) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<MatFormField>()
            .First(candidate => string.Equals(FormErrors.GetField(candidate), field, StringComparison.OrdinalIgnoreCase)).Error;

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static MainWindow Open(double width = 1280, double height = 840)
    {
        SettingsService.Remember(settings => settings with { WindowWidth = width, WindowHeight = height });
        var window = new MainWindow { Width = width, Height = height };
        window.ShowFromTray();
        window.Width = width;
        window.Height = height;
        Settle(window);
        return window;
    }

    /// <summary>A task of the business layer (git runs in the background), waited for while the dispatcher runs.</summary>
    private static T Wait<T>(Task<T> task)
    {
        WaitTask(task);
        return task.Result;
    }

    private static void WaitTask(Task task)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && watch.Elapsed < TimeSpan.FromMinutes(1))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        task.GetAwaiter().GetResult();
    }

    private static void Wait(Window window, Task task)
    {
        WaitTask(task);
        Settle(window);
    }

    private static T Wait<T>(Window window, Task<T> task)
    {
        var result = Wait(task);
        Settle(window);
        return result;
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

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }
}
