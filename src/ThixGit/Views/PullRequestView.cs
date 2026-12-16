using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>
/// A pull request in a tab of its own ("PR #14"): number, title, the branches it merges, author, draft and when it changed – and the actions
/// below left: Im Browser öffnen, the source branch checked out, its commit shown in Verlauf, the address copied. The view runs them.
/// </summary>
public sealed class PullRequestView : UserControl
{
    public PullRequestView(PullRequestInfo pull, bool canCheckout)
    {
        PullRequest = pull;
        var number = new TextBlock { Text = $"#{pull.Number}", FontWeight = FontWeight.SemiBold }
            .Use(TextBlock.FontSizeProperty, "Mat.FontSizeLg").Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        var title = new SelectableTextBlock { Text = pull.Title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold }
            .Use(SelectableTextBlock.FontSizeProperty, "Mat.FontSizeXl").Use(SelectableTextBlock.ForegroundProperty, "Mat.Text");
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { number } };
        if (pull.IsDraft)
        {
            heading.Children.Add(NavEntry.Pill(T("Entwurf", "Draft")));
        }

        var branches = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                BranchChip(pull.SourceBranch),
                new MatIcon { Icon = "arrow-right", Size = 16, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted"),
                BranchChip(pull.TargetBranch),
            },
        };
        var facts = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), ColumnSpacing = 18, RowSpacing = 8 };
        AddFact(facts, 0, T("Autor", "Author"), pull.Author);
        // "vor 12 Min. · Heute, 10:12" – once the relative words name the day themselves, the date and time alone
        var ago = Texts.Ago(pull.UpdatedAt);
        var full = Ui.FormatDateTime(pull.UpdatedAt);
        // Texts.Ago uses relative words ("gerade eben", "vor … s", "vor … Min.") below one hour – decided by the time, not by its words
        var relative = ThixGit.Core.Infrastructure.AppClock.UtcNow - pull.UpdatedAt.ToUniversalTime() < TimeSpan.FromHours(1);
        AddFact(facts, 1, T("Stand", "Updated"), relative ? $"{ago} · {full}" : full);
        AddFact(facts, 2, T("Adresse", "Address"), pull.WebUrl);

        OpenButton = PageLayout.Primary("external", T("Im Browser öffnen", "Open in browser"));
        CheckoutButton = PageLayout.Button("login", F("„{0}“ auschecken", "Check out “{0}”", pull.SourceBranch));
        CheckoutButton.IsEnabled = canCheckout;
        ShowButton = PageLayout.Button("commit-graph", T("Im Verlauf zeigen", "Show in history"));
        ShowButton.IsEnabled = canCheckout;
        CopyButton = PageLayout.Button("copy", T("Adresse kopieren", "Copy address"));
        OpenButton.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
        CheckoutButton.Click += (_, _) => CheckoutRequested?.Invoke(this, EventArgs.Empty);
        ShowButton.Click += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);
        CopyButton.Click += (_, _) => CopyRequested?.Invoke(this, EventArgs.Empty);

        var card = new Border
        {
            Padding = new Thickness(24, 20),
            BorderThickness = new Thickness(1),
            MaxWidth = 860,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel { Spacing = 16, Children = { heading, title, branches, facts } },
        }.Use(Border.BackgroundProperty, "Mat.Surface").Use(Border.BorderBrushProperty, "Mat.Border").Use(Border.CornerRadiusProperty, "Mat.RadiusLg");
        var actions = new ActionBar { Children = { OpenButton, CheckoutButton, ShowButton, CopyButton } };
        Content = new ScrollViewer
        {
            Content = new StackPanel { Margin = PageLayout.PageMargin, Spacing = 18, Children = { card, actions } },
        };
        this.Use(BackgroundProperty, "Mat.Surface2");
        AutomationProperties.SetName(this, F("Pull Request #{0}", "Pull request #{0}", pull.Number));
    }

    public PullRequestInfo PullRequest { get; }

    public Button OpenButton { get; }

    public Button CheckoutButton { get; }

    public Button ShowButton { get; }

    public Button CopyButton { get; }

    public event EventHandler? OpenRequested;

    public event EventHandler? CheckoutRequested;

    public event EventHandler? ShowRequested;

    public event EventHandler? CopyRequested;

    private static Border BranchChip(string name) => new Border
    {
        Padding = new Thickness(10, 4),
        Child = new IconLabel { Icon = "git", Text = name, IconSize = 14, Spacing = 6 },
    }.Use(Border.BackgroundProperty, "Mat.Surface3").Use(Border.CornerRadiusProperty, "Mat.RadiusPill");

    private static void AddFact(Grid grid, int row, string label, string value)
    {
        var name = RepoUi.Muted(label);
        Grid.SetRow(name, row);
        grid.Children.Add(name);
        var text = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap }.Use(SelectableTextBlock.FontSizeProperty, "Mat.FontSizeSm");
        Grid.SetRow(text, row);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
    }
}
