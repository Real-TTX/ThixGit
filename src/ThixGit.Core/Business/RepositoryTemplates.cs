using System.Text;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>A .gitignore template of "Neues Repository …": its id, its German name, its lines and its English name (none: the German one is a product name).</summary>
public sealed record GitIgnoreTemplate(string Id, string GermanName, string Content, string? EnglishName = null)
{
    /// <summary>The name in the language in force.</summary>
    public string Name => EnglishName is null ? GermanName : T(GermanName, EnglishName);
}

/// <summary>
/// "Neues Repository …": a new folder with <c>git init -b &lt;branch&gt;</c>, optionally a .gitignore from a small built-in list and a README.md
/// with the name as its heading – no commit (the staging area shows the new files, the first commit is the person's), then the record in the
/// list (<see cref="RepositoryService.AddExistingAsync"/>).
/// </summary>
public static class RepositoryTemplates
{
    public const string None = "none";

    public static IReadOnlyList<GitIgnoreTemplate> GitIgnores { get; } =
    [
        new(None, "Keine", "", "None"),
        new("visualstudio", "Visual Studio / .NET", """
            bin/
            obj/
            .vs/
            *.user
            *.suo
            *.userprefs
            TestResults/
            *.nupkg
            .idea/
            """),
        new("node", "Node.js", """
            node_modules/
            dist/
            build/
            coverage/
            .env
            .env.*
            npm-debug.log*
            yarn-error.log*
            .DS_Store
            """),
        new("python", "Python", """
            __pycache__/
            *.py[cod]
            .venv/
            venv/
            .env
            build/
            dist/
            *.egg-info/
            .pytest_cache/
            """),
        new("macos", "macOS", """
            .DS_Store
            .AppleDouble
            .LSOverride
            ._*
            .Spotlight-V100
            .Trashes
            """),
    ];

    /// <summary>
    /// Creates the repository <paramref name="name"/> inside <paramref name="parentFolder"/> and adds it to the list. Errors: BusinessException on
    /// "Name" (empty, a path character, the folder exists and is not empty), "Folder", "InitialBranch".
    /// </summary>
    public static async Task<RepositoryRecord> CreateAsync(string parentFolder, string name, string initialBranch, string gitIgnore, bool readme,
        CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
        {
            throw new BusinessException(T("Bitte gib dem Repository einen Namen.", "Please give the repository a name."), "Name");
        }

        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || trimmed is "." or ".." || trimmed.IndexOfAny(['/', '\\']) >= 0)
        {
            throw new BusinessException(T("Der Name darf keine Zeichen enthalten, die in Ordnernamen nicht erlaubt sind.", "The name must not contain characters that are not allowed in folder names."), "Name");
        }

        if (string.IsNullOrWhiteSpace(parentFolder) || !Path.IsPathFullyQualified(parentFolder.Trim()))
        {
            throw new BusinessException(T("Bitte einen vollständigen Ordnerpfad angeben.", "Please enter a full folder path."), "Folder");
        }

        var branch = (initialBranch ?? "").Trim();
        if (!SettingsService.IsPlausibleBranchName(branch))
        {
            throw new BusinessException(T("Bitte einen gültigen Branch-Namen angeben (z. B. main).", "Please enter a valid branch name (e.g. main)."), "InitialBranch");
        }

        var template = GitIgnores.FirstOrDefault(each => each.Id == gitIgnore) ?? throw new BusinessException(T("Diese Vorlage gibt es nicht.", "This template does not exist."), "GitIgnore");
        var target = Path.Combine(parentFolder.Trim(), trimmed);
        if (File.Exists(target) || (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()))
        {
            throw new BusinessException(T("Diesen Ordner gibt es schon – bitte einen anderen Namen wählen.", "This folder already exists – please choose another name."), "Name");
        }

        string root;
        try
        {
            root = await GitService.InitAsync(target, branch, cancellationToken);
        }
        catch (BusinessException exception) when (exception.Field == "initialBranch")
        {
            throw new BusinessException(exception.Message, "InitialBranch");
        }
        catch (BusinessException exception) when (exception.Field == "folder")
        {
            throw new BusinessException(exception.Message, "Folder");
        }

        var utf8 = new UTF8Encoding(false);
        if (template.Content.Length > 0)
        {
            await File.WriteAllTextAsync(Path.Combine(root, ".gitignore"), template.Content.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n", utf8, cancellationToken);
        }

        if (readme)
        {
            await File.WriteAllTextAsync(Path.Combine(root, "README.md"), $"# {trimmed}\n", utf8, cancellationToken);
        }

        Log.Info($"Repository initialised (branch {branch}, .gitignore {template.Id}, README {readme})");
        return await RepositoryService.AddExistingAsync(root, cancellationToken);
    }
}
