using System.Text.RegularExpressions;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// The Git identities (user.name, user.email, how to sign), synced with MatCloud. While there is a profile, exactly one is the default (the
/// profile of every repository that names none): the first profile becomes it, choosing another one moves it, and when the default is deleted
/// or unticked the first of the others (by name) takes over. Writes check <see cref="AccessPolicy.EnsureConfigurationEditable"/>.
/// </summary>
public static partial class ProfileService
{
    public const int MaxNameLength = 100;
    public const int MaxEmailLength = 254;
    public const int MaxSigningKeyLength = 4000;

    public static IReadOnlyList<GitProfile> List() => ThixGitStore.Load<GitProfile>();

    public static GitProfile? Get(Guid id) => ThixGitStore.Find<GitProfile>(id);

    /// <summary>The default profile (null: no profile yet).</summary>
    public static GitProfile? Default() => List().FirstOrDefault(profile => profile.IsDefault);

    public static ProfileInput ToInput(GitProfile p) => new()
    {
        DisplayName = p.DisplayName,
        UserName = p.UserName,
        Email = p.Email,
        SigningKey = p.SigningKey,
        SigningFormat = p.SigningFormat,
        IsDefault = p.IsDefault,
    };

    public static GitProfile Create(ProfileInput input)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var valid = Validate(input);
        var isDefault = valid.IsDefault || Default() is null;
        var profile = DataWrites.Save(Apply(new GitProfile(), valid) with { IsDefault = isDefault });
        if (isDefault)
        {
            ClearOtherDefaults(profile.Id);
        }

