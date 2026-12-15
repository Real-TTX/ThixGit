using System.Text.RegularExpressions;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>What a git/ssh askpass prompt asks for.</summary>
public enum CredentialPromptKind { Username, Password, Passphrase, HostKey, Other }

/// <summary>A prompt taken apart: the kind, and for https prompts the URL's scheme, host, port and user name.</summary>
public sealed record ParsedCredentialPrompt(CredentialPromptKind Kind, string? Scheme, string? Host, int? Port, string? UserName)
{
    public bool IsSecret => Kind is CredentialPromptKind.Password or CredentialPromptKind.Passphrase;

    /// <summary>An http(s) user name or password – the prompts a hosting account can answer.</summary>
    public bool IsHttp => Scheme is "https" or "http";
}

/// <summary>
/// Answers git's and ssh's credential prompts (askpass, docs/API.md §2). The app starts it once (<see cref="Start"/>): it opens the
/// <see cref="AskpassPipe"/> and sets <see cref="GitCli.AskpassEnvironment"/>, so every git call gets GIT_ASKPASS = SSH_ASKPASS = ThixGit's
/// own executable (SSH_ASKPASS_REQUIRE=force) and the pipe's name. A prompt is answered from a hosting account first (the account whose
/// address has the prompt's host, github.com for GitHub, gitlab.com for GitLab, with a token on this computer): the user name is the
/// account's user name, else "x-access-token" (GitHub) / "oauth2" (GitLab); the password is the token. Anything else – ssh passphrases,
/// host keys, hosts without an account – goes to the app's dialog (<see cref="PromptRequested"/>), except in the background
/// (<see cref="BeginBackground"/>, the auto fetch): then only accounts answer. Never logs an answer.
/// </summary>
public static partial class CredentialService
{
    private static readonly object Gate = new();
    private static readonly AsyncLocal<bool> Background = new();
    private static AskpassPipe? _pipe;

    /// <summary>Set by the app: shows the dialog for a prompt; null = cancelled.</summary>
    public static Func<CredentialPrompt, Task<string?>>? PromptRequested { get; set; }

    /// <summary>The pipe is open and git gets the askpass variables.</summary>
    public static bool IsStarted => _pipe is not null;

    /// <summary>
    /// Opens the pipe and gives git the askpass variables: <paramref name="executablePath"/> is ThixGit's executable (git runs it with the prompt
    /// as its only argument; Program recognises the call by THIXGIT_ASKPASS_PIPE). The app calls it at start-up; tests with their own path.
    /// </summary>
    public static void Start(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("The askpass program is missing.", nameof(executablePath));
        }

        lock (Gate)
        {
            StopLocked();
            var pipe = AskpassPipe.Start((prompt, interactive, cancellationToken) => AnswerAsync(prompt, interactive, cancellationToken));
            _pipe = pipe;
            GitCli.AskpassEnvironment = () => AskpassVariables(executablePath, pipe.Name, Background.Value);
        }

