using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatDesktop;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Pages;

namespace ThixGit.Tests;

/// <summary>
/// ThixGit in English (MatDesign docs/LANGUAGES.md, section 6): every window the snapshot draws – the pages, tabs and forms of the main window, the open
/// repository with its tabs, the picker, the dialogs of the shell and of the repository view, diff, blame, file history, conflict editor, interactive rebase,
/// the setup – shows no German text: no ä, ö, ü or ß and none of the German words of <see cref="GermanWord"/>. The texts read are what a person reads or
/// hears: the text of a text block, the content and header of a control, a watermark, a tooltip, the name for a screen reader, the title, description, label
/// and hint of MatDesktop's rows and fields. The sample (its commits, branches, files, stashes, pull requests and the names of its repositories, project
/// folders, profiles and accounts) is data and stays as it is: <see cref="IsData"/>.
/// </summary>
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>
    /// Texts that are German on purpose: the name of a language in itself; the sample's made-up hoster answers (repository descriptions of the clone dialog's
    /// account) and the snapshot's own fixed values are data of the pictures, not texts of the program.
    /// </summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        "Deutsch",
        // the made-up GitHub's repositories of the clone dialog (Snapshot.RenderShellDialogs)
        "Die Cloud der Mat-Apps",
        "Private Notizen und Entwürfe",
        "Shell, Editor und Git-Konfiguration",
    };

    private readonly TestData _data;

    public LanguageTests()
    {
        // English before the test data, so what the fresh data folder makes is made in the language of the program
        App.ApplyLanguage("en");
        _data = new TestData();
    }

    public void Dispose()
    {
        Snapshot.DrawnForTests = null;
        Snapshot.SampleForTests = null;
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|Alle|Änderungen|Verlauf|Abrufen|Rückgängig|Wiederholen|Projektordner|Konto|Konten|Profil|Ordner|Datei|Dateien|Einstellungen|Speichern|Zurück|Abbrechen|Schließen|Öffnen|Entfernen|Hinzufügen|Bearbeiten|Löschen|Suchen|Neu|Neues|Klonen|Verwerfen|Stagen|Gestagt|Konflikt|Konflikte|Nachricht|Beschreibung|Gruppe|Allgemein|Darstellung|Signieren|Zugang|Strg|Uhr|heute|gestern|vor|Anmelden|Trennen|Verbindungen?|Jetzt|Sofort|Erneut|Fehler|Bitte|Noch)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public void Every_window_of_the_snapshot_speaks_english()
    {
        Assert.False(MatLanguage.IsGerman);
        var data = new HashSet<string>(StringComparer.Ordinal);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var drawn = 0;
        Snapshot.SampleForTests = sample => CollectData(sample, data);
        Snapshot.DrawnForTests = (topLevel, name) =>
        {
            drawn++;
            foreach (var text in TextsOf(topLevel))
            {
                if (!Allowed.Contains(text) && !IsData(text, data) && GermanWord().IsMatch(text))
                {
                    found.Add($"{name}: {text}");
                }
            }
        };

        var report = Snapshot.Render(Path.Combine(_data.Folder, "snapshot"));
        Assert.True(drawn > 100, $"only {drawn} pictures drawn");
        Assert.DoesNotContain(report.Skipped, skipped => !skipped.File.StartsWith("setup-", StringComparison.Ordinal));
        Assert.True(found.Count == 0, $"German texts in the English program ({found.Count}):\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        var page = new SettingsPage();
        var row = page.FindControl<MatLanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    /// <summary>
    /// The words of the sample (collected, not typed): the authors, subjects and bodies of every commit, the refs, the files, the stashes of its repositories,
    /// the names of its records and the pull requests of its made-up GitHub.
    /// </summary>
    private static void CollectData(SampleRepositories sample, HashSet<string> words)
    {
        void Add(string? part)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                return;
            }

            part = part.Trim();
            words.Add(part);
            foreach (var piece in part.Split('/', '\\', ' ', '.', '-', '_', ':', ',', '(', ')', '"', '\'', '„', '“'))
            {
                if (piece.Length > 2)
                {
                    words.Add(piece);
                }
            }
        }

        string Git(string root, params string[] arguments) =>
            Task.Run(() => GitCli.RunAsync(root, arguments)).GetAwaiter().GetResult().Output;

        foreach (var root in new[] { sample.AtlasRoot, sample.GreeterRoot, sample.ConflictRoot, sample.ShopRoot, sample.PrototypeRoot, sample.DotfilesRoot })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var line in Git(root, "log", "--all", "--format=%an%n%s%n%b").Split('\n'))
            {
                Add(line);
            }

            // the authors' initials in the graph's avatars
            foreach (var author in Git(root, "log", "--all", "--format=%an").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                Add(Controls.Graph.GraphText.Initials(author));
            }

            foreach (var command in new[] { new[] { "for-each-ref", "--format=%(refname:short)" }, ["ls-files", "-co", "--exclude-standard"], ["stash", "list", "--format=%gs"] })
            {
                foreach (var line in Git(root, command).Split('\n'))
                {
                    Add(line);
                }
            }

            // the files' contents show in the diff, blame and conflict views (as text blocks where they are not drawn)
            foreach (var file in Git(root, "ls-files", "-co", "--exclude-standard").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var path = Path.Combine(root, file);
                if (File.Exists(path) && new FileInfo(path).Length < 200_000 && !file.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var line in File.ReadAllLines(path))
                    {
                        Add(line);
                    }
                }
            }
        }

        foreach (var record in RepositoryService.List())
        {
            Add(record.Name);
            Add(record.Description);
            Add(record.Group);
        }

        foreach (var folder in RepositoryFolderService.List())
        {
            Add(folder.Name);
            Add(folder.Description);
            Add(folder.Group);
        }

        foreach (var profile in ProfileService.List())
        {
            Add(profile.DisplayName);
            Add(profile.UserName);
        }

        foreach (var account in AccountService.List())
        {
            Add(account.Name);
            Add(account.UserName);
        }

        if (HostingService.Match(SampleRepositories.AtlasRemoteUrl) is { } hosted)
        {
            foreach (var pull in Task.Run(() => HostingService.PullRequestsAsync(hosted)).GetAwaiter().GetResult())
            {
                Add(pull.Title);
                Add(pull.Author);
                Add(pull.SourceBranch);
                Add(pull.TargetBranch);
            }
        }
    }

    private static bool IsData(string text, HashSet<string> data) =>
        data.Contains(text) || GermanWord().Matches(text).All(match => data.Any(word => word.Contains(match.Value, StringComparison.Ordinal) && text.Contains(word, StringComparison.Ordinal)));

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(TopLevel window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(window.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}
