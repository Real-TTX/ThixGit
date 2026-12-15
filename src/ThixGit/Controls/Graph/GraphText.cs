using System.Globalization;

namespace ThixGit.Controls.Graph;

/// <summary>The words of the graph: initials of an author, relative and absolute German dates (fixed names, the same on every system).</summary>
internal static class GraphText
{
    private static readonly string[] ShortMonths = ["Jan.", "Feb.", "März", "Apr.", "Mai", "Juni", "Juli", "Aug.", "Sept.", "Okt.", "Nov.", "Dez."];

    private static readonly string[] Months =
        ["Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November", "Dezember"];

    private static readonly string[] Days = ["Sonntag", "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag"];

    /// <summary>Two letters of a name: "Anna Berg" → "AB", "anna" → "AN", "" → "?".</summary>
    public static string Initials(string? name)
    {
        var parts = (name ?? "").Split([' ', '.', '-', '_', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Where(part => char.IsLetterOrDigit(part[0]))
            .ToArray();
        if (parts.Length == 0)
        {
            return "?";
        }

        if (parts.Length == 1)
        {
            var word = parts[0];
            return word.Length == 1 ? word.ToUpperInvariant() : word[..2].ToUpperInvariant();
        }

        return string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[^1][0]));
    }

    /// <summary>"gerade eben", "vor 5 Min.", "vor 3 Std.", "gestern", "vor 4 Tagen", "12. Dez.", "12. Dez. 2025" – seen from <paramref name="now"/>.</summary>
    public static string Relative(DateTimeOffset when, DateTimeOffset now)
    {
        var local = when.ToLocalTime();
        var today = now.ToLocalTime();
        var elapsed = today - local;
        if (elapsed < TimeSpan.Zero)
        {
            return ShortDate(local, today);
        }

        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "gerade eben";
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return $"vor {(int)elapsed.TotalMinutes} Min.";
        }

        var days = (today.Date - local.Date).Days;
        if (days == 0)
        {
            return $"vor {(int)elapsed.TotalHours} Std.";
        }

        if (days == 1)
        {
            return "gestern";
        }

        return days < 7 ? $"vor {days} Tagen" : ShortDate(local, today);
    }

    /// <summary>The date column when absolute dates are on: "12.12.2026 14:32".</summary>
    public static string Numeric(DateTimeOffset when) => when.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The tooltip: "Samstag, 12. Dezember 2026, 14:32".</summary>
    public static string Absolute(DateTimeOffset when)
    {
        var local = when.ToLocalTime();
        return $"{Days[(int)local.DayOfWeek]}, {local.Day}. {Months[local.Month - 1]} {local.Year}, {local:HH':'mm}";
    }

    private static string ShortDate(DateTimeOffset local, DateTimeOffset today) =>
        local.Year == today.Year ? $"{local.Day}. {ShortMonths[local.Month - 1]}" : $"{local.Day}. {ShortMonths[local.Month - 1]} {local.Year}";
}
