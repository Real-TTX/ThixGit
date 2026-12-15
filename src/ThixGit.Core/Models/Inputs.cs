namespace ThixGit.Core.Models;

/// <summary>
/// The form of a repository (Repositories › Anlegen/Bearbeiten). <see cref="LocalPath"/> is the folder on THIS computer (empty: the repository
/// is not here); the folders of the other computers stay as they are.
/// </summary>
public sealed record RepositoryInput
{
    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    public string Group { get; init; } = "";

    /// <summary>The index of a <see cref="DataPalette"/> colour as text (empty: none).</summary>
    public string Color { get; init; } = "";

    public bool IsFavorite { get; init; }

    public string RemoteUrl { get; init; } = "";

    public string DefaultBranch { get; init; } = "";

    /// <summary>The profile of the repository (null: the default profile).</summary>
    public Guid? ProfileId { get; init; }

    /// <summary>This computer's folder (empty: not on this computer).</summary>
    public string LocalPath { get; init; } = "";
}

/// <summary>
/// The form of a project folder (Projektordner › Anlegen/Bearbeiten). <see cref="LocalPath"/> is the folder on THIS computer (required when
/// creating; empty when editing: the folder is not set on this computer); the folders of the other computers stay as they are.
/// </summary>
public sealed record RepositoryFolderInput
{
    /// <summary>The name (empty: the name of <see cref="LocalPath"/>'s folder).</summary>
    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    /// <summary>This computer's folder: a full path ("~" = the home folder).</summary>
    public string LocalPath { get; init; } = "";

    /// <summary>1–8 levels.</summary>
    public int ScanDepth { get; init; } = RepositoryFolder.DefaultScanDepth;

    /// <summary>Folder names a scan does not go into ('*' and '?' allowed, no path separators).</summary>
    public IReadOnlyList<string> Excludes { get; init; } = RepositoryFolder.DefaultExcludes;

    public bool AutoAdd { get; init; } = true;

    /// <summary>The group new repositories get: null = the folder's name, "" = none.</summary>
    public string? Group { get; init; }

    /// <summary>The profile new repositories get (null: the default profile).</summary>
    public Guid? ProfileId { get; init; }

    public bool RemoveMissing { get; init; }

    /// <summary>
    /// The repositories not taken again (paths relative to the folder) – removing one lets the next scan add it again. Null (the default, also
    /// ToInput's): Update keeps the stored list – a form never writes back a list another computer changed meanwhile (it uses
    /// IgnoreRepository / UnignoreRepository); Create starts with none.
    /// </summary>
    public IReadOnlyList<string>? Ignored { get; init; }
}

/// <summary>The form of a Git identity (Profile › Anlegen/Bearbeiten).</summary>
public sealed record ProfileInput
{
    public string DisplayName { get; init; } = "";

    /// <summary>user.name</summary>
    public string UserName { get; init; } = "";

    /// <summary>user.email</summary>
    public string Email { get; init; } = "";

    /// <summary>user.signingkey: the key id or the public key – never a private key (ignored when <see cref="SigningFormat"/> is None).</summary>
    public string SigningKey { get; init; } = "";

    public SigningFormat SigningFormat { get; init; }

    public bool IsDefault { get; init; }
}

/// <summary>The form of an account at a hoster (Konten › Anlegen/Bearbeiten).</summary>
public sealed record AccountInput
{
    public string Name { get; init; } = "";

    public HostingKind Kind { get; init; }

    /// <summary>The address of the hoster (empty for GitHub and GitLab: github.com / gitlab.com).</summary>
    public string BaseUrl { get; init; } = "";

    public string UserName { get; init; } = "";

    /// <summary>The access token: null keeps the stored one, "" removes it. It goes to SecretService only – never into the record.</summary>
    public string? Token { get; init; }
}
