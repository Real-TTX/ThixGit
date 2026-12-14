namespace ThixGit.Core.Infrastructure;

/// <summary>
/// Where ThixGit keeps its files. Program files and user data are separate: updates and uninstalling never touch the
/// user data unless the user decides so. Repositories, profiles and accounts live in thixgit.db.
///   Windows: %LocalAppData%\ThixGit (database, settings, updates, logs, temporary files)
///   macOS:   ~/Library/Application Support/ThixGit
/// </summary>
public static class AppPaths
{
    /// <summary>Developers can point ThixGit to a separate folder (sample data, screenshots) with this variable.</summary>
    public const string DataDirectoryVariable = "THIXGIT_DATA_DIR";

    private static string? _dataDirectoryOverride = NullIfEmpty(Environment.GetEnvironmentVariable(DataDirectoryVariable));

    public static string DataDirectory => _dataDirectoryOverride ?? Path.Combine(UserFolder(), AppInfo.ProductName);

    /// <summary>Repositories, profiles and accounts (SQLite).</summary>
    public static string DatabaseFile => Path.Combine(DataDirectory, "thixgit.db");

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public static string UpdateDirectory => Path.Combine(DataDirectory, "updates");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Temporary files.</summary>
    public static string TempDirectory => Path.Combine(DataDirectory, "temp");

    /// <summary>True when a developer or a test pointed ThixGit to its own folder: it is then its own instance.</summary>
    public static bool HasOverride => _dataDirectoryOverride is not null;

    /// <summary>Tests use a temporary folder.</summary>
    internal static void UseDirectoryForTests(string? directory) => _dataDirectoryOverride = directory;

    private static string UserFolder() => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
