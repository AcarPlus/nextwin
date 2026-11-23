using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NextWin.Services;

public readonly record struct OutputOp(bool Replace, string Text);

/// <summary>
/// Thread-safe line collector. Filters spinner noise, collapses progress lines, queues UI operations
/// (drained by a UI timer), and mirrors final lines to the log file and the optional report capture.
/// </summary>
public sealed partial class OutputSink
{
    // ---- Live view for the focus card (read from the UI thread via Peek) ----
    private double? _livePct;
    private string? _liveLine;

    // "47%", "47.3%", "47,3 %" (EN/most tools) and "%47" / "% 47,3" (Turkish locale output).
    [GeneratedRegex(@"(?<v>\d{1,3}(?:[.,]\d+)?)\s*%|%\s*(?<v>\d{1,3}(?:[.,]\d+)?)")]
    private static partial Regex PctRx();

    /// <summary>Percentage of a progress line, taken from the LAST match on that line.</summary>
    public static double? ParsePercent(string line)
    {
        var ms = PctRx().Matches(line);
        if (ms.Count == 0) return null;
        var v = ms[^1].Groups["v"].Value.Replace(',', '.');
        return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d is >= 0 and <= 100 ? d : null;
    }

    /// <summary>Forget live state; called when a new task starts.</summary>
    public void ResetLive() { lock (_gate) { _livePct = null; _liveLine = null; } }

    public (double? Pct, string? Line) Peek() { lock (_gate) return (_livePct, _liveLine); }

    private readonly object _gate = new();
    private readonly List<OutputOp> _ops = new();
    private StreamWriter? _log;
    private StringBuilder? _capture;
    private bool _lastWasProgress;
    private bool _lastWasBlank = true;
    private string? _pendingProgress;

    public void OpenLog(string path)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            _log = new StreamWriter(path, false, new UTF8Encoding(true)) { AutoFlush = true };
        }
    }

    public void CloseLog()
    {
        lock (_gate)
        {
            FlushProgress();
            _log?.Dispose();
            _log = null;
        }
    }

    public void BeginCapture() { lock (_gate) _capture = new StringBuilder(); }

    public string EndCapture()
    {
        lock (_gate)
        {
            FlushProgress();
            var s = _capture?.ToString() ?? "";
            _capture = null;
            return s;
        }
    }

    public List<OutputOp> Drain()
    {
        lock (_gate)
        {
            var copy = new List<OutputOp>(_ops);
            _ops.Clear();
            return copy;
        }
    }

    public void Write(string raw)
    {
        bool hadNul = raw.Contains('\0');
        raw = raw.Replace("\0", "");
        lock (_gate)
        {
            if (raw.Length == 0)
            {
                if (hadNul) return;                                     // NUL-only padding is not a blank line
                if (_lastWasBlank) return;
                Add("", false);
                return;
            }
            var t = raw.Trim();
            if (t.Length == 0) return;                                  // whitespace-only (progress line clearing)
            if (t.Length == 1 && "-\\|/".Contains(t[0])) return;       // spinner frame
            Add(raw.TrimEnd(), IsProgress(t));
        }
    }

    private static bool IsProgress(string t) => t.Contains('%') || t.Contains('█') || t.Contains('▒');

    private void Add(string text, bool progress)
    {
        if (progress && ParsePercent(text) is double pct) _livePct = pct;
        var tt = text.Trim();
        if (tt.Length > 0 && !tt.StartsWith("===")) _liveLine = tt;
        _ops.Add(new OutputOp(progress && _lastWasProgress, text));
        if (progress)
        {
            _pendingProgress = text;
        }
        else
        {
            FlushProgress();
            WriteFinal(text);
        }
        _lastWasProgress = progress;
        _lastWasBlank = text.Length == 0;
    }

    private void FlushProgress()
    {
        if (_pendingProgress == null) return;
        WriteFinal(_pendingProgress);
        _pendingProgress = null;
    }

    private void WriteFinal(string s)
    {
        _log?.WriteLine(s);
        _capture?.AppendLine(s);
    }
}
