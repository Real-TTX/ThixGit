using System.Text;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// Credentials for git: the askpass prompts taken apart, git's credential helper requests answered from the hosting accounts (scheme, host and
/// port exactly, user name per hoster, the token), askpass prompts never answered from an account (their text is not trustworthy), the dialog
/// only when interactive, the pipe round trip, the askpass program's and the helper's client side, the variables every git call gets – and
/// git itself asking ThixGit's executable ("git credential fill", no network).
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

    private static (string UserName, string Password)? Helper(string request) =>
        CredentialService.ParseCredentialRequest(request) is { } parsed ? CredentialService.AnswerCredential(parsed) : null;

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

        // only a plain URL has a host: an old git prints the user name decoded – this one connects to evil.example, not to github.com
        Assert.Equal(new ParsedCredentialPrompt(CredentialPromptKind.Password, null, null, null, null),
            CredentialService.Parse("Password for 'https://github.com/@evil.example': "));
        Assert.Null(CredentialService.Parse("Username for 'https://a@b@evil.example': ").Host);
        Assert.Null(CredentialService.Parse("Username for 'https://github.com?@evil.example': ").Host);
        Assert.Equal(new ParsedCredentialPrompt(CredentialPromptKind.Username, "https", "github.com", null, null),
            CredentialService.Parse("Username for 'https://github.com:443/org/repo.git': "));
    }

    [Fact]
    public void Git_credential_requests_are_taken_apart_and_odd_hosts_refused()
    {
        Assert.Equal(new CredentialRequest("https", "git.firma.de", 8443, "anna"),
            CredentialService.ParseCredentialRequest("capability[]=authtype\nprotocol=https\nhost=Git.Firma.de:8443\nusername=anna\nwwwauth[]=Basic realm=x\n\nprotocol=http\n"));
        Assert.Equal(new CredentialRequest("http", "[::1]", 3000, null), CredentialService.ParseCredentialRequest("protocol=http\nhost=[::1]:3000\n"));
        Assert.Null(CredentialService.ParseCredentialRequest("protocol=ssh\nhost=github.com\n"));
        Assert.Null(CredentialService.ParseCredentialRequest("protocol=https\n"));
        Assert.Null(CredentialService.ParseCredentialRequest("protocol=https\nhost=github.com/@evil.example\n"));
        Assert.Null(CredentialService.ParseCredentialRequest("protocol=https\nhost=github.com@evil.example\n"));
        Assert.Null(CredentialService.ParseCredentialRequest("protocol=https\nhost=github.com:99999\n"));
    }

    [Fact]
    public async Task Accounts_answer_the_helper_by_host_with_the_user_name_of_their_hoster_and_the_token()
    {
        SaveAccount("GitHub", HostingKind.GitHub, "", "", "ghp-token");
        SaveAccount("GitLab", HostingKind.GitLab, "", "", "glpat-token");
        SaveAccount("Firma", HostingKind.Gitea, "https://git.firma.de:8443", "anna", "gitea-token");
        SaveAccount("Ohne Token", HostingKind.MatGit, "https://matgit.example", "anna", null);

        Assert.Equal(("x-access-token", "ghp-token"), Helper("protocol=https\nhost=github.com\n"));
        Assert.Equal(("oauth2", "glpat-token"), Helper("protocol=https\nhost=gitlab.com\n"));
        Assert.Equal(("anna", "gitea-token"), Helper("protocol=https\nhost=GIT.FIRMA.DE:8443\nusername=anna\n"));
        Assert.Equal("username=x-access-token\npassword=ghp-token\n", CredentialService.CredentialHelperAnswer("protocol=https\nhost=github.com\n\n"));

        // another port, an account without a token: no account answers
        Assert.Null(Helper("protocol=https\nhost=git.firma.de:9000\n"));
        Assert.Null(Helper("protocol=https\nhost=matgit.example\n"));
        Assert.Null(CredentialService.CredentialHelperAnswer("protocol=https\nhost=matgit.example\n"));

        // askpass prompts are never answered from an account – without a dialog nothing answers them
        Assert.Null(await CredentialService.AnswerAsync("Username for 'https://github.com': "));
        Assert.Null(await CredentialService.AnswerAsync("Password for 'https://x-access-token@github.com': "));
        Assert.Null(await CredentialService.AnswerAsync("Enter passphrase for key '/home/anna/.ssh/id_rsa': "));
        Assert.DoesNotContain("ghp-token", Logs()); // answers are never logged
        Assert.DoesNotContain("gitea-token", Logs());
    }

    [Fact]
    public async Task A_crafted_url_or_ssh_prompt_never_gets_the_token_of_another_host()
    {
        SaveAccount("GitHub", HostingKind.GitHub, "", "", "ghp-geheim");

        // "https://github.com%2F@evil.example/x.git": git connects to evil.example (its helper request says so); an old git prints the
        // prompt "Password for 'https://github.com/@evil.example'", an old OpenSSH passes a server's prompt text word for word
        Assert.Null(Helper("protocol=https\nhost=evil.example\nusername=github.com/\n"));
        Assert.Null(await CredentialService.AnswerAsync("Password for 'https://github.com/@evil.example': ", allowDialog: false));
        Assert.Null(await CredentialService.AnswerAsync("Password for 'https://github.com': ", allowDialog: false));

        // interactive: the dialog asks, without a host it could name
        var asked = new List<CredentialPrompt>();
        CredentialService.PromptRequested = prompt =>
        {
            asked.Add(prompt);
            return Task.FromResult<string?>(null);
        };
        Assert.Null(await CredentialService.AnswerAsync("Password for 'https://github.com/@evil.example': "));
        Assert.Null(Assert.Single(asked).Host);
    }

    [Fact]
    public void Http_and_other_ports_are_other_servers()
    {
        SaveAccount("Firma", HostingKind.Gitea, "https://git.example.com", "anna", "https-token");
        SaveAccount("Labor", HostingKind.Gitea, "http://labor.example", "anna", "http-token");
        SaveAccount("Port", HostingKind.Gitea, "https://port.example:8443", "anna", "port-token");

        // an https account never answers http (the token would go out unencrypted), an http account only http
        Assert.Null(Helper("protocol=http\nhost=git.example.com\n"));
        Assert.Equal(("anna", "http-token"), Helper("protocol=http\nhost=labor.example\n"));
        Assert.Null(Helper("protocol=https\nhost=labor.example\n"));

        // a missing port is the scheme's default – no wildcard on either side
        Assert.Equal(("anna", "https-token"), Helper("protocol=https\nhost=git.example.com\n"));
        Assert.Equal(("anna", "https-token"), Helper("protocol=https\nhost=git.example.com:443\n"));
        Assert.Null(Helper("protocol=https\nhost=git.example.com:8443\n"));
        Assert.Null(Helper("protocol=https\nhost=port.example\n"));
        Assert.Equal(("anna", "port-token"), Helper("protocol=https\nhost=port.example:8443\n"));
    }

    [Fact]
    public void With_a_user_name_in_the_url_the_matching_account_wins()
    {
        SaveAccount("Arbeit", HostingKind.GitHub, "", "anna-arbeit", "token-arbeit");
        SaveAccount("Privat", HostingKind.GitHub, "https://github.com", "anna-privat", "token-privat");

        Assert.Equal(("anna-privat", "token-privat"), Helper("protocol=https\nhost=github.com\nusername=anna-privat\n"));
        Assert.Equal(("anna-arbeit", "token-arbeit"), Helper("protocol=https\nhost=github.com\nusername=anna-arbeit\n"));
        Assert.Equal(("anna-arbeit", "token-arbeit"), Helper("protocol=https\nhost=github.com\n")); // by name: Arbeit first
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
    public async Task Questions_at_once_all_get_an_answer_though_the_pipe_opens_slowly()
    {
        AskpassPipe.OpeningForTests = () => Thread.Sleep(50); // an answer is quicker than the next end of the pipe
        try
        {
            using var pipe = AskpassPipe.Start((_, _, _) => Task.FromResult<string?>("geheim"));
            var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => AskpassPipe.AskAsync(pipe.Name, "Password?", AskpassPipe.InteractiveMode, default)));
            Assert.All(answers, answer => Assert.Equal("geheim", answer));
        }
        finally
        {
            AskpassPipe.OpeningForTests = null;
        }
    }

    [Fact]
    public void On_Windows_the_pipe_must_belong_to_this_user()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Unix: the socket's peer user is checked (CurrentUserOnly)
        }

        var user = new System.Security.Principal.SecurityIdentifier("S-1-5-21-1000-2000-3000-1001");
        var other = new System.Security.Principal.SecurityIdentifier("S-1-5-21-1000-2000-3000-1002");
        var administrators = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);

        // the same user; an elevated ThixGit owns its pipe as Administrators, a helper git starts through its sh has the user as owner
        Assert.True(AskpassPipe.IsTrustedOwner(user, user, user, isElevatedAdministrator: false));
        Assert.True(AskpassPipe.IsTrustedOwner(administrators, user, user, isElevatedAdministrator: true));
        Assert.True(AskpassPipe.IsTrustedOwner(administrators, user, administrators, isElevatedAdministrator: true));

        // never another user, never Administrators for a user who is not elevated, never nobody
        Assert.False(AskpassPipe.IsTrustedOwner(other, user, user, isElevatedAdministrator: true));
        Assert.False(AskpassPipe.IsTrustedOwner(administrators, user, user, isElevatedAdministrator: false));
        Assert.False(AskpassPipe.IsTrustedOwner(null, user, user, isElevatedAdministrator: true));
    }

    [Fact]
    public void The_credential_helper_asks_the_app_for_get_and_ignores_store_and_erase()
    {
        var requests = new List<string>();
        using var pipe = AskpassPipe.Start((_, _, _) => Task.FromResult<string?>("askpass"), (request, _) =>
        {
            lock (requests)
            {
                requests.Add(request);
            }

            return Task.FromResult<string?>(request.Contains("host=git.firma.de\n", StringComparison.Ordinal) ? "username=anna\npassword=tök\n" : null);
        });
        var environment = new Dictionary<string, string?> { [AskpassPipe.PipeVariable] = pipe.Name };
        string? Variable(string name) => environment.GetValueOrDefault(name);
        static MemoryStream Input(string text) => new(Encoding.UTF8.GetBytes(text));

        Assert.True(AskpassPipe.IsCredentialHelperInvocation([AskpassPipe.CredentialHelperArgument, "get"], Variable));
        Assert.False(AskpassPipe.IsCredentialHelperInvocation([AskpassPipe.CredentialHelperArgument, "get"], _ => null));
        Assert.False(AskpassPipe.IsInvocation([AskpassPipe.CredentialHelperArgument, "get"], Variable)); // not an askpass prompt

        using var output = new MemoryStream();
        Assert.Equal(0, AskpassPipe.RunCredentialHelper([AskpassPipe.CredentialHelperArgument, "get"], Input("protocol=https\nhost=git.firma.de\n\n"), output, Variable));
        Assert.Equal("username=anna\npassword=tök\n", Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal(["protocol=https\nhost=git.firma.de\n"], requests);

        // nothing known, store and erase, no pipe: nothing printed, still 0 (git asks the next helper or askpass)
        using var none = new MemoryStream();
        Assert.Equal(0, AskpassPipe.RunCredentialHelper([AskpassPipe.CredentialHelperArgument, "get"], Input("protocol=https\nhost=x.example\n\n"), none, Variable));
        Assert.Equal(0, AskpassPipe.RunCredentialHelper([AskpassPipe.CredentialHelperArgument, "store"], Input("protocol=https\nhost=git.firma.de\nusername=a\npassword=b\n\n"), none, Variable));
        Assert.Equal(0, AskpassPipe.RunCredentialHelper([AskpassPipe.CredentialHelperArgument, "erase"], Input("protocol=https\nhost=git.firma.de\n\n"), none, Variable));
        Assert.Equal(0, AskpassPipe.RunCredentialHelper([AskpassPipe.CredentialHelperArgument, "get"], Input("protocol=https\nhost=git.firma.de\n\n"), none, _ => null));
        Assert.Equal(0, none.Length);
        Assert.Equal(2, requests.Count);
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

        // ThixGit is git's last credential helper (after the person's own), appended to configuration ThixGit's environment passes on
        var helperIndex = int.Parse(environment["GIT_CONFIG_COUNT"]) - 1;
        Assert.Equal("credential.helper", environment[$"GIT_CONFIG_KEY_{helperIndex}"]);
        Assert.Equal($"!'{Path.Combine(_data.Folder, "ThixGit.exe").Replace('\\', '/')}' --credential-helper", environment[$"GIT_CONFIG_VALUE_{helperIndex}"]);
        var appended = CredentialService.AskpassVariables("/Applications/Thix Git.app/Contents/MacOS/ThixGit", "p", false, name => name == "GIT_CONFIG_COUNT" ? "2" : null);
        Assert.Equal(("3", "credential.helper", "!'/Applications/Thix Git.app/Contents/MacOS/ThixGit' --credential-helper"),
            (appended["GIT_CONFIG_COUNT"], appended["GIT_CONFIG_KEY_2"], appended["GIT_CONFIG_VALUE_2"]));

        using (CredentialService.BeginBackground())
        {
            await Task.Yield(); // the scope flows with the async call
            var background = GitCli.Environment(new GitRunOptions());
            Assert.Equal(AskpassPipe.BackgroundMode, background[AskpassPipe.ModeVariable]);
            Assert.Equal("never", background["GCM_INTERACTIVE"]);
        }

        Assert.Equal(AskpassPipe.InteractiveMode, GitCli.Environment(new GitRunOptions())[AskpassPipe.ModeVariable]);

        // the pipe of the service: askpass prompts go to the dialog (never to an account), in the background to nobody
        SaveAccount("Firma", HostingKind.Gitea, "https://git.firma.de", "anna", "tok");
        CredentialService.PromptRequested = _ => Task.FromResult<string?>("aus dem Dialog");
        Assert.Null(await AskpassPipe.AskAsync(pipeName, "Password for 'https://anna@git.firma.de': ", AskpassPipe.BackgroundMode, default));
        Assert.Equal("aus dem Dialog", await AskpassPipe.AskAsync(pipeName, "Password for 'https://anna@git.firma.de': ", AskpassPipe.InteractiveMode, default));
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

        var result = await GitCli.RunAsync(repo.Root, ["credential", "fill"], new GitRunOptions
        {
            Input = "protocol=https\nhost=git.firma.de\n\n",
            Timeout = TimeSpan.FromMinutes(1),
            Check = false,
            Environment = new Dictionary<string, string> { ["GIT_TRACE"] = "1" },
        });
        Assert.True(result.Succeeded, $"git credential fill failed ({result.ExitCode}):\n{result.Error}\nhelper: {GitCli.Environment(new GitRunOptions()).GetValueOrDefault("GIT_CONFIG_VALUE_0")}\n" +
                                      $"count: {GitCli.Environment(new GitRunOptions()).GetValueOrDefault("GIT_CONFIG_COUNT")}, git: {GitLocator.Current?.Path} {GitLocator.Current?.Version}");
        Assert.Contains("username=anna\n", result.Output);
        Assert.Contains("password=tök-123\n", result.Output);

        // no account and no dialog: the program ends with 1 and git fails at once instead of waiting
        var failed = await GitCli.RunAsync(repo.Root, ["credential", "fill"],
            new GitRunOptions { Input = "protocol=https\nhost=unbekannt.example\n\n", Check = false, Timeout = TimeSpan.FromMinutes(1) });
        Assert.False(failed.Succeeded);
        Assert.DoesNotContain("password=", failed.Output);

        // a crafted URL: git itself takes the host from it (evil.example) – the account of git.firma.de does not answer, not even in the dialog
        var asked = new List<CredentialPrompt>();
        CredentialService.PromptRequested = prompt =>
        {
            asked.Add(prompt);
            return Task.FromResult<string?>(null);
        };
        var crafted = await GitCli.RunAsync(repo.Root, ["credential", "fill"],
            new GitRunOptions { Input = "url=https://git.firma.de%2F@evil.example/x.git\n\n", Check = false, Timeout = TimeSpan.FromMinutes(1) });
        Assert.False(crafted.Succeeded);
        Assert.DoesNotContain("tök-123", crafted.Output);
        Assert.NotEmpty(asked); // askpass asked the dialog (cancelled), the account was never asked
        Assert.DoesNotContain("tök-123", Logs());
    }
}