        Log.Info("askpass: listening");
    }

    public static void Stop()
    {
        lock (Gate)
        {
            StopLocked();
        }
    }

    private static void StopLocked()
    {
        if (_pipe is null)
        {
            return;
        }

        GitCli.AskpassEnvironment = null;
        _pipe.Dispose();
        _pipe = null;
    }

    /// <summary>
    /// While the returned scope lives (this async flow, e.g. the auto fetch), git's prompts are answered from accounts only – never a dialog;
    /// Git Credential Manager is told not to ask either (GCM_INTERACTIVE=never).
    /// </summary>
    public static IDisposable BeginBackground()
    {
        var before = Background.Value;
        Background.Value = true;
        return new Scope(() => Background.Value = before);
    }

    /// <summary>The variables of one git call.</summary>
    internal static IReadOnlyDictionary<string, string> AskpassVariables(string executablePath, string pipeName, bool background)
    {
        var variables = new Dictionary<string, string>
        {
            ["GIT_ASKPASS"] = executablePath,
            ["SSH_ASKPASS"] = executablePath,
            ["SSH_ASKPASS_REQUIRE"] = "force",
            [AskpassPipe.PipeVariable] = pipeName,
            [AskpassPipe.ModeVariable] = background ? AskpassPipe.BackgroundMode : AskpassPipe.InteractiveMode,
        };
        if (background)
        {
            variables["GCM_INTERACTIVE"] = "never";
        }

        return variables;
    }

    /// <summary>
    /// Answers a git/ssh askpass prompt ("Username for 'https://github.com': ", "Password for 'https://user@github.com': ", "Enter passphrase for
    /// key '…': "). From an account matching the host first; else asks the UI (PromptRequested) – null = cancel.
    /// </summary>
    public static Task<string?> AnswerAsync(string prompt, CancellationToken cancellationToken = default) =>
        AnswerAsync(prompt, allowDialog: true, cancellationToken);

    /// <summary>As <see cref="AnswerAsync(string, CancellationToken)"/>; <paramref name="allowDialog"/> false = accounts only (background).</summary>
    public static async Task<string?> AnswerAsync(string prompt, bool allowDialog, CancellationToken cancellationToken = default)
    {
        var parsed = Parse(prompt ?? "");
        if (parsed is { IsHttp: true, Kind: CredentialPromptKind.Username or CredentialPromptKind.Password, Host: { } host })
        {
            var account = FindAccount(host, parsed.Port, parsed.UserName);
            if (account is not null)
            {
                Log.Info($"askpass: {parsed.Kind} for {host} from the account \"{account.Value.Account.Name}\"");
                return parsed.Kind == CredentialPromptKind.Username ? UserNameFor(account.Value.Account) : account.Value.Token;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!allowDialog || PromptRequested is not { } ask)
        {
            Log.Info($"askpass: no answer for a {parsed.Kind} prompt{(parsed.Host is null ? "" : " for " + parsed.Host)}{(allowDialog ? "" : " (background)")}");
            return null;
        }

        return await ask(new CredentialPrompt((prompt ?? "").Trim(), parsed.Host, parsed.IsSecret, parsed.Kind == CredentialPromptKind.Passphrase));
    }

    // ---- prompts ---------------------------------------------------------------------------------------------------

    /// <summary>Takes a prompt of git (credential), ssh (passphrase, password, host key) or anything else apart.</summary>
    public static ParsedCredentialPrompt Parse(string prompt)
    {
        var text = (prompt ?? "").Trim();
        var http = HttpPrompt().Match(text);
        if (http.Success)
        {
            var kind = http.Groups["kind"].Value == "Username" ? CredentialPromptKind.Username : CredentialPromptKind.Password;
            if (!Uri.TryCreate(http.Groups["url"].Value, UriKind.Absolute, out var url))
            {
                return new ParsedCredentialPrompt(kind, null, null, null, null);
            }

            var user = url.UserInfo.Length == 0 ? null : Uri.UnescapeDataString(url.UserInfo.Split(':')[0]);
            return new ParsedCredentialPrompt(kind, url.Scheme.ToLowerInvariant(), url.Host.ToLowerInvariant(), url.IsDefaultPort ? null : url.Port, user);
        }

        if (text.StartsWith("Enter passphrase", StringComparison.OrdinalIgnoreCase))
        {
            return new ParsedCredentialPrompt(CredentialPromptKind.Passphrase, null, null, null, null);
        }

        if (text.Contains("continue connecting", StringComparison.OrdinalIgnoreCase))
        {
            var host = HostKeyHost().Match(text);
            return new ParsedCredentialPrompt(CredentialPromptKind.HostKey, "ssh", host.Success ? host.Groups["host"].Value.ToLowerInvariant() : null, null, null);
        }

        var ssh = SshPasswordPrompt().Match(text);
        if (ssh.Success)
        {
            return new ParsedCredentialPrompt(CredentialPromptKind.Password, "ssh", ssh.Groups["host"].Value.ToLowerInvariant(), null, ssh.Groups["user"].Value);
        }

        var secret = SecretWords().IsMatch(text);
        return new ParsedCredentialPrompt(secret ? CredentialPromptKind.Password : CredentialPromptKind.Other, null, null, null, null);
    }

    [GeneratedRegex(@"^(?<kind>Username|Password) for '(?<url>[^']+)'\s*:?\s*$")]
    private static partial Regex HttpPrompt();

    [GeneratedRegex(@"authenticity of host '(?<host>[^' (]+)")]
    private static partial Regex HostKeyHost();

    [GeneratedRegex(@"^(?<user>[^@\s']+)@(?<host>[^'\s]+)'s password:")]
    private static partial Regex SshPasswordPrompt();

    [GeneratedRegex(@"password|passphrase|\bPIN\b|token", RegexOptions.IgnoreCase)]
    private static partial Regex SecretWords();

    // ---- accounts --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The account for a host (and port) with a token on this computer; with a user name in the URL the account answering that name first.
    /// </summary>
    internal static (HostingAccount Account, string Token)? FindAccount(string host, int? port, string? userName)
    {
        var candidates = new List<(HostingAccount Account, string Token)>();
        foreach (var account in ThixGitStore.Load<HostingAccount>())
        {
            if (!HostMatches(account, host, port))
            {
                continue;
            }

            var token = SecretService.Read(HostingAccount.SecretKeyOf(account.Id));
            if (!string.IsNullOrEmpty(token))
            {
                candidates.Add((account, token));
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        if (userName is { Length: > 0 })
        {
            foreach (var candidate in candidates)
            {
                if (string.Equals(UserNameFor(candidate.Account), userName, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }

        return candidates.OrderBy(candidate => candidate.Account.Name, StringComparer.CurrentCultureIgnoreCase).First();
    }

    /// <summary>The user name git sends with the token: the account's, else what the hoster takes for tokens.</summary>
    public static string UserNameFor(HostingAccount account) =>
        !string.IsNullOrWhiteSpace(account.UserName)
            ? account.UserName.Trim()
            : account.Kind switch
            {
                HostingKind.GitHub => "x-access-token",
                HostingKind.GitLab => "oauth2",
                _ => "git",
            };

    private static bool HostMatches(HostingAccount account, string host, int? port)
    {
        var (accountHost, accountPort) = HostOf(account);
        if (accountHost is null || !string.Equals(accountHost, host, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return accountPort is null || port is null || accountPort == port;
    }

    /// <summary>The host (and a non-default port) of an account: its address, github.com / gitlab.com when empty.</summary>
    internal static (string? Host, int? Port) HostOf(HostingAccount account)
    {
        var address = account.BaseUrl?.Trim() ?? "";
        if (address.Length == 0)
        {
            return account.Kind switch
            {
                HostingKind.GitHub => ("github.com", null),
                HostingKind.GitLab => ("gitlab.com", null),
                _ => (null, null),
            };
        }

        if (!address.Contains("://", StringComparison.Ordinal))
        {
            address = "https://" + address;
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out var url))
        {
            return (null, null);
        }

        var host = url.Host.ToLowerInvariant();
        if (account.Kind == HostingKind.GitHub && host == "api.github.com")
        {
            host = "github.com";
        }

        return (host, url.IsDefaultPort ? null : url.Port);
    }

    private sealed class Scope(Action end) : IDisposable
    {
        private Action? _end = end;

        public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
    }
}
