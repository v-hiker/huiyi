using System.Globalization;
using System.Text;
using HuiYi.Localization;

namespace HuiYi;

/// Shared names for meeting exports and local recordings, including files copied to Windows.
public static class MeetingFileName
{
    private const string InvalidTitleChars = "<>:\"/\\|?*";
    private const string DateFormat = "yyyy-MM-dd";
    private const int MaxTitleLength = 100;
    // Leave room in a 255-byte filename for the date, extension and a collision number.
    private const int MaxTitleBytes = 224;

    /// The extension includes its leading dot, or is empty for a file without an extension.
    public static string Create(DateTime startedAt, string? title, string extension)
    {
        var clean = new string((title ?? "").Where(c => !char.IsControl(c) && !InvalidTitleChars.Contains(c)).ToArray())
            .Trim().TrimEnd('.', ' ');
        if (clean.Length > MaxTitleLength || Encoding.UTF8.GetByteCount(clean) > MaxTitleBytes)
        {
            var bytes = 0;
            var end = 0;
            var elements = StringInfo.GetTextElementEnumerator(clean);
            while (elements.MoveNext())
            {
                var element = elements.GetTextElement();
                bytes += Encoding.UTF8.GetByteCount(element);
                var next = elements.ElementIndex + element.Length;
                if (next > MaxTitleLength || bytes > MaxTitleBytes) break;
                end = next;
            }
            clean = clean[..end].TrimEnd('.', ' ');
        }
        if (clean.Length == 0) clean = L.For(L.Language, "未命名会议");

        var date = startedAt.ToLocalTime().ToString(DateFormat, CultureInfo.InvariantCulture);
        var name = $"{clean}_{date}{extension}";
        // With a dot in the title, Windows can still see a device name before the date (e.g. AUX.report).
        var dot = name.IndexOf('.');
        var firstPart = (dot < 0 ? name : name[..dot]).TrimEnd().ToUpperInvariant();
        var reserved = firstPart is "CON" or "PRN" or "AUX" or "NUL"
            || firstPart.Length == 4 && (firstPart.StartsWith("COM", StringComparison.Ordinal) || firstPart.StartsWith("LPT", StringComparison.Ordinal))
                && "123456789¹²³".Contains(firstPart[3]);
        return reserved ? "_" + name : name;
    }

    public static string Numbered(string fileName, int number) =>
        FormattableString.Invariant($"{Path.GetFileNameWithoutExtension(fileName)} ({number}){Path.GetExtension(fileName)}");

    internal static bool MatchesSuggestion(string name, string suggested) =>
        StripNumber(Path.GetFileNameWithoutExtension(name)) == Path.GetFileNameWithoutExtension(suggested)
        && string.Equals(Path.GetExtension(name), Path.GetExtension(suggested), StringComparison.OrdinalIgnoreCase);

    internal static bool HasDateSuffix(string name)
    {
        var stem = StripNumber(Path.GetFileNameWithoutExtension(name));
        return stem.Length > 11 && stem[^11] == '_' && IsDate(stem.AsSpan(stem.Length - 10));
    }

    private static bool IsDate(ReadOnlySpan<char> text) =>
        DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static string StripNumber(string stem)
    {
        var open = stem.LastIndexOf(" (", StringComparison.Ordinal);
        return open >= 0 && stem.EndsWith(')') && int.TryParse(stem.AsSpan(open + 2, stem.Length - open - 3),
            NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 2 ? stem[..open] : stem;
    }
}
