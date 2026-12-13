using System.Text.RegularExpressions;

namespace WinTool.Output;

internal static class Wildcard
{
    /// <summary>Case-insensitive '*' / '?' matcher. A null or empty pattern matches everything.</summary>
    public static Func<string?, bool> Matcher(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return _ => true;
        }

        var regex = new Regex(
            "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return s => s is not null && regex.IsMatch(s);
    }
}
