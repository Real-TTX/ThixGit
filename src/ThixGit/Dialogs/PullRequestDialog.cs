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
        : base(root, "Pull Request erstellen", $"Bei {Texts.HostingKindName(repository.Account.Kind)} in {repository.FullName}. Der Branch muss schon auf dem Remote liegen (Push).", 560)
    {
        _repository = repository;
        AutomationProperties.SetName(TitleBox, "Titel");
        AutomationProperties.SetName(DescriptionBox, "Beschreibung");
        AutomationProperties.SetName(SourceBox, "Von");
        AutomationProperties.SetName(TargetBox, "Nach");
        TitleBox.Text = suggestedTitle;
        DescriptionBox.AcceptsReturn = true;
        DescriptionBox.TextWrapping = TextWrapping.Wrap;
        DescriptionBox.MinHeight = 96;
        SourceBox.ItemsSource = branches;
        TargetBox.ItemsSource = branches;
        SourceBox.SelectedItem = branches.Contains(source) ? source : branches.FirstOrDefault();
        TargetBox.SelectedItem = branches.Contains(target) ? target : branches.FirstOrDefault(branch => branch != source);
        AddField("Titel", TitleBox, nameof(PullRequestInput.Title));
        AddField("Beschreibung", DescriptionBox, nameof(PullRequestInput.Description));
        var arrow = new TextBlock { Text = "→", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        var from = Register(FormFields.Field("Von", SourceBox, nameof(PullRequestInput.SourceBranch)));
        var to = Register(FormFields.Field("Nach", TargetBox, nameof(PullRequestInput.TargetBranch)));
        Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,*"),
            ColumnSpacing = 12,
            Children = { from, WithColumn(arrow, 1), WithColumn(to, 2) },
        });
        Add(DraftBox);
        var browser = new Button { Content = new IconLabel { Icon = "external", Text = "Stattdessen im Browser anlegen" }, Margin = new Thickness(0, 0, 0, 8) }.Themed("MatButton.Link");
        browser.Click += (_, _) => OpenInBrowser();
        Add(browser);
        SetAccept("check", "Pull Request erstellen");
        FirstFocus = TitleBox;
    }

    public TextBox TitleBox { get; } = FormFields.TextBox("Was ändert dieser Pull Request?");

    public TextBox DescriptionBox { get; } = FormFields.TextBox("Worum geht es, wie testet man es?");

    public ComboBox SourceBox { get; } = new() { HorizontalAlignment = HorizontalAlignment.Stretch };

    public ComboBox TargetBox { get; } = new() { HorizontalAlignment = HorizontalAlignment.Stretch };

    public CheckBox DraftBox { get; } = Check("Als Entwurf", false);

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
