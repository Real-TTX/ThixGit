using ThixGit.Core.Infrastructure;
using ThixGit.Core.Infrastructure.Hosting;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// The accounts at hosters (synced with MatCloud – without the token). The token lives only in <see cref="SecretService"/> under
/// <see cref="HostingAccount.SecretKeyOf"/> on the computer it was typed on; it is never in a record, a sync item or the log. Writes check
/// <see cref="AccessPolicy.EnsureConfigurationEditable"/>, <see cref="TestAsync"/> checks <see cref="AccessPolicy.EnsureNetworkAllowed"/>.
/// </summary>
public static class AccountService
{
    public const int MaxNameLength = 100;
    public const int MaxTokenLength = 4000;

    public static IReadOnlyList<HostingAccount> List() => ThixGitStore.Load<HostingAccount>();

    public static HostingAccount? Get(Guid id) => ThixGitStore.Find<HostingAccount>(id);

    public static bool HasToken(HostingAccount a) => SecretService.Has(a.SecretKey);

    /// <summary>The token on this computer (null: none here – "Token fehlt auf diesem Computer"). Never log it.</summary>
    public static string? Token(HostingAccount a) => SecretService.Read(a.SecretKey);

    public static AccountInput ToInput(HostingAccount a) => new()
    {
        Name = a.Name,
        Kind = a.Kind,
        BaseUrl = a.BaseUrl,
        UserName = a.UserName,
        Token = null,
    };

    /// <summary>The address a kind has without asking: https://github.com, https://gitlab.com; "" for Gitea and MatGit (they need one).</summary>
    public static string DefaultBaseUrl(HostingKind kind) => kind switch
    {
        HostingKind.GitHub => "https://github.com",
        HostingKind.GitLab => "https://gitlab.com",
        _ => "",
    };

    /// <summary>The API address of the account (GitHub: api.github.com or &lt;base&gt;/api/v3; GitLab /api/v4; Gitea/MatGit /api/v1).</summary>
    public static string ApiBaseUrl(HostingAccount a) => HostingClients.ApiBaseUrl(a);

    /// <summary>
    /// The account whose address has this host (github.com for GitHub without an address). Several: the one with a token on this computer, then
    /// the first by name. A port in <paramref name="host"/> ("git.example.com:3000") must match when the account names one.
    /// </summary>
    public static HostingAccount? ForHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        var (hostName, port) = SplitHost(host.Trim().ToLowerInvariant());
        if (hostName == "ssh.github.com")
        {
            hostName = "github.com";
        }

        var candidates = List()
            .Select(account => (Account: account, Uri: BaseUri(account)))
            .Where(entry => entry.Uri is not null && entry.Uri.Host.Equals(hostName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (port is not null && candidates.Any(entry => !entry.Uri!.IsDefaultPort && entry.Uri.Port == port))
        {
            candidates = candidates.Where(entry => !entry.Uri!.IsDefaultPort && entry.Uri.Port == port).ToList();
        }

        return candidates.Select(entry => entry.Account).OrderByDescending(HasToken).FirstOrDefault();
    }

    public static HostingAccount Create(AccountInput input)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var valid = Validate(input);
        var account = DataWrites.Save(Apply(new HostingAccount(), valid));
        StoreToken(account, valid.Token);
        Log.Info($"Account {account.Id} ({account.Kind}) created");
        return account;
    }

