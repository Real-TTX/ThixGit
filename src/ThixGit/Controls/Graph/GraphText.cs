using System.Globalization;
using MatDesktop;

namespace ThixGit.Controls.Graph;

/// <summary>
/// The words of the graph: initials of an author, relative and absolute dates – in German with fixed names (the same on every system), in
/// English in the formats of the culture in force.
/// </summary>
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
            return T("gerade eben", "just now");
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return F("vor {0} Min.", "{0} min ago", (int)elapsed.TotalMinutes);
        }

        var days = (today.Date - local.Date).Days;
        if (days == 0)
        {
            return F("vor {0} Std.", "{0} hr ago", (int)elapsed.TotalHours);
        }

        if (days == 1)
        {
            return T("gestern", "yesterday");
        }

        return days < 7 ? F("vor {0} Tagen", "{0} days ago", days) : ShortDate(local, today);
    }

    /// <summary>The date column when absolute dates are on: "12.12.2026 14:32" (English: the culture's "g").</summary>
    public static string Numeric(DateTimeOffset when) => MatLanguage.IsGerman
        ? when.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
        : when.ToLocalTime().ToString("g", MatLanguage.Culture);

    /// <summary>The tooltip: "Samstag, 12. Dezember 2026, 14:32" (English: the culture's "D" and "t").</summary>
    public static string Absolute(DateTimeOffset when)
    {
        var local = when.ToLocalTime();
        if (!MatLanguage.IsGerman)
        {
            return $"{local.ToString("D", MatLanguage.Culture)}, {local.ToString("t", MatLanguage.Culture)}";
        }

        return $"{Days[(int)local.DayOfWeek]}, {local.Day}. {Months[local.Month - 1]} {local.Year}, {local:HH':'mm}";
    }

    private static string ShortDate(DateTimeOffset local, DateTimeOffset today)
    {
        if (!MatLanguage.IsGerman)
        {
            // the culture's month and day with the short month name ("Dec 12", "12 Dec"); another year: the culture's short date
            var culture = MatLanguage.Culture;
            return local.Year == today.Year
                ? local.ToString(culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM", StringComparison.Ordinal), culture)
                : local.ToString("d", culture);
        }

        return local.Year == today.Year ? $"{local.Day}. {ShortMonths[local.Month - 1]}" : $"{local.Day}. {ShortMonths[local.Month - 1]} {local.Year}";
    }
}
