using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Pages;

namespace ThixGit.Tests;

/// <summary>
/// The Projektordner in the window, driven like a person would against real git in temp folders: the tabs Repositories | Projektordner, a
/// folder created and scanned through its page (with progress and the result), the checks of the form at their fields, the excludes, depth and
/// switches, a folder from another computer that asks for this computer's folder, removing a folder with or without its repositories,
/// "Nicht mehr aufnehmen" and "Wieder aufnehmen", what a scan in the background found but did not take in, the repository list's filter, sort
/// and folder column, the title bar's picker grouped by Projektordner, the notifications and that start-up never scans in a test host.
/// </summary>
public sealed class FolderUiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXGIT_SCREENSHOTS");

    [AvaloniaFact]
    public void A_Projektordner_is_added_on_its_tab_scanned_with_progress_and_shows_its_repositories()
    {
        string projects = "";
        using var repo = Repo(r =>
        {
            projects = Projects(r, "atlas", Path.Combine("team", "begruesser"));
        });
        var window = Open();
        var page = window.RepositoriesPage;

        // the page has two tabs: the repositories and the Projektordner (the words under the title follow the tab)
        Assert.Equal(["Repositories", "Projektordner"], page.Tabs.Items.OfType<TabItem>().Select(tab => (string)tab.Header!));
        Assert.Same(page.RepositoriesTab, page.Tabs.SelectedItem);
        page.Tabs.SelectedItem = page.FoldersTab;
        Settle(window);
        Assert.Contains("ThixGit findet sie dort selbst", page.IntroText);
        Assert.Empty(page.Folders.Table.Items);
        Assert.Contains("Noch keine Projektordner", page.Folders.Table.EmptyText);
        Assert.False(page.Folders.ScanButton.IsEnabled);
        Assert.Equal(["Projektordner hinzufügen …", "Jetzt durchsuchen", "Bearbeiten", "Entfernen"], ActionTexts(page.Folders.NewButton));

        // "Projektordner hinzufügen …": the page of a new one – no tab Repositories yet; the picked folder gives name and group
        Click(page.Folders.NewButton);
        Settle(window);
        Assert.True(page.IsFolderFormShown);
        var form = page.FolderForm;
        Assert.Equal(["Allgemein", "Durchsuchen", "Repositories"], form.Tabs.Items.OfType<TabItem>().Select(tab => (string)tab.Header!));
        Assert.False(form.RepositoriesTab.IsVisible);
        Assert.False(form.DeleteButton.IsVisible);
        Assert.Equal(RepositoryFolder.DefaultExcludes, form.Excludes);
        Assert.Equal(RepositoryFolder.DefaultScanDepth - 1, form.DepthChoice.SelectedIndex);
        Assert.True(form.AutoAddBox.IsChecked);
        Assert.False(form.RemoveMissingBox.IsChecked);
        form.PickFolder = _ => Task.FromResult<string?>(projects);
        Click(form.PickFolderButton);
        Settle(window);
        Assert.Equal(projects, form.FolderBox.Text);
        Assert.Equal("projects", form.NameBox.Text);
        Assert.Equal("projects", form.GroupBox.Text);

        // Speichern: the folder is created, the page stays on its tab Repositories and scans at once – with progress, then the result
        Click(form.SaveButton);
        WaitUntil(window, () => form.Result is not null && !form.ScanLine.IsRunning);
        Assert.True(page.IsFolderFormShown);
        Assert.Same(form.RepositoriesTab, form.Tabs.SelectedItem);
        Assert.True(form.RepositoriesTab.IsVisible);
        Assert.True(form.ScanLine.Reports > 0);
        Assert.False(form.ScanLine.IsVisible);
        Assert.Equal(2, form.Result!.Added.Count);
        Assert.Contains("2 aufgenommen", form.LastScanText);
        Assert.Equal([("Repositories", "atlas", "vorhanden"), ("Repositories", "begruesser", "vorhanden")], form.Rows);
        var folder = RepositoryFolderService.List().Single();
        Assert.Equal(("projects", "projects"), (folder.Name, folder.Group));
        Assert.All(RepositoryService.List(), record => Assert.Equal(folder.Id, record.FolderId));
        Assert.Contains("ist angelegt", form.Message.Text);
        Save(window, "folder-repositories-light");

        // Zurück: the list of Projektordner with the folder, its count, the last scan and "Automatisch"
        Click(Buttons(form).Single(button => ButtonText(button) == "Zurück"));
        Settle(window);
        Assert.False(page.IsFolderFormShown);
        Assert.Same(page.FoldersTab, page.Tabs.SelectedItem);
        var texts = TextsOf(page.Folders.Table);
        Assert.Contains("projects", texts);
        Assert.Contains(projects, texts);
        Assert.Contains("2 Repositories", texts);
        Assert.Contains(texts, text => text.Contains("2 aufgenommen", StringComparison.Ordinal));
        Assert.Contains("Automatisch", texts);
        Assert.Equal("1 Projektordner", page.Folders.CountText);

        // "Jetzt durchsuchen" in the list: nothing new, said in the message; the toolbar searches
        Assert.True(page.Folders.ScanButton.IsEnabled);
        Wait(window, page.Folders.ScanAsync());
        Assert.Contains("Nichts Neues", page.Folders.Message.Text);
        page.Folders.Toolbar.Search.Text = "gibt es nicht";
        Settle(window);
        Assert.Empty(page.Folders.Table.Items);
        page.Folders.Toolbar.Search.Text = "proj";
        Settle(window);
        Assert.Single(page.Folders.Table.Items);

        // a double click (RowActivated's way: Bearbeiten) opens the page; changed and saved it goes back to the list
        page.Folders.Table.SelectedItem = page.Folders.Table.Items[0];
        Click(page.Folders.EditButton);
        Settle(window);
        Assert.True(page.IsFolderFormShown);
        Assert.Same(form.Tabs.Items.OfType<TabItem>().First(), form.Tabs.SelectedItem);
        form.DescriptionBox.Text = "Alles von der Arbeit";
        Click(form.SaveButton);
        Settle(window);
        Assert.False(page.IsFolderFormShown);
        Assert.Contains("ist gespeichert", page.Folders.Message.Text);
        Assert.Equal("Alles von der Arbeit", RepositoryFolderService.Get(folder.Id)!.Description);
        window.Close();
    }

    [AvaloniaFact]
    public void The_form_shows_the_errors_of_the_business_layer_at_their_fields_and_switches_to_their_tab()
    {
        string projects = "", inner = "";
        using var repo = Repo(r =>
        {
            projects = Projects(r, "atlas");
            inner = Path.Combine(projects, "inner");
            Directory.CreateDirectory(inner);
        });
        var window = Open();
        var page = window.RepositoriesPage;
        page.ShowNewFolder();
        Settle(window);
        var form = page.FolderForm;

        // no folder: at the folder's field
        Assert.Null(form.Save());
        Settle(window);
        Assert.Equal("Bitte wähle einen Ordner.", FieldError(form, nameof(RepositoryFolderInput.LocalPath)));
        Assert.False(form.Message.IsVisible);

        // a relative folder, a folder that is not there
        form.FolderBox.Text = "relativ/ordner";
        Assert.Null(form.Save());
        Settle(window);
        Assert.Contains("vollständigen Ordnerpfad", FieldError(form, nameof(RepositoryFolderInput.LocalPath)));
        form.FolderBox.Text = Path.Combine(projects, "gibt-es-nicht");
        Assert.Null(form.Save());
        Settle(window);
        Assert.Equal("Den Ordner gibt es nicht.", FieldError(form, nameof(RepositoryFolderInput.LocalPath)));

        // a name too long: at the name, the other error cleared
        form.FolderBox.Text = projects;
        form.NameBox.Text = new string('x', RepositoryFolderService.MaxNameLength + 1);
        Assert.Null(form.Save());
        Settle(window);
        Assert.Contains("zu lang", FieldError(form, nameof(RepositoryFolderInput.Name)));
        Assert.Null(FieldError(form, nameof(RepositoryFolderInput.LocalPath)));

        // an exclude with a separator: the tab Durchsuchen comes to the front, the error at the excludes
        form.NameBox.Text = "Projekte";
        form.ExcludeBox.Text = "build/out";
        Click(form.AddExcludeButton);
        Assert.Contains("build/out", form.Excludes);
        Assert.Null(form.Save());
        Settle(window);
        Assert.Equal(1, form.Tabs.SelectedIndex);
        Assert.NotNull(FieldError(form, nameof(RepositoryFolderInput.Excludes)));
        Save(window, "folder-errors-light");

        // a folder inside another Projektordner: at the folder's field, on Allgemein
        RemoveChip(form, "build/out");
        Assert.NotNull(form.Save());
        page.ShowNewFolder();
        Settle(window);
        form.FolderBox.Text = inner;
        Assert.Null(form.Save());
        Settle(window);
        Assert.Equal(0, form.Tabs.SelectedIndex);
        Assert.Contains("liegt in einem anderen Projektordner", FieldError(form, nameof(RepositoryFolderInput.LocalPath)));
        window.Close();
    }

    [AvaloniaFact]
    public void Depth_excludes_and_the_switches_are_saved_as_the_form_shows_them()
    {
        string projects = "";
        using var repo = Repo(r => projects = Projects(r, "atlas"));
        var profile = ProfileService.Create(new ProfileInput { DisplayName = "Arbeit", UserName = "Anna Berger", Email = "anna@firma.example" });
        var window = Open();
        var page = window.RepositoriesPage;
        page.ShowNewFolder();
        Settle(window);
        var form = page.FolderForm;
        form.FolderBox.Text = projects;
        form.NameBox.Text = "Arbeit";
        form.GroupBox.Text = "";
        form.ProfileChoice.SelectedIndex = 1;
        form.DepthChoice.SelectedIndex = 4; // 5 levels
        form.Tabs.SelectedIndex = 1; // the chips of the excludes are on Durchsuchen
        Settle(window);
        RemoveChip(form, "node_modules");
        form.ExcludeBox.Text = "  tmp*  ";
        Click(form.AddExcludeButton);
        form.ExcludeBox.Text = "TMP*"; // the same again (case ignored): not twice
        Click(form.AddExcludeButton);
        form.AutoAddBox.IsChecked = false;
        form.RemoveMissingBox.IsChecked = true;
        var saved = form.Save();
        Assert.NotNull(saved);
        Assert.Equal(5, saved.ScanDepth);
        Assert.DoesNotContain("node_modules", saved.Excludes);
        Assert.Equal("tmp*", saved.Excludes[^1]);
        Assert.Equal(RepositoryFolder.DefaultExcludes.Count, saved.Excludes.Count);
        Assert.Equal((false, true, "", profile.Id), (saved.AutoAdd, saved.RemoveMissing, saved.Group, saved.ProfileId));

        // "Standard" brings the defaults back; the page of the saved folder shows what was saved
        Click(form.ResetExcludesButton);
        Assert.Equal(RepositoryFolder.DefaultExcludes, form.Excludes);
        page.ShowFolderEdit(saved);
        Settle(window);
        Assert.Equal(4, form.DepthChoice.SelectedIndex);
        Assert.Contains("tmp*", form.Excludes);
        Assert.False(form.AutoAddBox.IsChecked);
        Assert.True(form.RemoveMissingBox.IsChecked);
        Assert.Equal(1, form.ProfileChoice.SelectedIndex);
        Assert.Equal(Texts.ScanDepthName(5), form.DepthChoice.SelectedItem);
        foreach (var theme in new[] { "light", "dark" })
        {
            Application.Current!.RequestedThemeVariant = theme == "dark" ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
            form.Tabs.SelectedIndex = 1;
            Settle(window);
            Save(window, $"folder-scan-{theme}");
        }

        Application.Current!.RequestedThemeVariant = null;
        window.Close();
    }

    [AvaloniaFact]
    public void A_Projektordner_of_another_computer_asks_for_this_computers_folder()
    {
        string projects = "";
        using var repo = Repo(r => projects = Projects(r, "atlas"));
        var other = Guid.NewGuid();
        var created = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = projects, Name = "Arbeit" });
        // as the sync brings it: only the other computer has a folder
        ThixGitStore.Save(created with { Paths = new Dictionary<Guid, string> { [other] = @"D:\Arbeit" } });
        var window = Open();
        var page = window.RepositoriesPage;
        page.ShowFolders();
        Settle(window);
        Assert.Contains("Nicht auf diesem Computer", TextsOf(page.Folders.Table));
        Assert.False(page.Folders.ScanButton.IsEnabled);
        page.Folders.Table.SelectedItem = page.Folders.Table.Items[0];
        Wait(window, page.Folders.ScanAsync());
        Assert.Contains("nicht eingerichtet", page.Folders.Message.Text);

        page.ShowFolderEdit(RepositoryFolderService.Get(created.Id)!);
        Settle(window);
        var form = page.FolderForm;
        Assert.True(form.HereNote.IsVisible);
        Assert.Contains("auf einem anderen Computer eingerichtet", form.HereNote.Text);
        Assert.Equal("", form.FolderBox.Text);
        Assert.False(form.ScanButton.IsEnabled);
        Assert.Contains("nicht eingerichtet", form.LastScanText);
        Save(window, "folder-other-computer-light");

        // the folder here is chosen and saved: this computer has it, the other keeps its own
        form.FolderBox.Text = projects;
        Click(form.SaveButton);
        Settle(window);
        var saved = RepositoryFolderService.Get(created.Id)!;
        Assert.True(GitParsers.SamePath(projects, saved.PathOn(SettingsService.ComputerId)!));
        Assert.Equal(@"D:\Arbeit", saved.PathOn(other));
        window.Close();
    }

    [AvaloniaFact]
    public void Removing_a_Projektordner_asks_whether_its_repositories_stay_in_the_list()
    {
        string first = "", second = "";
        using var repo = Repo(r =>
        {
            first = Projects(r, "atlas", "begruesser");
            second = Path.Combine(r.Base, "zweite");
            r.Init(Path.Combine("zweite", "dotfiles"));
        });
        var keep = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = first, Name = "Behalten" });
        var drop = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = second, Name = "Mitnehmen" });
        WaitTask(RepositoryFolderService.ScanAllAsync());
        Assert.Equal(3, RepositoryService.List().Count);
        var window = Open();
        var page = window.RepositoriesPage;
        page.ShowFolders();
        Settle(window);
        var asked = new List<(string, int)>();
        page.Folders.ConfirmRemove = (folder, members) =>
        {
            asked.Add((folder.Name, members));
            return Task.FromResult((true, false));
        };

        // the list's "Entfernen": the repositories stay, without their folder
        page.Folders.Table.SelectedItem = page.Folders.Table.Items.OfType<RepositoryFolder>().Single(folder => folder.Id == keep.Id);
        Click(page.Folders.RemoveButton);
        Settle(window);
        Assert.Equal([("Behalten", 2)], asked);
        Assert.Null(RepositoryFolderService.Get(keep.Id));
        Assert.Equal(3, RepositoryService.List().Count);
        Assert.All(RepositoryService.List().Where(record => record.Name != "dotfiles"), record => Assert.Null(record.FolderId));
        Assert.Contains("2 Repositories bleiben", page.Folders.Message.Text);

        // the page's "Entfernen" with the switch on: the repository goes with the folder (never its files)
        page.ShowFolderEdit(RepositoryFolderService.Get(drop.Id)!);
        Settle(window);
        page.FolderForm.ConfirmRemove = (_, members) => Task.FromResult((members == 1, true));
        Click(page.FolderForm.DeleteButton);
        Settle(window);
        Assert.False(page.IsFolderFormShown);
        Assert.Null(RepositoryFolderService.Get(drop.Id));
        Assert.DoesNotContain(RepositoryService.List(), record => record.Name == "dotfiles");
        Assert.True(Directory.Exists(Path.Combine(second, "dotfiles", ".git")));
        Assert.Contains("mit 1 Repository", page.Folders.Message.Text);

        window.Close();
    }

    [AvaloniaFact]
    public void A_removed_repository_of_a_Projektordner_is_not_taken_in_again_until_Wieder_aufnehmen()
    {
        string projects = "";
        using var repo = Repo(r => projects = Projects(r, "atlas", "begruesser"));
        var folder = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = projects, Name = "Projekte" });
        WaitTask(RepositoryFolderService.ScanAsync(folder.Id));
        var window = Open();
        var page = window.RepositoriesPage;
        Settle(window);
        string? question = null;
        page.ConfirmRemove = text =>
        {
            question = text;
            return Task.FromResult(true);
        };

        // Entfernen in the list says it: the Projektordner does not take it in again
        page.Table.SelectedItem = page.Table.Items.OfType<RepositoryRecord>().Single(record => record.Name == "atlas");
        Click(page.RemoveButton);
        Settle(window);
        Assert.Contains("„Projekte“ nimmt es nicht wieder auf", question);
        Assert.Contains("Nicht mehr aufnehmen", question);
        Assert.Contains("nimmt es nicht wieder auf", page.Message.Text);
        Assert.Equal(["atlas"], RepositoryFolderService.Get(folder.Id)!.Ignored);
        WaitTask(RepositoryFolderService.ScanAsync(folder.Id));
        Assert.DoesNotContain(RepositoryService.List(), record => record.Name == "atlas");

        // the folder's page lists it under "Nicht mehr aufnehmen"; "Wieder aufnehmen" brings it back at once
        page.ShowFolderEdit(RepositoryFolderService.Get(folder.Id)!, showRepositories: true);
        Settle(window);
        var form = page.FolderForm;
        Assert.Same(form.RepositoriesTab, form.Tabs.SelectedItem);
        Assert.Contains(("Nicht mehr aufnehmen", "atlas", "ausgelassen"), form.Rows);
        Wait(window, form.TakeBackAsync("atlas"));
        Assert.Contains(RepositoryService.List(), record => record.Name == "atlas");
        Assert.Empty(RepositoryFolderService.Get(folder.Id)!.Ignored);
        Assert.DoesNotContain(form.Rows, row => row.Section == "Nicht mehr aufnehmen");
        Assert.Contains("wieder in der Liste", form.Message.Text);

        // a repository added by hand: its question says nothing of a Projektordner
        string loose = "";
        WaitTask(Task.Run(() => loose = repo.Init("lose")));
        WaitTask(RepositoryService.AddExistingAsync(loose));
        Assert.DoesNotContain("Projektordner", RepositoryRemoval.Question([RepositoryService.FindByPath(loose)!]));
        window.Close();
    }

    [AvaloniaFact]
    public void What_a_scan_in_the_background_found_but_did_not_take_in_waits_on_the_folders_page()
    {
        string projects = "";
        using var repo = Repo(r => projects = Projects(r, "atlas"));
        var folder = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = projects, Name = "Kunden", AutoAdd = false });
        var found = WaitResult(RepositoryFolderService.ScanInBackgroundAsync(folder.Id, CancellationToken.None))!;
        Assert.Single(found.NotAdded);
        Assert.Empty(RepositoryService.List());

        // the notification's click: the folder's page on its tab Repositories with what waits
        var window = Open();
        window.ShowFolder(folder.Id);
        Settle(window);
        var page = window.RepositoriesPage;
        var form = page.FolderForm;
        Assert.True(page.IsFolderFormShown);
        Assert.Same(form.RepositoriesTab, form.Tabs.SelectedItem);
        Assert.Contains(("Gefunden", "atlas", "nicht aufgenommen"), form.Rows);
        Assert.Contains(TextsOf(form), text => text.Contains("automatisch aufnehmen“ ist aus", StringComparison.Ordinal));
        Assert.True(window.IsShowingFolder(folder.Id));
        Save(window, "folder-found-light");

        // "Aufnehmen" (= Jetzt durchsuchen): the person asked – it is taken in, with the folder
        var takeIn = Buttons(form).Single(button => ButtonText(button) == "Aufnehmen");
        Click(takeIn);
        WaitUntil(window, () => RepositoryService.List().Count == 1 && !form.ScanLine.IsRunning);
        Assert.Equal(folder.Id, RepositoryService.List().Single().FolderId);
        Assert.DoesNotContain(form.Rows, row => row.Section == "Gefunden");

        // the list's column shows what the last scan did
        page.ShowFolders();
        Settle(window);
        Assert.Contains("Nachfragen", TextsOf(page.Folders.Table));
        Assert.Contains(TextsOf(page.Folders.Table), text => text.Contains("1 aufgenommen", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public void The_repository_list_filters_and_sorts_by_Projektordner_and_names_the_folder()
    {
        string projects = "", loose = "";
        using var repo = Repo(r =>
        {
            projects = Projects(r, "atlas", "begruesser");
            loose = r.Init("lose");
        });
        var folder = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = projects, Name = "Source", Group = "" });
        WaitTask(RepositoryFolderService.ScanAsync(folder.Id));
        WaitTask(RepositoryService.AddExistingAsync(loose));
        var window = Open();
        var page = window.RepositoriesPage;
        Settle(window);
        Assert.Equal(["Alle", "Favoriten", "Auf diesem Computer", "Projektordner: Source", RepositoriesPage.WithoutFolderFilter], page.FilterLabels);

        // the folder column names the Projektordner under the folder
        Assert.Contains("Source", TextsOf(page.Table));

        // the notification's click: the list filtered to the folder
        window.ShowFolderRepositories(folder.Id);
        Settle(window);
        Assert.Same(page.RepositoriesTab, page.Tabs.SelectedItem);
        Assert.Equal("Projektordner: Source", page.Toolbar.Filter!.SelectedItem);
        Assert.Equal(["atlas", "begruesser"], page.Table.Items.OfType<RepositoryRecord>().Select(record => record.Name));
        Assert.Equal("2 von 3", page.CountText);
        page.Toolbar.FilterIndex = page.FilterLabels.ToList().IndexOf(RepositoriesPage.WithoutFolderFilter);
        Settle(window);
        Assert.Equal(["lose"], page.Table.Items.OfType<RepositoryRecord>().Select(record => record.Name));

        // the search finds a folder's repositories by its name; the sort "Nach Projektordner" groups them, the loose ones last
        page.Toolbar.FilterIndex = 0;
        page.Toolbar.Search.Text = "Source";
        Settle(window);
        Assert.Equal(2, page.Table.Items.OfType<RepositoryRecord>().Count());
        page.Toolbar.Search.Text = "";
        page.Toolbar.SortIndex = 3;
        Settle(window);
        Assert.Equal(["Source", RepositoriesPage.WithoutFolderFilter], page.Table.Items.OfType<TableGroup>().Select(group => group.Title));
        Assert.Equal(["atlas", "begruesser", "lose"], page.Table.Items.OfType<RepositoryRecord>().Select(record => record.Name));

        // a folder that goes: its filter goes too, the selection falls back to Alle
        page.Toolbar.SortIndex = 0;
        window.ShowFolderRepositories(folder.Id);
        RepositoryFolderService.Delete(folder.Id, removeRepositories: false);
        Settle(window);
        Assert.DoesNotContain("Projektordner: Source", page.FilterLabels);
        Assert.Equal("Alle", page.Toolbar.Filter!.SelectedItem);
        Assert.Equal(3, page.Table.Items.OfType<RepositoryRecord>().Count());
        window.Close();
    }

    [AvaloniaFact]
    public void The_title_bars_picker_groups_by_Projektordner_searches_them_and_adds_one()
    {
        string projects = "", loose = "";
        using var repo = Repo(r =>
        {
            projects = Projects(r, "atlas", "begruesser", "konflikt");
            loose = r.Init("dotfiles");
        });
        var folder = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = projects, Name = "Source" });
        WaitTask(RepositoryFolderService.ScanAsync(folder.Id));
        WaitTask(RepositoryService.AddExistingAsync(loose));
        var atlas = RepositoryService.List().Single(record => record.Name == "atlas");
        WaitTask(RepositoryService.UpdateAsync(atlas.Id, RepositoryService.ToInput(atlas) with { IsFavorite = true }));
        var window = Open();
        window.OpenPicker();
        Settle(window);
        var picker = window.RepositoryPicker;

        // favourites first, then a section per Projektordner, then the ones without one
        Assert.Equal(["Favoriten", "Source", "Ohne Projektordner"], picker.Sections);
        Assert.Equal(["atlas", "begruesser", "konflikt", "dotfiles"], picker.Shown.Select(record => record.Name));
        Assert.Contains("Projektordner hinzufügen …", TextsOf(picker));
        Save(window, "folder-picker-light");

        // the search covers the folder's name
        picker.SearchThreshold = 0;
        window.ClosePicker();
        window.OpenPicker();
        picker.SearchBox.Text = "sourc";
        Settle(window);
        Assert.Equal(3, picker.Shown.Count);
        Assert.Equal(["Favoriten", "Source"], picker.Sections);

        // without any Projektordner the picker looks as before
        RepositoryFolderService.Delete(folder.Id, removeRepositories: false);
        window.ClosePicker();
        window.OpenPicker();
        Settle(window);
        Assert.Equal(["Favoriten", "Zuletzt geöffnet"], picker.Sections);

        // "Projektordner hinzufügen …": the page of a new one
        Click(Buttons(picker).Single(button => ButtonText(button) == "Projektordner hinzufügen …"));
        Settle(window);
        Assert.False(window.IsPickerOpen);
        Assert.Same(window.RepositoriesPage, window.CurrentPage);
        Assert.True(window.RepositoriesPage.IsFolderFormShown);
        Assert.Null(window.RepositoriesPage.FolderForm.Folder);
        window.Close();
    }

    [Fact]
    public void A_scan_in_the_background_tells_what_it_found_and_a_scan_the_person_started_says_nothing()
    {
        var id = Guid.NewGuid();
        RepositoryRecord Record(string name) => new() { Name = name };
        var added = new FolderScanResult { FolderId = id, FolderName = "Source", IsBackground = true, Added = [Record("a"), Record("b")] };
        Assert.Equal(new FolderNotice(id, "Source – ThixGit", "2 neue Repositories in Source", FolderNoticeTarget.Repositories), Texts.FolderScanNotice(added));
        Assert.Equal("1 neues Repository in Source", Texts.FolderScanNotice(added with { Added = [], Adopted = [Record("a")] })!.Text);
        Assert.Equal("1 neues Repository in Source · 1 verschwundenes aus der Liste genommen",
            Texts.FolderScanNotice(added with { Added = [Record("a")], Removed = [Record("x")] })!.Text);

        var found = new FolderScanResult { FolderId = id, FolderName = "Kunden", IsBackground = true, NotAdded = [@"C:\Kunden\shop"] };
        Assert.Equal(new FolderNotice(id, "Kunden – ThixGit", "1 neues Repository in Kunden gefunden – hinzufügen?", FolderNoticeTarget.Folder), Texts.FolderScanNotice(found));
        Assert.Equal("2 neue Repositories in Kunden gefunden – hinzufügen?", Texts.FolderScanNotice(found with { NotAdded = ["a", "b"] })!.Text);
        Assert.Equal(FolderNoticeTarget.Repositories, Texts.FolderScanNotice(found with { NotAdded = [], Removed = [Record("x")] })!.Target);

        Assert.Null(Texts.FolderScanNotice(added with { IsBackground = false }));
        Assert.Null(Texts.FolderScanNotice(new FolderScanResult { FolderId = id, FolderName = "Source", IsBackground = true, Known = [Record("a")] }));
        Assert.Null(Texts.FolderScanNotice(added with { Problem = "Den Ordner gibt es nicht." }));

        // the one line of the list and the page
        Assert.Equal("2 aufgenommen", Texts.FolderScanSummary(added));
        Assert.Equal("Nichts Neues · 1 Repository", Texts.FolderScanSummary(new FolderScanResult { Known = [Record("a")] }));
        Assert.Equal("Keine Repositories gefunden", Texts.FolderScanSummary(new FolderScanResult()));
        Assert.Equal("1 gefunden, nicht aufgenommen · 2 fehlen · 1 Fehler",
            Texts.FolderScanSummary(new FolderScanResult { NotAdded = ["x"], Missing = [Record("a"), Record("b")], Errors = [new FolderScanError("x", "y")] }));
        Assert.Equal("Den Ordner gibt es nicht.", Texts.FolderScanSummary(added with { Problem = "Den Ordner gibt es nicht." }));
    }

    [Fact]
    public void Start_up_scans_the_Projektordner_only_in_ThixGit_itself_never_in_a_test_host()
    {
        // App.StartGitServices starts RepositoryFolderService only when this is true (like the askpass pipe)
        Assert.False(App.IsThixGitProcess(Environment.ProcessPath));
        Assert.False(App.IsThixGitProcess(null));
        Assert.True(App.IsThixGitProcess(OperatingSystem.IsWindows() ? @"C:\Programme\ThixGit\ThixGit.exe" : "/Applications/ThixGit.app/Contents/MacOS/ThixGit"));
        Assert.False(App.IsThixGitProcess(OperatingSystem.IsWindows() ? @"C:\tools\testhost.exe" : "/usr/local/bin/testhost"));
    }

    [Fact]
    public void What_a_folder_found_is_told_once_never_under_the_lock_and_not_while_the_window_shows_it()
    {
        using var data = new TestData();
        var told = new List<FolderNotice>();
        var showing = false;
        var notifier = new FolderScanNotifier(_ => showing, told.Add);
        var id = Guid.NewGuid();
        var found = new FolderScanResult { FolderId = id, FolderName = "Kunden", IsBackground = true, NotAdded = [@"C:\Kunden\shop"] };
        string? Text(FolderScanResult result) => notifier.Handle(result)?.Text;

        // the first scan tells it; the next ones (every 15 minutes, the watcher, every start) find the same and say nothing
        Assert.Equal("1 neues Repository in Kunden gefunden – hinzufügen?", Text(found));
        Assert.Null(Text(found));
        Assert.Null(Text(found with { ScannedAt = AppClock.UtcNow.AddMinutes(15) }));

        // a second one: only it counts; a path that went and comes back is new again
        Assert.Equal("1 neues Repository in Kunden gefunden – hinzufügen?", Text(found with { NotAdded = [@"C:\Kunden\shop", @"C:\Kunden\app"] }));
        Assert.Null(Text(found with { NotAdded = [@"C:\Kunden\app"] }));
        Assert.Equal("1 neues Repository in Kunden gefunden – hinzufügen?", Text(found with { NotAdded = [@"C:\Kunden\shop", @"C:\Kunden\app"] }));

        // a scan that failed changes nothing of what was told
        Assert.Null(Text(found with { Problem = "Den Ordner gibt es nicht.", NotAdded = [] }));
        Assert.Null(Text(found with { NotAdded = [@"C:\Kunden\shop", @"C:\Kunden\app"] }));

        // while the window shows the folder: nothing – and what it showed counts as told
        showing = true;
        Assert.Null(Text(found with { NotAdded = [@"C:\Kunden\neu"] }));
        showing = false;
        Assert.Null(Text(found with { NotAdded = [@"C:\Kunden\neu"] }));

        // under LockConfiguration nothing is offered (nobody could add it); added ones are told every time (they are new each time)
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        Assert.Null(Text(found with { NotAdded = [@"C:\Kunden\gesperrt"] }));
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        var added = new FolderScanResult { FolderId = id, FolderName = "Kunden", IsBackground = true, Added = [new RepositoryRecord { Name = "a" }] };
        Assert.Equal("1 neues Repository in Kunden", Text(added));
        Assert.Equal("1 neues Repository in Kunden", Text(added));
        Assert.Null(Text(added with { IsBackground = false })); // the person's own scan shows on its page
        Assert.Equal(5, told.Count);
        Assert.All(told, notice => Assert.Equal(id, notice.FolderId));
    }

    [AvaloniaFact]
    public void A_scan_that_ends_after_the_page_moved_to_another_folder_leaves_that_folder_alone()
    {
        string first = "", second = "";
        using var repo = Repo(r =>
        {
            first = Projects(r, "atlas");
            second = Path.Combine(r.Base, "zweite");
            r.Init(Path.Combine("zweite", "dotfiles"));
        });
        var a = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = first, Name = "Arbeit", Description = "A" });
        var b = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = second, Name = "Privat", Description = "B", ScanDepth = 2 });
        var window = Open();
        var page = window.RepositoriesPage;
        page.ShowFolderEdit(a, showRepositories: true);
        Settle(window);
        var form = page.FolderForm;

        // "Jetzt durchsuchen" of A waits (another scan holds the gate): Zurück and Entfernen are off meanwhile
        var hold = WaitResult(RepositoryFolderService.HoldScansForTestsAsync())!;
        try
        {
            Click(form.ScanButton);
            Settle(window);
            Assert.True(form.ScanLine.IsRunning);
            Assert.False(form.BackButton.IsEnabled);
            Assert.False(form.DeleteButton.IsEnabled);
            Assert.False(form.ScanButton.IsEnabled);

            // a notification (or the picker) shows B meanwhile: A's scan stops, nothing of it lands on B's page
            window.ShowFolder(b.Id);
            Settle(window);
        }
        finally
        {
            hold.Dispose();
        }

        WaitUntil(window, () => !form.ScanLine.IsRunning);
        Assert.Equal(b.Id, form.Folder!.Id);
        Assert.Equal("Privat", form.NameBox.Text);
        Assert.Equal("B", form.DescriptionBox.Text);
        Assert.DoesNotContain("abgebrochen", form.Message.Text ?? "");
        Assert.True(form.BackButton.IsEnabled);
        Assert.True(form.DeleteButton.IsEnabled);

        // Speichern saves B as shown – A keeps its own name, folder and depth
        form.DescriptionBox.Text = "B geändert";
        Click(form.SaveButton);
        Settle(window);
        var savedA = RepositoryFolderService.Get(a.Id)!;
        var savedB = RepositoryFolderService.Get(b.Id)!;
        Assert.Equal(("Arbeit", "A", 3), (savedA.Name, savedA.Description, savedA.ScanDepth));
        Assert.Equal(first, RepositoryFolderService.LocalPath(savedA));
        Assert.Equal(("Privat", "B geändert", 2), (savedB.Name, savedB.Description, savedB.ScanDepth));
        Assert.Empty(RepositoryService.List()); // A's scan was cancelled before it took anything in
        window.Close();
    }

    [AvaloniaFact]
    public void The_folders_page_shows_what_a_scan_in_the_background_found_and_added_without_touching_its_fields()
    {
        string projects = "";
        using var repo = Repo(r => projects = Projects(r, "atlas"));
        var folder = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = projects, Name = "Kunden", AutoAdd = false });
        var window = Open();
        var page = window.RepositoriesPage;

        // the tab Projektordner listens to the scans only while it is shown (a static event must not keep a list alive)
        Assert.False(page.Folders.IsListening);
        page.ShowFolders();
        Settle(window);
        Assert.True(page.Folders.IsListening);

        page.ShowFolderEdit(folder, showRepositories: true);
        Settle(window);
        var form = page.FolderForm;
        Assert.True(form.IsListening);
        Assert.False(page.Folders.IsListening);
        Assert.DoesNotContain(form.Rows, row => row.Section == "Gefunden");
        form.DescriptionBox.Text = "noch nicht gespeichert";

        // a scan in the background (no notification: the window shows this folder) – the page shows what it found
        WaitResult(RepositoryFolderService.ScanInBackgroundAsync(folder.Id, CancellationToken.None));
        Settle(window);
        Assert.True(window.IsShowingFolder(folder.Id));
        Assert.Contains(("Gefunden", "atlas", "nicht aufgenommen"), form.Rows);
        Assert.True(form.Result!.IsBackground);
        Assert.Contains("1 gefunden, nicht aufgenommen", form.LastScanText);

        // the folder changed elsewhere (the sync, another window) to take new ones in, and the next background scan adds it: the page follows
        RepositoryFolderService.Update(folder.Id, RepositoryFolderService.ToInput(folder) with { AutoAdd = true });
        WaitResult(RepositoryFolderService.ScanInBackgroundAsync(folder.Id, CancellationToken.None));
        Settle(window);
        Assert.Contains(("Repositories", "atlas", "vorhanden"), form.Rows);
        Assert.DoesNotContain(form.Rows, row => row.Section == "Gefunden");
        Assert.Equal("noch nicht gespeichert", form.DescriptionBox.Text);
        Assert.False(form.AutoAddBox.IsChecked); // the fields stay as the person left them

        // the tiles: only what has something (and always Aufgenommen / Bekannt)
        Assert.Equal(["Aufgenommen", "Bekannt"], TextsOf(form).Where(text => text is "Aufgenommen" or "Übernommen" or "Bekannt" or "Fehlen" or "Ausgelassen" or "Fehler"));

        // back to the list: the page no longer listens, the list does again
        page.ShowFolders();
        Settle(window);
        Assert.False(form.IsListening);
        Assert.True(page.Folders.IsListening);
        window.Close();
    }

    [AvaloniaFact]
    public void The_pickers_actions_lead_to_the_tab_Repositories_also_from_a_folders_page()
    {
        string projects = "";
        using var repo = Repo(r => projects = Projects(r, "atlas"));
        var folder = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = projects, Name = "Source" });
        var window = Open();
        var page = window.RepositoriesPage;
        foreach (var action in new[] { "Repositories verwalten …", "Repository hinzufügen …" })
        {
            page.ShowFolderEdit(folder);
            Settle(window);
            page.PickFolder = _ => Task.FromResult<string?>(null);
            window.OpenPicker();
            Settle(window);
            Click(Buttons(window.RepositoryPicker).Single(button => ButtonText(button) == action));
            Settle(window);
            Assert.False(page.IsFolderFormShown);
            Assert.Same(page.RepositoriesTab, page.Tabs.SelectedItem);

            page.ShowFolders();
            window.OpenPicker();
            Settle(window);
            Click(Buttons(window.RepositoryPicker).Single(button => ButtonText(button) == action));
            Settle(window);
            Assert.Same(page.RepositoriesTab, page.Tabs.SelectedItem);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void Under_the_lock_the_folders_page_and_the_picker_offer_nothing_that_writes_and_say_why()
    {
        string projects = "";
        using var repo = Repo(r => projects = Projects(r, "atlas"));
        var folder = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = projects, Name = "Source", Ignored = ["alt"] });
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        try
        {
            var found = WaitResult(RepositoryFolderService.ScanInBackgroundAsync(folder.Id, CancellationToken.None))!;
            Assert.Single(found.NotAdded); // AutoAdd is on – the lock kept it out
            var window = Open();
            window.ShowFolder(folder.Id);
            Settle(window);
            var form = window.RepositoriesPage.FolderForm;
            Assert.Contains(("Gefunden", "atlas", "nicht aufgenommen"), form.Rows);
            var texts = TextsOf(form);
            Assert.Contains(texts, text => text.Contains("LockConfiguration", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, text => text.Contains("automatisch aufnehmen“ ist aus", StringComparison.Ordinal));
            Assert.Equal(2, form.ActionButtonsOfSections.Count); // Aufnehmen, Wieder aufnehmen
            Assert.All(form.ActionButtonsOfSections, button =>
            {
                Assert.False(button.IsEnabled);
                Assert.Equal(Texts.LockedNote, ToolTip.GetTip(button));
                Assert.True(ToolTip.GetShowOnDisabled(button)); // Avalonia shows no tip on a disabled control without it
            });
            Assert.False(form.SaveButton.IsEnabled);
            Assert.False(form.ScanButton.IsEnabled);
            Assert.False(form.DeleteButton.IsEnabled);

            window.OpenPicker();
            Settle(window);
            var picker = window.RepositoryPicker;
            Assert.All(new[] { picker.AddButton, picker.AddFolderButton, picker.CloneNewButton, picker.InitButton }, button =>
            {
                Assert.False(button.IsEnabled);
                Assert.Equal(Texts.LockedNote, ToolTip.GetTip(button));
                Assert.True(ToolTip.GetShowOnDisabled(button));
            });
            window.Close();
        }
        finally
        {
            AccessPolicy.UsePolicyReaderForTests(_ => false);
        }
    }

    [AvaloniaFact]
    public void The_folders_page_writes_only_what_the_person_changed_and_Speichern_waits_for_its_scan()
    {
        string projects = "";
        using var repo = Repo(r => projects = Projects(r, "atlas"));
        var folder = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = projects, Name = "Source" });
        var window = Open();
        var page = window.RepositoriesPage;
        page.ShowFolderEdit(folder);
        Settle(window);
        var form = page.FolderForm;

        // another computer (through the sync) renames the folder and turns "automatisch aufnehmen" off while the page is open
        var synced = RepositoryFolderService.Update(folder.Id, RepositoryFolderService.ToInput(folder) with { Name = "Code", AutoAdd = false });
        Settle(window);
        Assert.Equal("Source", form.NameBox.Text); // the fields stay as loaded
        Assert.True(form.AutoAddBox.IsChecked);

        // "Jetzt durchsuchen" without a change of the person: nothing written, the other computer's change stays
        Click(form.ScanButton);
        WaitUntil(window, () => form.Result is not null && !form.ScanLine.IsRunning);
        var stored = RepositoryFolderService.Get(folder.Id)!;
        Assert.Equal(("Code", false, synced.UpdateDate), (stored.Name, stored.AutoAdd, stored.UpdateDate));

        // the person changes the depth and scans: only the depth is written – while the scan runs Speichern is off and does nothing
        form.DepthChoice.SelectedIndex = 4;
        var hold = WaitResult(RepositoryFolderService.HoldScansForTestsAsync())!;
        FormResult? closed = null;
        form.Closed += (_, result) => closed = result;
        try
        {
            Click(form.ScanButton);
            Settle(window);
            Assert.True(form.ScanLine.IsRunning);
            Assert.False(form.SaveButton.IsEnabled);
            Wait(window, form.SaveAndCloseAsync());
            Assert.True(page.IsFolderFormShown);
            Assert.Null(closed);
        }
        finally
        {
            hold.Dispose();
        }

        WaitUntil(window, () => !form.ScanLine.IsRunning);
        Assert.True(form.SaveButton.IsEnabled);
        stored = RepositoryFolderService.Get(folder.Id)!;
        Assert.Equal(("Code", false, 5), (stored.Name, stored.AutoAdd, stored.ScanDepth));
        Assert.True(page.IsFolderFormShown);
        window.Close();
    }

    [AvaloniaFact]
    public void Shown_again_the_folders_page_takes_the_latest_scan_and_a_notification_for_it_keeps_what_was_typed()
    {
        string projects = "";
        using var repo = Repo(r => projects = Projects(r, "atlas"));
        var folder = RepositoryFolderService.Create(new RepositoryFolderInput { LocalPath = projects, Name = "Kunden", AutoAdd = false });
        var window = Open();
        var page = window.RepositoriesPage;
        page.ShowFolderEdit(folder);
        Settle(window);
        var form = page.FolderForm;
        Assert.Null(form.Result);

        // the person looks at another page; a scan in the background finds a repository meanwhile (the page does not listen)
        window.ShowProfiles();
        Settle(window);
        Assert.False(form.IsListening);
        WaitResult(RepositoryFolderService.ScanInBackgroundAsync(folder.Id, CancellationToken.None));

        // back on the page: it shows that scan
        window.ShowRepositories();
        Settle(window);
        Assert.True(page.IsFolderFormShown);
        Assert.True(form.IsListening);
        Assert.NotNull(form.Result);
        Assert.Contains(("Gefunden", "atlas", "nicht aufgenommen"), form.Rows);
        Assert.Contains("1 gefunden, nicht aufgenommen", form.LastScanText);

        // a notification about this very folder ("… gefunden – hinzufügen?"): no reload – what was typed stays, its tab Repositories shows
        form.DescriptionBox.Text = "noch nicht gespeichert";
        form.Tabs.SelectedIndex = 1;
        window.ShowFolder(folder.Id);
        Settle(window);
        Assert.Equal("noch nicht gespeichert", form.DescriptionBox.Text);
        Assert.Same(form.RepositoriesTab, form.Tabs.SelectedItem);
        window.Close();
    }

    [Fact]
    public void Times_say_their_day_and_the_two_ways_of_taking_in_look_different()
    {
        using var data = new TestData();
        var now = new DateTimeOffset(2026, 12, 15, 14, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 15, 14, 0, 0)));
        AppClock.Pin(now);
        Assert.Equal("gerade eben", Texts.Ago(now.AddSeconds(-5)));
        Assert.Equal("vor 12 Min.", Texts.Ago(now.AddMinutes(-12)));
        Assert.Equal("heute, 12:32", Texts.Ago(now.AddMinutes(-88)));
        Assert.Equal("gestern, 09:10", Texts.Ago(now.AddHours(-28).AddMinutes(-50)));
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    /// <summary>A folder "projects" with a repository (one commit) at each relative path; returns the folder.</summary>
    private static string Projects(TestRepo repo, params string[] relatives)
    {
        foreach (var relative in relatives)
        {
            var root = repo.Init(Path.Combine("projects", relative));
            repo.Commit(root, "Erste Version", ("README.md", $"# {relative}\n"));
        }

        return GitParsers.NormalizePath(Path.Combine(repo.Base, "projects"));
    }

    /// <summary>A TestRepo (no main repository) made off the UI thread: its helpers block on git.</summary>
    private static TestRepo Repo(Action<TestRepo>? setup = null)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            var repo = new TestRepo(init: false);
            setup?.Invoke(repo);
            return repo;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static void RemoveChip(FolderForm form, string pattern) =>
        Click(Buttons(form).Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == $"{pattern} entfernen"));

    private static IEnumerable<Button> Buttons(Visual root) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<Button>().Where(button => button.IsEffectivelyVisible);

    private static string ButtonText(Button button) => button.Content is IconLabel label ? label.Text : Avalonia.Automation.AutomationProperties.GetName(button) ?? "";

    private static List<string> ActionTexts(Button inBar) =>
        ((ActionBar)inBar.Parent!).Children.OfType<Button>().Select(ButtonText).ToList();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static List<string> TextsOf(Visual root) =>
        new[] { root }.Concat(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root)).OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.Text is { Length: > 0 })
            .Select(text => text.Text!)
            .ToList();

    private static string? FieldError(Control root, string field) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<MatFormField>()
            .First(candidate => string.Equals(FormErrors.GetField(candidate), field, StringComparison.OrdinalIgnoreCase)).Error;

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

    private static T? WaitResult<T>(Task<T> task)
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