    /// <summary>Changes the account; <see cref="AccountInput.Token"/> null keeps the token, "" removes it.</summary>
    public static HostingAccount Update(Guid id, AccountInput input)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = Get(id) ?? throw NotFound();
        var valid = Validate(input);
        var account = DataWrites.Save(Apply(current, valid));
        StoreToken(account, valid.Token);
        return account;
    }

    /// <summary>Deletes the account (on every computer of the account) and forgets its token here.</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (Get(id) is { } account)
        {
            DataWrites.Delete(account);
            Log.Info($"Account {id} deleted");
        }

        SecretService.Forget(HostingAccount.SecretKeyOf(id));
    }

    /// <summary>Asks the hoster who the token belongs to: "Angemeldet als …" or a BusinessException (token refused, address wrong, offline).</summary>
    public static async Task<string> TestAsync(Guid id, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        var account = Get(id) ?? throw NotFound();
        var token = Token(account) ?? throw new BusinessException("Auf diesem Computer ist für dieses Konto kein Token gespeichert.", nameof(AccountInput.Token));
        HostingUser user;
        try
        {
            user = await HostingClients.Create(account, token).CurrentUserAsync(cancellationToken);
        }
        catch (HostingException exception)
        {
            throw new BusinessException(exception.Message, exception.IsUnauthorized ? nameof(AccountInput.Token) : exception.IsNotFound ? nameof(AccountInput.BaseUrl) : null);
        }

        if (user.Login.Length == 0)
        {
            throw new BusinessException("Der Hoster hat keinen Benutzer genannt (ist die Adresse richtig?).", nameof(AccountInput.BaseUrl));
        }

        return user.Name.Length > 0 && user.Name != user.Login ? $"Angemeldet als {user.Name} ({user.Login})" : $"Angemeldet als {user.Login}";
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    /// <summary>The address as it is kept: http(s) ("https://" when missing), lower-case host, no trailing slash, no query, no user.</summary>
    public static string NormalizeBaseUrl(string baseUrl, HostingKind kind)
    {
        var text = (baseUrl ?? "").Trim();
        if (text.Length == 0)
        {
            var fallback = DefaultBaseUrl(kind);
            return fallback.Length > 0
                ? fallback
                : throw new BusinessException("Bitte gib die Adresse des Servers ein (z. B. https://git.example.com).", nameof(AccountInput.BaseUrl));
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || uri.Host.Length == 0)
        {
            throw new BusinessException("Das ist keine gültige Adresse (z. B. https://git.example.com).", nameof(AccountInput.BaseUrl));
        }

        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw new BusinessException("Bitte nur die Adresse des Servers angeben – ohne Benutzer, Passwort oder Parameter.", nameof(AccountInput.BaseUrl));
        }

        var port = uri.IsDefaultPort ? "" : ":" + uri.Port;
        return $"{uri.Scheme}://{uri.Host.ToLowerInvariant()}{port}{uri.AbsolutePath.TrimEnd('/')}";
    }

    private static AccountInput Validate(AccountInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!Enum.IsDefined(input.Kind))
        {
            throw new BusinessException("Diese Art von Konto gibt es nicht.", nameof(AccountInput.Kind));
        }

        var name = input.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException("Bitte gib einen Namen für das Konto ein.", nameof(AccountInput.Name));
        }

        if (name.Length > MaxNameLength)
        {
            throw new BusinessException($"Der Name ist zu lang (höchstens {MaxNameLength} Zeichen).", nameof(AccountInput.Name));
        }

        var userName = input.UserName.Trim();
        if (userName.Length > MaxNameLength || userName.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            throw new BusinessException("Der Benutzername darf keine Leerzeichen enthalten.", nameof(AccountInput.UserName));
        }

        var token = input.Token?.Trim();
        if (token is { Length: > 0 } && (token.Length > MaxTokenLength || token.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))))
        {
            throw new BusinessException("Der Token darf keine Leerzeichen oder Zeilenumbrüche enthalten.", nameof(AccountInput.Token));
        }

        return input with { Name = name, UserName = userName, BaseUrl = NormalizeBaseUrl(input.BaseUrl, input.Kind), Token = token };
    }

    private static HostingAccount Apply(HostingAccount account, AccountInput input) => account with
    {
        Name = input.Name,
        Kind = input.Kind,
        BaseUrl = input.BaseUrl,
        UserName = input.UserName,
    };

    /// <summary>null: keep; "": forget; else: save (protected, this computer only).</summary>
    private static void StoreToken(HostingAccount account, string? token)
    {
        if (token is null)
        {
            return;
        }

        if (token.Length == 0)
        {
            SecretService.Forget(account.SecretKey);
            return;
        }

        SecretService.Save(account.SecretKey, token);
    }

    private static Uri? BaseUri(HostingAccount account)
    {
        var baseUrl = account.BaseUrl.Length > 0 ? account.BaseUrl : DefaultBaseUrl(account.Kind);
        return Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ? uri : null;
    }

    private static (string Host, int? Port) SplitHost(string host)
    {
        var colon = host.LastIndexOf(':');
        if (colon > 0 && !host.Contains(']') && int.TryParse(host[(colon + 1)..], out var port))
        {
            return (host[..colon], port);
        }

        return (host, null);
    }

    private static BusinessException NotFound() => new("Das Konto gibt es nicht mehr.");
}
