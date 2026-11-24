using System.Text;
using System.Text.RegularExpressions;

namespace NextWin.Core.Apps;

/// <summary>Filtering and matching rules shared by the scanner, the merger and the snapshot loader.</summary>
public static partial class AppRules
{
    // Runtimes, SDK parts, updates and other pieces that come with something else: never shown.
    [GeneratedRegex(@"^(Microsoft Visual C\+\+ (\d{4}|v\d+).*(Redistributable|Runtime|Additional|Minimum)" +
                    @"|Microsoft \.NET( Core)?( \d.*)? (Runtime|Host|Host FX Resolver|SDK|Targeting Pack|Toolset|Templates|Manifest|AppHost Pack|Workload)" +
                    @"|Microsoft ASP\.NET Core .*(Runtime|Shared Framework|Targeting Pack)" +
                    @"|Microsoft Windows Desktop Runtime" +
                    @"|Windows Software Development Kit" +
                    @"|Windows SDK (AddOn|Desktop|Signing|for Windows Store)" +
                    @"|(Security )?Update for " +
                    @"|Hotfix for " +
                    @"|Microsoft Update Health Tools" +
                    @"|Microsoft Edge WebView2 Runtime" +
                    @"|Microsoft GameInput" +
                    @"|vs_[A-Za-z]" +
                    @"|Microsoft Visual Studio Installer" +
                    @"|Windows Driver Package - )" +
                    @"|\(KB\d{6,}\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoiseName();

    private static readonly string[] NoiseIdPrefixes =
    {
        "Microsoft.VCRedist", "Microsoft.VCLibs", "Microsoft.UI.Xaml", "Microsoft.DotNet.Runtime",
        "Microsoft.DotNet.DesktopRuntime", "Microsoft.DotNet.AspNetCore", "Microsoft.DotNet.HostingBundle",
        "Microsoft.WindowsAppRuntime", "Microsoft.EdgeWebView2Runtime", "Microsoft.AppInstaller",
        "Microsoft.NET.Native", "Microsoft.Services.Store.Engagement"
    };

    // Ships with Windows: reinstalling it is pointless.
    private static readonly string[] BuiltInIds = { "Microsoft.Edge", "Microsoft.EdgeUpdate" };

    public static bool IsNoiseName(string name) => string.IsNullOrWhiteSpace(name) || NoiseName().IsMatch(name);

    public static bool IsNoiseId(string id) =>
        NoiseIdPrefixes.Any(p => id.StartsWith(p, StringComparison.OrdinalIgnoreCase)) ||
        BuiltInIds.Any(b => string.Equals(b, id, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,127}$")]
    private static partial Regex SafeId();

    /// <summary>winget ids ("7zip.7zip", "Notepad++.Notepad++") and Store ids ("9NBLGGH4NNS1") only: nothing a command line could abuse.</summary>
    public static bool IsSafePackageId(string id) => SafeId().IsMatch(id);

    public static bool IsWebLink(string? s) =>
        Uri.TryCreate(s?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);

    [GeneratedRegex(@"\b(v?\d+([._]\d+)+[a-z]?|x64|x86|amd64|arm64|64-bit|32-bit|64 bit|32 bit)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionNoise();

    /// <summary>Name key for matching "7-Zip 26.06 (x64)" with "7-Zip 24.08 (x64 edition)": lowercase, no versions/arch/punctuation.</summary>
    public static string Normalize(string name)
    {
        var s = VersionNoise().Replace(name.ToLowerInvariant(), " ");
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        s = sb.ToString().Replace(" edition ", " ").Trim();
        if (s.EndsWith(" edition")) s = s[..^8];
        return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>A readable name for a package that only has an id: "Mozilla.Firefox" → "Firefox".</summary>
    public static string PrettyName(string id)
    {
        var parts = id.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? string.Join(' ', parts.Skip(1)) : id;
    }

    /// <summary>"&lt; 1.2.3" / "&gt; 1.2" / "Unknown" from winget list become plain or null.</summary>
    public static string? CleanVersion(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        v = v.Trim().TrimStart('<', '>').Trim();
        return v.Length == 0 || v.Equals("Unknown", StringComparison.OrdinalIgnoreCase) || v.Equals("Bilinmiyor", StringComparison.OrdinalIgnoreCase)
            ? null : v;
    }
}
