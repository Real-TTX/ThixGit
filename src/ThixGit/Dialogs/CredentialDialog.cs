using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Dialogs;

/// <summary>
/// git or ssh asks for credentials and no account answers (CredentialService.PromptRequested): the prompt in words, the host, the user name
/// or the password / token / passphrase. For a password of an https host "Als Konto merken" creates an account with that user name and the
/// token kept protected on this computer – git asks no more. Cancel = git gets no answer and stops.
/// </summary>
public sealed class CredentialDialog : ShellDialog
{
    private readonly CredentialPrompt _prompt;
    private readonly ParsedCredentialPrompt _parsed;
    private readonly TextBox _answer;
    private readonly CheckBox _remember = FormFields.Check(T("Als Konto merken – ThixGit fragt bei diesem Server nicht mehr", "Remember as account – ThixGit won’t ask again for this server"));
    private readonly InfoBar _message = new();
    private readonly Button _okButton = PageLayout.Primary("check", T("Anmelden", "Sign in"));
    private readonly Button _cancelButton = CancelButton();
    private bool _answered;

    public CredentialDialog(CredentialPrompt prompt)
        : base(T("Anmeldung", "Sign-in"), 500)
    {
        _prompt = prompt;
        _parsed = CredentialService.Parse(prompt.Prompt);
        var (heading, label, intro) = _parsed.Kind switch
        {
            CredentialPromptKind.Username => (T("Benutzername", "User name"), T("Benutzername", "User name"), T("Git möchte sich anmelden und fragt nach deinem Benutzernamen.", "Git wants to sign in and asks for your user name.")),
            CredentialPromptKind.Passphrase => (T("Passphrase des SSH-Schlüssels", "Passphrase of the SSH key"), "Passphrase", T("Dein SSH-Schlüssel ist mit einer Passphrase geschützt.", "Your SSH key is protected with a passphrase.")),
            CredentialPromptKind.HostKey => (T("Unbekannter Server", "Unknown server"), T("Antwort", "Answer"), T("SSH kennt diesen Server noch nicht. Prüfe den Fingerabdruck und antworte mit „yes“, wenn er stimmt.", "SSH doesn’t know this server yet. Check the fingerprint and answer “yes” if it matches.")),
            CredentialPromptKind.Password when _parsed.IsHttp => (T("Passwort oder Token", "Password or token"), T("Passwort oder Token", "Password or token"), T("Die meisten Hoster nehmen statt des Passworts ein persönliches Zugriffstoken.", "Most hosts take a personal access token instead of the password.")),
            CredentialPromptKind.Password => (T("Passwort", "Password"), T("Passwort", "Password"), T("SSH fragt nach deinem Passwort.", "SSH asks for your password.")),
            _ => (T("Anmeldung", "Sign-in"), T("Antwort", "Answer"), T("Git braucht eine Antwort.", "Git needs an answer.")),
        };
        _answer = prompt.IsSecret ? ShellNames.SecretBox() : FormFields.TextBox();
        _answer.Named(label);
        if (_parsed.UserName is { Length: > 0 } user && !prompt.IsSecret)
        {
            _answer.Text = user;
        }

        var host = prompt.Host ?? _parsed.Host;
        var facts = new Border
        {
            Margin = new Thickness(0, 0, 0, 16),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = host is null ? T("Anfrage", "Request") : $"Server {host}{(_parsed.UserName is { Length: > 0 } name ? F(" · Benutzer {0}", " · User {0}", name) : "")}", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new SelectableTextBlock { Text = prompt.Prompt, TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm }
                        .Use(SelectableTextBlock.FontFamilyProperty, "Mat.Mono").Use(SelectableTextBlock.ForegroundProperty, "Mat.TextMuted"),
                },
            },
        }.Themed("MatCard");

        CanRemember = _parsed is { Kind: CredentialPromptKind.Password, IsHttp: true, Host: not null, UserName.Length: > 0 } && !AccessPolicy.IsConfigurationLocked;
        _remember.IsVisible = CanRemember;
        _remember.IsChecked = false;
        _okButton.IsDefault = true;
        _okButton.Click += (_, _) => Answer();
        _cancelButton.Click += (_, _) => Close();
        Content = new StackPanel
        {
            Margin = new Thickness(24, 22),
            Children =
            {
                Heading(heading),
                Muted(intro),
                facts,
                _message,
                FormFields.Field(label, _answer, "Answer"),
                _remember,
                new ActionBar { Margin = new Thickness(0, 10, 0, 0), Children = { _okButton, _cancelButton } },
            },
        };
        Opened += (_, _) => Dispatcher.UIThread.Post(() => _answer.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>The answer for git (null: cancelled).</summary>
    public string? Result { get; private set; }

    /// <summary>"Als Konto merken" is offered (a password for an https host with a user name).</summary>
    public bool CanRemember { get; }

    /// <summary>The account "Als Konto merken" created (null: none).</summary>
    public HostingAccount? RememberedAccount { get; private set; }

    public TextBox AnswerBox => _answer;

    public CheckBox RememberBox => _remember;

    public Button OkButton => _okButton;

    public InfoBar Message => _message;

    /// <summary>Asks on the UI thread (any thread may call it): shows the dialog over the main window, or alone when ThixGit is in the tray.</summary>
    public static Task<string?> AskAsync(CredentialPrompt prompt) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var dialog = new CredentialDialog(prompt);
        await dialog.ShowOverAsync(App.Instance.IsMainWindowShown ? App.Instance.MainWindow : null);
        return dialog.Result;
    });

    /// <summary>Takes the answer (and remembers the account when asked); the dialog closes.</summary>
    public void Answer()
    {
        var answer = _answer.Text ?? "";
        if (answer.Length == 0 && _parsed.Kind != CredentialPromptKind.Passphrase)
        {
            FormErrors.ShowError(this, "Answer", T("Bitte ausfüllen.", "Please fill this in."));
            return;
        }

        if (CanRemember && _remember.IsChecked == true && !_answered)
        {
            try
            {
                var host = _parsed.Host!;
                var kind = ShellNames.GuessKind(host);
                var port = _parsed.Port is { } value ? $":{value}" : "";
                RememberedAccount = AccountService.Create(new AccountInput
                {
                    Name = host,
                    Kind = kind,
                    BaseUrl = kind == HostingKind.GitHub ? "" : $"{_parsed.Scheme ?? "https"}://{host}{port}",
                    UserName = _parsed.UserName ?? "",
                    Token = answer,
                });
            }
            catch (BusinessException exception)
            {
                // git still gets its answer; the account can be made under "Konten"
                _message.Show(F("Als Konto merken ging nicht: {0}", "Couldn’t remember the account: {0}", exception.Message), InfoSeverity.Warning);
                _answered = true;
                Result = answer;
                return;
            }
        }

        Result = answer;
        Close();
    }

    /// <summary>The prompt the dialog shows.</summary>
    public CredentialPrompt Prompt => _prompt;
}
