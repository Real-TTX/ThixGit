using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Git;

namespace ThixGit.Dialogs;

/// <summary>
/// "Zurücksetzen": the current branch to a commit – Soft, Mixed or Hard, each explained in one sentence. Gives the <see cref="Mode"/>; the
/// view resets (and asks once more before Hard, which throws away uncommitted work).
/// </summary>
public sealed class ResetDialog : RepositoryDialog
{
    private readonly InfoBar _hardWarning = new();

    public ResetDialog(string root, string sha, string commitLabel, string? branch, ResetMode mode = ResetMode.Mixed)
        : base(root, "Zurücksetzen", $"Setzt {(branch is null ? "HEAD" : $"„{branch}“")} auf {commitLabel} zurück. Commits danach bleiben im Reflog – mit „Rückgängig“ holst du sie zurück.", 540)
    {
        Sha = sha;
        SoftButton = Choice("Soft", "Nur der Branch springt zurück. Die Änderungen der Commits danach liegen gestaged bereit.");
        MixedButton = Choice("Mixed", "Der Branch springt zurück, die Änderungen bleiben in der Arbeitskopie – nicht gestaged.");
        HardButton = Choice("Hard", "Branch und Arbeitskopie springen zurück. Alle nicht committeten Änderungen gehen verloren.");
        var choices = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12), Children = { SoftButton, MixedButton, HardButton } };
        Add(choices);
        _hardWarning.Margin = new Thickness(0, 0, 0, 12);
        Add(_hardWarning);
        (mode switch { ResetMode.Soft => SoftButton, ResetMode.Hard => HardButton, _ => MixedButton }).IsChecked = true;
        foreach (var button in new[] { SoftButton, MixedButton, HardButton })
        {
            button.IsCheckedChanged += (_, _) => ShowMode();
        }

        ShowMode();
        FirstFocus = MixedButton;
    }

    public string Sha { get; }

    public RadioButton SoftButton { get; }

    public RadioButton MixedButton { get; }

    public RadioButton HardButton { get; }

    public ResetMode Mode => SoftButton.IsChecked == true ? ResetMode.Soft : HardButton.IsChecked == true ? ResetMode.Hard : ResetMode.Mixed;

    private RadioButton Choice(string title, string text)
    {
        var button = new RadioButton
        {
            GroupName = "reset-" + GetHashCode(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = title, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted").Use(TextBlock.FontSizeProperty, "Mat.FontSizeSm"),
                },
            },
        };
        AutomationProperties.SetName(button, title);
        return button;
    }

    private void ShowMode()
    {
        if (Mode == ResetMode.Hard)
        {
            _hardWarning.Show("Hard löscht nicht committete Änderungen endgültig – auch „Rückgängig“ bringt sie nicht zurück.", InfoSeverity.Warning);
            SetAccept("undo", "Hart zurücksetzen", destructive: true);
        }
        else
        {
            _hardWarning.Hide();
            SetAccept("undo", "Zurücksetzen");
        }
    }

    protected override Task<bool> RunAsync() => Task.FromResult(true);
}
