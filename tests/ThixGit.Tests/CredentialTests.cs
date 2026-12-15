using System.Text;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// Credentials for git: the askpass prompts taken apart, answers from the hosting accounts (host and port, user name per hoster, the token),
/// the dialog only when interactive, the pipe round trip, the askpass program's client side, the variables every git call gets – and git
/// itself asking ThixGit's executable ("git credential fill", no network).
/// </summary>
public sealed class CredentialTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        CredentialService.Stop();
        CredentialService.PromptRequested = null;
        _data.Dispose();
    }

    private static HostingAccount SaveAccount(string name, HostingKind kind, string baseUrl, string userName, string? token)
    {
        var account = new HostingAccount { Id = Guid.NewGuid(), Name = name, Kind = kind, BaseUrl = baseUrl, UserName = userName };
        ThixGitStore.Save(account);
        if (token is not null)
        {
            SecretService.Save(HostingAccount.SecretKeyOf(account.Id), token);
        }

        return account;
    }

    private static string Logs() =>
        Directory.Exists(AppPaths.LogDirectory) ? string.Concat(Directory.GetFiles(AppPaths.LogDirectory).Select(File.ReadAllText)) : "";

    [Fact]
    public void Prompts_of_git_and_ssh_are_taken_apart()
    {
        Assert.Equal(new ParsedCredentialPrompt(CredentialPromptKind.Username, "https", "github.com", null, null),
            CredentialService.Parse("Username for 'https://github.com': "));
        Assert.Equal(new ParsedCredentialPrompt(CredentialPromptKind.Password, "https", "git.firma.de", 8443, "anna"),
            CredentialService.Parse("Password for 'https://anna@git.firma.de:8443': "));
        var passphrase = CredentialService.Parse("Enter passphrase for key '/Users/anna/.ssh/id_ed25519': ");
        Assert.Equal((CredentialPromptKind.Passphrase, true), (passphrase.Kind, passphrase.IsSecret));
        var hostKey = CredentialService.Parse("The authenticity of host 'github.com (140.82.121.4)' can't be established.\nED25519 key fingerprint is SHA256:x.\n" +
                                              "Are you sure you want to continue connecting (yes/no/[fingerprint])? ");
        Assert.Equal((CredentialPromptKind.HostKey, "github.com", false), (hostKey.Kind, hostKey.Host, hostKey.IsSecret));
        Assert.Equal(new ParsedCredentialPrompt(CredentialPromptKind.Password, "ssh", "server", null, "git"), CredentialService.Parse("git@server's password: "));
        Assert.Equal(CredentialPromptKind.Password, CredentialService.Parse("Enter PIN for authenticator: ").Kind);
        Assert.Equal(CredentialPromptKind.Other, CredentialService.Parse("Irgendwas?").Kind);
    }

    [Fact]
    public async Task Accounts_answer_by_host_with_the_user_name_of_their_hoster_and_the_token()
    {
        SaveAccount("GitHub", HostingKind.GitHub, "", "", "ghp-token");
        SaveAccount("GitLab", HostingKind.GitLab, "", "", "glpat-token");
        SaveAccount("Firma", HostingKind.Gitea, "https://git.firma.de:8443", "anna", "gitea-token");
        SaveAccount("Ohne Token", HostingKind.MatGit, "https://matgit.example", "anna", null);

        Assert.Equal("x-access-token", await CredentialService.AnswerAsync("Username for 'https://github.com': "));
        Assert.Equal("ghp-token", await CredentialService.AnswerAsync("Password for 'https://x-access-token@github.com': "));
        Assert.Equal("oauth2", await CredentialService.AnswerAsync("Username for 'https://gitlab.com': "));
        Assert.Equal("glpat-token", await CredentialService.AnswerAsync("Password for 'https://oauth2@gitlab.com': "));
        Assert.Equal("anna", await CredentialService.AnswerAsync("Username for 'https://git.firma.de:8443': "));
        Assert.Equal("gitea-token", await CredentialService.AnswerAsync("Password for 'https://anna@GIT.FIRMA.DE:8443': "));

        // another port, an account without a token, ssh: no account answers – and without a dialog nothing does
        Assert.Null(await CredentialService.AnswerAsync("Username for 'https://git.firma.de:9000': "));
        Assert.Null(await CredentialService.AnswerAsync("Username for 'https://matgit.example': "));
        Assert.Null(await CredentialService.AnswerAsync("Enter passphrase for key '/home/anna/.ssh/id_rsa': "));
        Assert.DoesNotContain("ghp-token", Logs()); // answers are never logged
        Assert.DoesNotContain("gitea-token", Logs());
    }

    [Fact]
    public async Task With_a_user_name_in_the_url_the_matching_account_wins()
    {
        SaveAccount("Arbeit", HostingKind.GitHub, "", "anna-arbeit", "token-arbeit");
        SaveAccount("Privat", HostingKind.GitHub, "https://github.com", "anna-privat", "token-privat");

        Assert.Equal("token-privat", await CredentialService.AnswerAsync("Password for 'https://anna-privat@github.com': "));
        Assert.Equal("token-arbeit", await CredentialService.AnswerAsync("Password for 'https://anna-arbeit@github.com': "));
        Assert.Equal("anna-arbeit", await CredentialService.AnswerAsync("Username for 'https://github.com': ")); // by name: Arbeit first
    }

    [Fact]
    public async Task The_dialog_asks_only_when_interactive()
    {
        var asked = new List<CredentialPrompt>();
        CredentialService.PromptRequested = prompt =>
        {
            asked.Add(prompt);
            return Task.FromResult<string?>(prompt.IsSecret ? "geheim" : "yes");
        };

        Assert.Equal("geheim", await CredentialService.AnswerAsync("Enter passphrase for key '/k': "));
        Assert.Equal("yes", await CredentialService.AnswerAsync("Are you sure you want to continue connecting (yes/no/[fingerprint])? "));
        Assert.Equal("geheim", await CredentialService.AnswerAsync("Password for 'https://anna@unbekannt.example': "));
        Assert.Equal([(true, true, null), (false, false, null), (true, false, "unbekannt.example")],
            asked.Select(prompt => (prompt.IsSecret, prompt.IsPassphrase, prompt.Host)));

        Assert.Null(await CredentialService.AnswerAsync("Enter passphrase for key '/k': ", allowDialog: false));
        Assert.Equal(3, asked.Count);
    }

    [Fact]
    public async Task The_pipe_carries_one_question_and_its_answer()
    {
        var questions = new List<(string Prompt, bool Interactive)>();
        using var pipe = AskpassPipe.Start((prompt, interactive, _) =>
        {
            lock (questions)
            {
                questions.Add((prompt, interactive));
            }

            return Task.FromResult(prompt.StartsWith("Password", StringComparison.Ordinal) ? "pässwort ✓" : null);
        });

        Assert.Equal("pässwort ✓", await AskpassPipe.AskAsync(pipe.Name, "Password for 'https://x@host': ", AskpassPipe.InteractiveMode, default));
        Assert.Null(await AskpassPipe.AskAsync(pipe.Name, "Username for 'https://host': ", AskpassPipe.BackgroundMode, default));
        var parallel = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => AskpassPipe.AskAsync(pipe.Name, "Password?", AskpassPipe.InteractiveMode, default)));
        Assert.All(parallel, answer => Assert.Equal("pässwort ✓", answer));
        Assert.Contains(("Username for 'https://host': ", false), questions);
        Assert.Contains(("Password for 'https://x@host': ", true), questions);
    }

    [Fact]
    public void The_askpass_program_prints_the_answer_or_ends_with_1()
    {
        using var pipe = AskpassPipe.Start((prompt, _, _) => Task.FromResult<string?>(prompt == "Password for 'https://h': " ? "tok" : null));
        var environment = new Dictionary<string, string?> { [AskpassPipe.PipeVariable] = pipe.Name };
        string? Variable(string name) => environment.GetValueOrDefault(name);

        Assert.True(AskpassPipe.IsInvocation(["Password for 'https://h': "], Variable));
        Assert.True(AskpassPipe.IsInvocation([AskpassPipe.Argument, "x"], Variable));
        Assert.False(AskpassPipe.IsInvocation(["--sequence-editor", "plan", "todo"], Variable)); // the same environment, another job
        Assert.False(AskpassPipe.IsInvocation([], Variable));
        Assert.False(AskpassPipe.IsInvocation(["Password for 'https://h': "], _ => null));

        using var output = new MemoryStream();
        Assert.Equal(0, AskpassPipe.RunClient(["Password for 'https://h': "], output, Variable));
        Assert.Equal("tok\n", Encoding.UTF8.GetString(output.ToArray()));

        using var none = new MemoryStream();
        Assert.Equal(1, AskpassPipe.RunClient([AskpassPipe.Argument, "Username", "for", "'https://h':"], none, Variable));
        Assert.Equal(0, none.Length);
        Assert.Equal(1, AskpassPipe.RunClient(["Password for 'https://h': "], none, _ => null));
        environment[AskpassPipe.PipeVariable] = "thixgit-gibts-nicht-" + Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(1, AskpassPipe.RunClient(["Password for 'https://h': "], none, Variable));
    }

    [Fact]
    public async Task Every_git_call_gets_the_askpass_variables_and_the_background_mode()
    {
        Assert.False(GitCli.Environment(new GitRunOptions()).ContainsKey("GIT_ASKPASS"));
        CredentialService.Start(Path.Combine(_data.Folder, "ThixGit.exe"));
        Assert.True(CredentialService.IsStarted);

        var environment = GitCli.Environment(new GitRunOptions());
        Assert.Equal(Path.Combine(_data.Folder, "ThixGit.exe"), environment["GIT_ASKPASS"]);
        Assert.Equal(environment["GIT_ASKPASS"], environment["SSH_ASKPASS"]);
        Assert.Equal("force", environment["SSH_ASKPASS_REQUIRE"]);
        Assert.Equal("0", environment["GIT_TERMINAL_PROMPT"]);
        Assert.Equal(AskpassPipe.InteractiveMode, environment[AskpassPipe.ModeVariable]);
        Assert.False(environment.ContainsKey("GCM_INTERACTIVE"));
        var pipeName = environment[AskpassPipe.PipeVariable];

        using (CredentialService.BeginBackground())
        {
            await Task.Yield(); // the scope flows with the async call
            var background = GitCli.Environment(new GitRunOptions());
            Assert.Equal(AskpassPipe.BackgroundMode, background[AskpassPipe.ModeVariable]);
            Assert.Equal("never", background["GCM_INTERACTIVE"]);
        }

        Assert.Equal(AskpassPipe.InteractiveMode, GitCli.Environment(new GitRunOptions())[AskpassPipe.ModeVariable]);

        // the pipe of the service answers from the accounts; in the background without a dialog
        SaveAccount("Firma", HostingKind.Gitea, "https://git.firma.de", "anna", "tok");
        CredentialService.PromptRequested = _ => Task.FromResult<string?>("aus dem Dialog");
        Assert.Equal("tok", await AskpassPipe.AskAsync(pipeName, "Password for 'https://anna@git.firma.de': ", AskpassPipe.BackgroundMode, default));
        Assert.Null(await AskpassPipe.AskAsync(pipeName, "Enter passphrase for key '/k': ", AskpassPipe.BackgroundMode, default));
        Assert.Equal("aus dem Dialog", await AskpassPipe.AskAsync(pipeName, "Enter passphrase for key '/k': ", AskpassPipe.InteractiveMode, default));

        CredentialService.Stop();
        Assert.False(GitCli.Environment(new GitRunOptions()).ContainsKey("GIT_ASKPASS"));
    }

    [Fact]
    public async Task Git_asks_ThixGits_executable_which_answers_through_the_pipe()
    {
        var executable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ThixGit.exe" : "ThixGit");
        if (!File.Exists(executable))
        {
            return; // the app host is not next to the tests on this platform: the client is covered above
        }

        using var repo = new TestRepo();
        SaveAccount("Firma", HostingKind.Gitea, "https://git.firma.de", "anna", "tök-123");
        CredentialService.Start(executable);

        var result = await GitCli.RunAsync(repo.Root, ["credential", "fill"], new GitRunOptions { Input = "protocol=https\nhost=git.firma.de\n\n", Timeout = TimeSpan.FromMinutes(1) });
        Assert.Contains("username=anna\n", result.Output);
        Assert.Contains("password=tök-123\n", result.Output);

        // no account and no dialog: the program ends with 1 and git fails at once instead of waiting
        var failed = await GitCli.RunAsync(repo.Root, ["credential", "fill"],
            new GitRunOptions { Input = "protocol=https\nhost=unbekannt.example\n\n", Check = false, Timeout = TimeSpan.FromMinutes(1) });
        Assert.False(failed.Succeeded);
        Assert.DoesNotContain("password=", failed.Output);
        Assert.DoesNotContain("tök-123", Logs());
    }
}
