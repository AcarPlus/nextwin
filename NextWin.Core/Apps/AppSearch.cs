using System.Text;

namespace NextWin.Core.Apps;

/// <summary>
/// Forgiving text search for the app lists: case-insensitive, Turkish letters folded to their plain forms (İ/ı/I → i,
/// ş → s, ğ → g, ü → u, ö → o, ç → c), every word of the query must appear somewhere in the fields.
/// </summary>
public static class AppSearch
{
    public static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            switch (ch)
            {
                case 'İ': case 'I': case 'ı': case 'i': sb.Append('i'); break;
                case 'Ş': case 'ş': sb.Append('s'); break;
                case 'Ğ': case 'ğ': sb.Append('g'); break;
                case 'Ü': case 'ü': sb.Append('u'); break;
                case 'Ö': case 'ö': sb.Append('o'); break;
                case 'Ç': case 'ç': sb.Append('c'); break;
                case '̇': break; // combining dot above (what "İ".ToLower() leaves behind)
                default: sb.Append(char.ToLowerInvariant(ch)); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>True when the query is empty or each of its words is found in one of the fields.</summary>
    public static bool Matches(string? query, params string?[] fields)
    {
        var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return true;
        var hay = string.Join('\n', fields.Select(Fold));
        return words.All(w => hay.Contains(w, StringComparison.Ordinal));
    }
}
