using System.Text.RegularExpressions;
using NextWin.Infrastructure;

namespace NextWin.Models;

public enum LineKind { Normal, Header, Error, Success, Muted }

/// <summary>One line of live output. Text can change (progress-line replacement); Kind follows it.</summary>
public sealed partial class OutputLine : ObservableObject
{
    private string _text = "";
    private LineKind _kind;

    public OutputLine(string text) => Text = text;

    public string Text
    {
        get => _text;
        set
        {
            if (!Set(ref _text, value)) return;
            Kind = Classify(value);
        }
    }

    public LineKind Kind { get => _kind; private set => Set(ref _kind, value); }

    [GeneratedRegex(@"^(Exit code|Çıkış kodu):\s*(-?\d+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ExitRx();

    private static readonly string[] SuccessWords =
        { "successfully", "başarıyla", "report saved", "rapor kaydedildi", "completed", "tamamlandı" };
    private static readonly string[] ErrorWords = { "error", "hata", "failed", "başarısız" };

    public static LineKind Classify(string t)
    {
        if (t.StartsWith("===")) return LineKind.Header;
        if (t.StartsWith("---")) return LineKind.Muted;
        var m = ExitRx().Match(t.Trim());
        if (m.Success) return m.Groups[2].Value == "0" ? LineKind.Success : LineKind.Error;
        if (t.StartsWith("!")) return LineKind.Error;
        var lower = t.ToLowerInvariant();
        foreach (var w in SuccessWords) if (lower.Contains(w)) return LineKind.Success;
        foreach (var w in ErrorWords) if (lower.Contains(w)) return LineKind.Error;
        return LineKind.Normal;
    }
}