        return profile;
    }

    public static GitProfile Update(Guid id, ProfileInput input)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = Get(id) ?? throw NotFound();
        var valid = Validate(input);
        var profile = DataWrites.Save(Apply(current, valid) with { IsDefault = valid.IsDefault });
        if (profile.IsDefault)
        {
            ClearOtherDefaults(profile.Id);
        }
        else if (current.IsDefault)
        {
            EnsureDefault(unticked: id);
        }

        return Get(id)!;
    }

    /// <summary>Deletes the profile; repositories that named it use the default profile from now on.</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (Get(id) is not { } profile)
        {
            return;
        }

        DataWrites.Delete(profile);
        foreach (var repository in RepositoryService.List().Where(repository => repository.ProfileId == id))
        {
            DataWrites.Save(repository with { ProfileId = null });
        }

        foreach (var folder in RepositoryFolderService.List().Where(folder => folder.ProfileId == id))
        {
            DataWrites.Save(folder with { ProfileId = null });
        }

        if (profile.IsDefault)
        {
            EnsureDefault(unticked: null);
        }
    }

    /// <summary>A prefilled form from git config --global (user.name, user.email, user.signingkey, gpg.format); empty fields when git is missing.</summary>
    public static async Task<ProfileInput> FromGlobalConfigAsync(CancellationToken cancellationToken = default)
    {
        var name = await GlobalConfigAsync("user.name", cancellationToken);
        var email = await GlobalConfigAsync("user.email", cancellationToken);
        var signingKey = await GlobalConfigAsync("user.signingkey", cancellationToken);
        var format = (await GlobalConfigAsync("gpg.format", cancellationToken)).ToLowerInvariant();
        var signingFormat = signingKey.Length == 0 ? SigningFormat.None : format switch
        {
            "ssh" => SigningFormat.Ssh,
            "" or "openpgp" => SigningFormat.OpenPgp,
            _ => SigningFormat.None, // x509 is not offered
        };

        return new ProfileInput
        {
            DisplayName = name.Length > 0 ? name : "Standard",
            UserName = name,
            Email = email,
            SigningKey = signingFormat == SigningFormat.None ? "" : signingKey,
            SigningFormat = signingFormat,
            IsDefault = Default() is null,
        };
    }

    /// <summary>gpg.format as git writes it ("openpgp", "ssh"; null for none).</summary>
    public static string? GitSigningFormat(SigningFormat format) => format switch
    {
        SigningFormat.OpenPgp => "openpgp",
        SigningFormat.Ssh => "ssh",
        _ => null,
    };

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static ProfileInput Validate(ProfileInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var displayName = input.DisplayName.Trim();
        var userName = input.UserName.Trim();
        var email = input.Email.Trim();
        if (displayName.Length == 0)
        {
            throw new BusinessException(T("Bitte gib einen Namen für das Profil ein.", "Please enter a name for the profile."), nameof(ProfileInput.DisplayName));
        }

        if (displayName.Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), nameof(ProfileInput.DisplayName));
        }

        if (userName.Length == 0)
        {
            throw new BusinessException(T("Bitte gib den Namen für die Commits ein (user.name).", "Please enter the name for the commits (user.name)."), nameof(ProfileInput.UserName));
        }

        if (userName.Length > MaxNameLength || userName.Any(character => char.IsControl(character) || character is '<' or '>'))
        {
            throw new BusinessException(F("Der Name für die Commits darf höchstens {0} Zeichen haben und kein < oder >.", "The name for the commits may have at most {0} characters and no < or >.", MaxNameLength), nameof(ProfileInput.UserName));
        }

        if (email.Length == 0)
        {
            throw new BusinessException(T("Bitte gib die E-Mail-Adresse für die Commits ein (user.email).", "Please enter the email address for the commits (user.email)."), nameof(ProfileInput.Email));
        }

        if (email.Length > MaxEmailLength || !EmailPattern().IsMatch(email))
        {
            throw new BusinessException(T("Bitte gib eine gültige E-Mail-Adresse ein (name@example.com).", "Please enter a valid email address (name@example.com)."), nameof(ProfileInput.Email));
        }

        if (!Enum.IsDefined(input.SigningFormat))
        {
            throw new BusinessException(T("Dieses Signierformat gibt es nicht.", "This signing format does not exist."), nameof(ProfileInput.SigningFormat));
        }

        var signingKey = input.SigningFormat == SigningFormat.None ? "" : input.SigningKey.Trim();
        if (input.SigningFormat != SigningFormat.None && signingKey.Length == 0)
        {
            throw new BusinessException(T("Bitte gib den Signierschlüssel ein (Schlüssel-ID oder öffentlicher Schlüssel).", "Please enter the signing key (key ID or public key)."), nameof(ProfileInput.SigningKey));
        }

        if (signingKey.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(T("Bitte nur die Schlüssel-ID oder den öffentlichen Schlüssel angeben – nie den privaten Schlüssel.", "Please enter only the key ID or the public key – never the private key."), nameof(ProfileInput.SigningKey));
        }

        if (signingKey.Length > MaxSigningKeyLength || signingKey.Any(char.IsControl))
        {
            throw new BusinessException(T("Der Signierschlüssel ist zu lang oder enthält Zeilenumbrüche.", "The signing key is too long or contains line breaks."), nameof(ProfileInput.SigningKey));
        }

        return input with { DisplayName = displayName, UserName = userName, Email = email, SigningKey = signingKey };
    }

    private static GitProfile Apply(GitProfile profile, ProfileInput input) => profile with
    {
        DisplayName = input.DisplayName,
        UserName = input.UserName,
        Email = input.Email,
        SigningKey = input.SigningKey,
        SigningFormat = input.SigningFormat,
    };

    private static void ClearOtherDefaults(Guid keep)
    {
        foreach (var other in List().Where(profile => profile.IsDefault && profile.Id != keep))
        {
            DataWrites.Save(other with { IsDefault = false });
        }
    }

    /// <summary>
    /// No default any more: the first profile by name becomes it – not the one just unticked (<paramref name="unticked"/>), unless it is the only one.
    /// </summary>
    private static void EnsureDefault(Guid? unticked)
    {
        var profiles = List();
        if (profiles.Count == 0 || profiles.Any(profile => profile.IsDefault))
        {
            return;
        }

        var next = profiles.FirstOrDefault(profile => profile.Id != unticked) ?? profiles[0];
        DataWrites.Save(next with { IsDefault = true });
    }

    private static async Task<string> GlobalConfigAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var result = await GitCli.RunAsync(null, ["config", "--global", "--get", key], new GitRunOptions { IsRead = true, Check = false }, cancellationToken);
            return result.Succeeded ? result.Output.Trim() : "";
        }
        catch (GitException exception)
        {
            Log.Warning($"git config --global --get {key}: {exception.Message}");
            return "";
        }
    }

    [GeneratedRegex(@"^[^@\s<>]+@[^@\s<>.][^@\s<>]*$")]
    private static partial Regex EmailPattern();

    private static BusinessException NotFound() => new(T("Das Profil gibt es nicht mehr.", "The profile no longer exists."));
}
