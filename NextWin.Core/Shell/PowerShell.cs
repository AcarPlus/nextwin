using System.Text;

namespace NextWin.Core.Shell;

/// <summary>
/// Builds Windows PowerShell 5.1 command lines. Scripts go in as -EncodedCommand (UTF-16 Base64), so no quoting rules
/// apply, and they switch the console to UTF-8 first so <see cref="Apps.ProcessRunner"/>'s default decoding is right.
/// Scripts print "NEXTWIN:" marker lines; everything else (progress, localized messages) is only for the log.
/// </summary>
public static class PowerShell
{
    public const string Exe = "powershell";
    public const string Marker = "NEXTWIN:";

    private const string Prelude =
        "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; " +
        "try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }\n";

    public static string Args(string script) =>
        "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " +
        Convert.ToBase64String(Encoding.Unicode.GetBytes(Prelude + script));

    /// <summary>Decodes the script back from <see cref="Args"/> (tests and the log).</summary>
    public static string? Decode(string args)
    {
        const string flag = "-EncodedCommand ";
        int i = args.IndexOf(flag, StringComparison.Ordinal);
        if (i < 0) return null;
        try { return Encoding.Unicode.GetString(Convert.FromBase64String(args[(i + flag.Length)..].Trim())); }
        catch (FormatException) { return null; }
    }

    /// <summary>A single-quoted PowerShell string literal (quotes doubled).</summary>
    public static string Quote(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>The text after "NEXTWIN:&lt;tag&gt;" on the first marker line with that tag, or null.</summary>
    public static string? FindMarker(IEnumerable<string> lines, string tag)
    {
        var prefix = Marker + tag;
        foreach (var raw in lines)
        {
            var l = raw.Trim();
            if (l.StartsWith(prefix, StringComparison.Ordinal)) return l[prefix.Length..].Trim();
        }
        return null;
    }
}
