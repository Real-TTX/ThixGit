using System.Globalization;
using System.Text;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;

namespace ThixGit.Tests;

/// <summary>
/// A repository for the engine tests: real git in a temporary folder inside the test's own data folder (<see cref="TestData"/>), with an
/// isolated configuration (GIT_CONFIG_GLOBAL → a file of the test, GIT_CONFIG_NOSYSTEM=1, HOME of its own) and fixed author/committer names
/// and dates (the clock moves one minute per <see cref="Tick"/>; every helper commit ticks). Never the network, never the person's config.
/// A bare "origin" can be made next to it (<see cref="AddOrigin"/>, file:// URL). Everything is deleted at the end.
/// </summary>
internal sealed class TestRepo : IDisposable
{
    public const string AuthorName = "Anna Berger";
    public const string AuthorEmail = "anna@example.com";

    private readonly TestData _data = new();
    private DateTimeOffset _clock = new(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(1));

    public TestRepo(bool init = true)
    {
        Base = Path.Combine(_data.Folder, "git");
        Directory.CreateDirectory(Path.Combine(Base, "home"));
        GlobalConfig = Path.Combine(Base, "home", ".gitconfig");
        File.WriteAllText(GlobalConfig, $"""
            [user]
            	name = {AuthorName}
            	email = {AuthorEmail}
            [init]
            	defaultBranch = main
            [core]
            	autocrlf = false
            	safecrlf = false
            	fsmonitor = false
            [commit]
            	gpgsign = false
            [tag]
            	gpgsign = false
            [protocol "file"]
            	allow = always
            [advice]
            	skippedCherryPicks = false
            [safe]
            	directory = *
            """.Replace("\r", ""));
        GitCli.EnvironmentForTests = Environment;
        InteractiveRebase.SequenceEditorOverride = null;
        Root = init ? Init("repo") : Path.Combine(Base, "repo");
    }

    /// <summary>The folder of everything git of this test (repositories, origin, home).</summary>
    public string Base { get; }

    public string GlobalConfig { get; }

    /// <summary>The main repository (created with -b main unless the constructor was told not to).</summary>
    public string Root { get; }

    public TestData Data => _data;

    public DateTimeOffset Now => _clock;

    public void Tick() => _clock = _clock.AddMinutes(1);

    private IReadOnlyDictionary<string, string> Environment()
    {
        var date = _clock.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        return new Dictionary<string, string>
        {
            ["GIT_CONFIG_GLOBAL"] = GlobalConfig,
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["HOME"] = Path.Combine(Base, "home"),
            ["XDG_CONFIG_HOME"] = Path.Combine(Base, "home", ".config"),
            ["GIT_AUTHOR_NAME"] = AuthorName,
            ["GIT_AUTHOR_EMAIL"] = AuthorEmail,
            ["GIT_AUTHOR_DATE"] = date,
            ["GIT_COMMITTER_NAME"] = AuthorName,
            ["GIT_COMMITTER_EMAIL"] = AuthorEmail,
            ["GIT_COMMITTER_DATE"] = date,
        };
    }

    public string Init(string name) => GitService.InitAsync(Path.Combine(Base, name)).GetAwaiter().GetResult();

    /// <summary>Writes a file of the main repository (forward slashes, folders created); content as given (no newline conversion).</summary>
    public void Write(string path, string content) => Write(Root, path, content);

    public static void Write(string root, string path, string content)
    {
        var full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, new UTF8Encoding(false));
    }

    public string Read(string path) => File.ReadAllText(Path.Combine(Root, path));

    public bool Exists(string path) => File.Exists(Path.Combine(Root, path));

    /// <summary>Writes the files, stages everything and commits with the next minute; returns the sha.</summary>
    public string Commit(string message, params (string Path, string Content)[] files) => Commit(Root, message, files);

    public string Commit(string root, string message, params (string Path, string Content)[] files)
    {
        foreach (var (path, content) in files)
        {
            Write(root, path, content);
        }

        Tick();
        GitService.StageAllAsync(root).GetAwaiter().GetResult();
        return GitService.CreateCommitAsync(root, new CommitRequest(message, AllowEmpty: files.Length == 0)).GetAwaiter().GetResult();
    }

    /// <summary>Runs git in the main repository (or <paramref name="root"/>) and returns its output.</summary>
    public string Git(params string[] arguments) => GitIn(Root, arguments);

    public string GitIn(string root, params string[] arguments) =>
        GitCli.RunAsync(root, arguments).GetAwaiter().GetResult().Output;

    public string Head(string? root = null) => GitIn(root ?? Root, "rev-parse", "HEAD").Trim();

    /// <summary>A bare repository next to the main one (default branch main).</summary>
    public string Bare(string name = "origin.git")
    {
        var path = Path.Combine(Base, name);
        Directory.CreateDirectory(path);
        GitIn(path, "init", "--bare", "-b", "main");
        return path;
    }

    /// <summary>A bare "origin" as remote of the main repository (file:// URL); returns the bare folder.</summary>
    public string AddOrigin()
    {
        var bare = Bare();
        GitService.AddRemoteAsync(Root, "origin", FileUrl(bare)).GetAwaiter().GetResult();
        return bare;
    }

    public static string FileUrl(string folder) => new Uri(folder).AbsoluteUri;

    public WorkingTreeStatus Status() => GitService.StatusAsync(Root).GetAwaiter().GetResult();

    public void Dispose()
    {
        GitCli.EnvironmentForTests = null;
        InteractiveRebase.SequenceEditorOverride = null;
        DeleteFolder(Base);
        _data.Dispose();
    }

    /// <summary>Deletes a folder with git's read-only object files.</summary>
    public static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // a file a failed test still holds: the temp folder cleans itself
        }
    }
}
