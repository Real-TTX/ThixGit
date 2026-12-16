using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Models;

namespace ThixGit.Dialogs;

/// <summary>
/// "Pull Request erstellen" at the hoster the remote belongs to (HostingService.Match): title, description, source → target branch, draft.
/// Creates it with HostingService.CreatePullRequestAsync and opens it in the browser; "Im Browser anlegen" opens the hoster's compare page
/// instead (works without a token).
/// </summary>
public sealed class PullRequestDialog : RepositoryDialog
{
    private readonly HostedRepository _repository;

    public PullRequestDialog(string root, HostedRepository repository, IReadOnlyList<string> branches, string source, string target, string suggestedTitle)
        : base(root, T("Pull Request erstellen", "Create pull request"), F("Bei {0} in {1}. Der Branch muss schon auf dem Remote liegen (Push).", "On {0} in {1}. The branch must already be on the remote (push).", Texts.HostingKindName(repository.Account.Kind), repository.FullName), 560)
    {
        _repository = repository;
        AutomationProperties.SetName(TitleBox, T("Titel", "Title"));
        AutomationProperties.SetName(DescriptionBox, T("Beschreibung", "Description"));
        AutomationProperties.SetName(SourceBox, T("Von", "From"));
        AutomationProperties.SetName(TargetBox, T("Nach", "To"));
        TitleBox.Text = suggestedTitle;
        DescriptionBox.AcceptsReturn = true;
        DescriptionBox.TextWrapping = TextWrapping.Wrap;
        DescriptionBox.MinHeight = 96;
        SourceBox.ItemsSource = branches;
        TargetBox.ItemsSource = branches;
        SourceBox.SelectedItem = branches.Contains(source) ? source : branches.FirstOrDefault();
        TargetBox.SelectedItem = branches.Contains(target) ? target : branches.FirstOrDefault(branch => branch != source);
        AddField(T("Titel", "Title"), TitleBox, nameof(PullRequestInput.Title));
        AddField(T("Beschreibung", "Description"), DescriptionBox, nameof(PullRequestInput.Description));
        var arrow = new TextBlock { Text = "→", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        var from = Register(FormFields.Field(T("Von", "From"), SourceBox, nameof(PullRequestInput.SourceBranch)));
        var to = Register(FormFields.Field(T("Nach", "To"), TargetBox, nameof(PullRequestInput.TargetBranch)));
        Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,*"),
            ColumnSpacing = 12,
            Children = { from, WithColumn(arrow, 1), WithColumn(to, 2) },
        });
        Add(DraftBox);
        var browser = new Button { Content = new IconLabel { Icon = "external", Text = T("Stattdessen im Browser anlegen", "Create in the browser instead") }, Margin = new Thickness(0, 0, 0, 8) }.Themed("MatButton.Link");
        browser.Click += (_, _) => OpenInBrowser();
        Add(browser);
        SetAccept("check", T("Pull Request erstellen", "Create pull request"));
        FirstFocus = TitleBox;
    }

    public TextBox TitleBox { get; } = FormFields.TextBox(T("Was ändert dieser Pull Request?", "What does this pull request change?"));

    public TextBox DescriptionBox { get; } = FormFields.TextBox(T("Worum geht es, wie testet man es?", "What is it about, how do you test it?"));

    public ComboBox SourceBox { get; } = new() { HorizontalAlignment = HorizontalAlignment.Stretch };

    public ComboBox TargetBox { get; } = new() { HorizontalAlignment = HorizontalAlignment.Stretch };

    public CheckBox DraftBox { get; } = Check(T("Als Entwurf", "As draft"), false);

    /// <summary>The pull request that was created (its page was opened).</summary>
    public PullRequestInfo? Created { get; private set; }

    protected override async Task<bool> RunAsync()
    {
        var input = new PullRequestInput((TitleBox.Text ?? "").Trim(), (DescriptionBox.Text ?? "").Trim(), SourceBox.SelectedItem as string ?? "",
            TargetBox.SelectedItem as string ?? "", DraftBox.IsChecked == true);
        Created = await HostingService.CreatePullRequestAsync(_repository, input);
        Ui.OpenExternal(Created.WebUrl);
        return true;
    }

    private void OpenInBrowser()
    {
        if (SourceBox.SelectedItem is string source && HostingService.CompareUrl(_repository, source, TargetBox.SelectedItem as string) is { } url)
        {
            Ui.OpenExternal(url);
            Close();
        }
    }

    private static Control WithColumn(Control control, int column)
    {
        Grid.SetColumn(control, column);
        return control;
    }
}
