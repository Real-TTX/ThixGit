using System.Text.Json;
using System.Text.Json.Serialization;
using ThixGit.Core.Models;

namespace ThixGit.Core.Infrastructure;

/// <summary>
/// Reads and writes settings.json. Only the business layer uses this class. Writes go to a temporary file first and
/// replace the old one, so a crash never leaves half a file.
/// </summary>
internal static class SettingsStore
{
    private static readonly object Gate = new();
    private static AppSettings? _cache;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The settings (records: a change is a new object through <see cref="Update"/>).</summary>
    public static AppSettings Read()
    {
        lock (Gate)
        {
            return _cache ??= Load();
        }
    }

    /// <summary>Changes the settings in one step and saves them; returns the new settings.</summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change) => Update(change, out _);

    /// <summary>
    /// Changes the settings in one step under the lock (<paramref name="change"/> gets the latest settings, so a change of another thread is
    /// never written back stale) and saves them – unless nothing changed (<paramref name="changed"/> false, the file stays untouched).
    /// </summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change, out bool changed)
    {
        lock (Gate)
        {
            var current = _cache ??= Load();
            var settings = change(current);
            changed = !Equals(settings, current);
            if (!changed)
            {
                return current;
            }

            Save(settings);
            _cache = settings;
            return settings;
        }
    }

    /// <summary>Drops the cache (tests).</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            _cache = null;
        }
    }

    private static AppSettings Load()
    {
        var path = AppPaths.SettingsFile;
        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        try
        {
            using var stream = File.OpenRead(path);
            return Migrate(JsonSerializer.Deserialize<AppSettings>(stream, SerializerOptions) ?? new AppSettings());
        }
        catch (JsonException exception)
        {
            // Keep the broken file for the user instead of silently overwriting it.
            Log.Warning($"settings.json could not be read ({exception.Message}); using the defaults");
            File.Copy(path, path + $".broken-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
            return new AppSettings();
        }
    }

    /// <summary>
    /// The settings of version 0.1 kept the repository tabs (<c>OpenRepositories</c>, <c>LastSelectedRepository</c>); layout 2 opens one repository
    /// at a time: the tab shown last – else the first tab – becomes <see cref="AppSettings.CurrentRepository"/>. The old fields are read this once
    /// and never written again.
    /// </summary>
    internal static AppSettings Migrate(AppSettings settings)
    {
        if (settings.OpenRepositories is null && settings.LastSelectedRepository is null)
        {
            return settings;
        }

        var current = settings.CurrentRepository;
        if (current.Length == 0)
        {
            current = settings.LastSelectedRepository is { Length: > 0 } last
                ? last
                : settings.OpenRepositories?.FirstOrDefault(root => !string.IsNullOrWhiteSpace(root)) ?? "";
        }

        return settings with { CurrentRepository = current.Trim(), OpenRepositories = null, LastSelectedRepository = null };
    }

    private static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        var path = AppPaths.SettingsFile;
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, SerializerOptions));
        File.Move(temporaryPath, path, overwrite: true);
    }
}
