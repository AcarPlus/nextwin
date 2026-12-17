using System.Globalization;
using System.Text.RegularExpressions;

namespace NextWin.Core.Phone;

/// <summary>
/// How the phone's files are laid out on the PC: photos side by side in the folder, named after the moment they were taken
/// ("2024-08-12_18-56-47.jpg"), so the names sort by date whatever the format; videos in their own folder under their own names.
/// </summary>
public static partial class PhoneNames
{
    private const string Second = "yyyy-MM-dd_HH-mm-ss", Day = "yyyy-MM-dd";

    private static readonly HashSet<string> VideoTypes = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".m4v", ".3gp", ".3g2", ".mkv", ".webm", ".avi", ".mpg", ".mpeg", ".mts", ".m2ts", ".ts", ".wmv", ".flv" };

    // 20240812_185647, 2024-08-12-18-56-47-123, "2024-08-12 at 18.56.47"
    [GeneratedRegex(@"(?<![0-9])(20[0-9]{2})[-_.]?([01][0-9])[-_.]?([0-3][0-9])[-_ T.]*(?:at )?([0-2][0-9])[-_.:]?([0-5][0-9])[-_.:]?([0-5][0-9])(?![0-9]{4})")]
    private static partial Regex FullDate();
    // P10621-162226 = 2021-06-21 16:22:26
    [GeneratedRegex(@"^[PSV]([0-9])([01][0-9])([0-3][0-9])-([0-2][0-9])([0-5][0-9])([0-5][0-9])")]
    private static partial Regex ShortDate();
    // CamScanner 12.08.2024 18.56
    [GeneratedRegex(@"^CamScanner ([0-9]{2})\.([0-9]{2})\.(20[0-9]{2}) ([0-9]{2})\.([0-9]{2})")]
    private static partial Regex ScannerDate();
    // Unix milliseconds
    [GeneratedRegex(@"(?<![0-9])(1[3-9][0-9]{11})(?![0-9])")]
    private static partial Regex Millis();
    // IMG-20240503-WA0006
    [GeneratedRegex(@"(?<![0-9])(20[0-9]{2})[-_.]?([01][0-9])[-_.]?([0-3][0-9])(?![0-9])")]
    private static partial Regex OnlyDay();
    // what Stem makes, with or without a counter at its end
    [GeneratedRegex(@"^([0-9]{4}-[0-9]{2}-[0-9]{2}_[0-9]{2}-[0-9]{2}-[0-9]{2})(?:_[0-9]{1,5})?$")]
    private static partial Regex SecondStem();
    [GeneratedRegex(@"^([0-9]{4}-[0-9]{2}-[0-9]{2})_[0-9]{3,5}$")]
    private static partial Regex DayStem();

    public static bool IsVideo(PhoneItem item) => item.Id.StartsWith('v') || VideoTypes.Contains(Path.GetExtension(item.Path));

    private static DateTime? Valid(int year, int month, int day, int hour = 0, int minute = 0, int second = 0)
    {
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23) return null;
        return Valid(new DateTime(year, month, day, hour, minute, second));
    }

    private static DateTime? Valid(DateTime d) => d.Year >= 2000 && d < DateTime.Now.AddDays(2) ? d : null;

    private static DateTime? Local(long ms) =>
        ms is > 0 and < 253402300799999 ? Valid(DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime) : null;

    private static int N(Match m, int group) => int.Parse(m.Groups[group].ValueSpan, CultureInfo.InvariantCulture);

    private static DateTime? FromName(string name)
    {
        if (FullDate().Match(name) is { Success: true } f && Valid(N(f, 1), N(f, 2), N(f, 3), N(f, 4), N(f, 5), N(f, 6)) is { } full) return full;
        if (ShortDate().Match(name) is { Success: true } s) return Valid(2020 + N(s, 1), N(s, 2), N(s, 3), N(s, 4), N(s, 5), N(s, 6));
        if (ScannerDate().Match(name) is { Success: true } c) return Valid(N(c, 3), N(c, 2), N(c, 1), N(c, 4), N(c, 5));
        return Millis().Match(name) is { Success: true } m ? Local(long.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture)) : null;
    }

    /// <summary>
    /// The photo's name without extension, and whether only its day is known. The file name's own date and time come first,
    /// then when it was taken, then the day in the name, and the file's time when nothing else says it.
    /// </summary>
    public static (string Stem, bool DayOnly) Stem(PhoneItem item)
    {
        var name = Path.GetFileNameWithoutExtension(item.Path[(item.Path.LastIndexOf('/') + 1)..]);
        var time = Local(item.Time);
        // A phone that does not know when a picture was taken may repeat the file's time.
        var taken = item.Taken / 1000 == item.Time / 1000 ? null : Local(item.Taken);
        var when = FromName(name) ?? taken;
        if (when == null && OnlyDay().Match(name) is { Success: true } d && Valid(N(d, 1), N(d, 2), N(d, 3)) is { } day)
        {
            if (time?.Date != day) return (day.ToString(Day, CultureInfo.InvariantCulture), true);
            when = time;
        }
        return ((when ?? time ?? DateTime.Now).ToString(Second, CultureInfo.InvariantCulture), false);
    }

    /// <summary>Every dated name the photo may already have in the folder (other tools may have used another of its dates).</summary>
    internal static IEnumerable<string> PossibleStems(PhoneItem item)
    {
        yield return Stem(item).Stem;
        foreach (var d in new[] { Local(item.Taken), Local(item.Time) })
            if (d is { } known) yield return known.ToString(Second, CultureInfo.InvariantCulture);
    }

    /// <summary>The date part of a name <see cref="Stem"/> made, without its counter; null for any other name.</summary>
    internal static string? DateOf(string stem) =>
        SecondStem().Match(stem) is { Success: true } s ? s.Groups[1].Value : DayStem().Match(stem) is { Success: true } d ? d.Groups[1].Value : null;
}
