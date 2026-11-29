using System.Text;
using System.Text.RegularExpressions;

namespace NextWin.Core.Apps;

/// <summary>How sure we are that an app is not needed.</summary>
public enum BloatLevel
{
    /// <summary>Ads, trials and apps almost nobody opens: removing them changes nothing else.</summary>
    Safe,
    /// <summary>Works fine and some people use it (camera, Xbox, Phone Link...): remove only if you do not.</summary>
    Careful
}

/// <summary>
/// One known app. <see cref="Id"/> names its texts ("Bl_{Id}" title, "Bl_{Id}_D" description). <see cref="Name"/> is the
/// package name Windows uses (Get-AppxPackage Name); with <see cref="Prefix"/> any package starting with it matches.
/// </summary>
public sealed record BloatSpec(string Id, string Name, BloatLevel Level, bool Prefix = false)
{
    public bool Matches(string packageName) => Prefix
        ? packageName.StartsWith(Name, StringComparison.OrdinalIgnoreCase)
        : packageName.Equals(Name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A Store (Appx) package as "Get-AppxPackage" / "Get-AppxProvisionedPackage" list it.</summary>
public sealed record AppxPackage(string Name, string? Version, bool NonRemovable, bool Provisioned);

/// <summary>A catalog app that is on this PC (installed for a user and/or provisioned for new users).</summary>
public sealed record BloatItem(BloatSpec Spec, string PackageName, string? Version, bool Installed, bool Provisioned);

/// <summary>
/// The apps the "Unneeded apps" tab may offer. It is an allow-list: only these are ever shown, so system parts
/// (Store, winget, frameworks, codecs, shell, sign-in, Xbox sign-in for games) can never be removed from here.
/// <see cref="IsProtected"/> is a second guard that the catalog is tested against.
/// </summary>
public static class BloatCatalog
{
    public static IReadOnlyList<BloatSpec> All { get; } = new BloatSpec[]
    {
        // ---- safe: ads, trials, apps Windows installs that almost nobody opens ----
        new("clipchamp", "Clipchamp.Clipchamp", BloatLevel.Safe),
        new("news", "Microsoft.BingNews", BloatLevel.Safe),
        new("weather", "Microsoft.BingWeather", BloatLevel.Safe),
        new("bingsearch", "Microsoft.BingSearch", BloatLevel.Safe),
        new("solitaire", "Microsoft.MicrosoftSolitaireCollection", BloatLevel.Safe),
        new("gethelp", "Microsoft.GetHelp", BloatLevel.Safe),
        new("tips", "Microsoft.Getstarted", BloatLevel.Safe),
        new("feedback", "Microsoft.WindowsFeedbackHub", BloatLevel.Safe),
        new("officehub", "Microsoft.MicrosoftOfficeHub", BloatLevel.Safe),
        new("maps", "Microsoft.WindowsMaps", BloatLevel.Safe),
        new("people", "Microsoft.People", BloatLevel.Safe),
        new("mail", "microsoft.windowscommunicationsapps", BloatLevel.Safe),
        new("cortana", "Microsoft.549981C3F5F10", BloatLevel.Safe),
        new("devhome", "Microsoft.Windows.DevHome", BloatLevel.Safe),
        new("family", "MicrosoftCorporationII.MicrosoftFamily", BloatLevel.Safe),
        new("mixedreality", "Microsoft.MixedReality.Portal", BloatLevel.Safe),
        new("viewer3d", "Microsoft.Microsoft3DViewer", BloatLevel.Safe),
        new("paint3d", "Microsoft.MSPaint", BloatLevel.Safe),
        new("skype", "Microsoft.SkypeApp", BloatLevel.Safe),
        new("movies", "Microsoft.ZuneVideo", BloatLevel.Safe),
        new("xboxold", "Microsoft.XboxApp", BloatLevel.Safe),
        new("powerautomate", "Microsoft.PowerAutomateDesktop", BloatLevel.Safe),
        new("teamsold", "MicrosoftTeams", BloatLevel.Safe),
        new("candycrush", "king.com.", BloatLevel.Safe, Prefix: true),
        new("disney", "Disney.", BloatLevel.Safe, Prefix: true),
        new("tiktok", "BytedancePte.Ltd.TikTok", BloatLevel.Safe),
        new("facebook", "Facebook.Facebook", BloatLevel.Safe),
        new("instagram", "Facebook.InstagramBeta", BloatLevel.Safe),
        new("primevideo", "AmazonVideo.PrimeVideo", BloatLevel.Safe),
        new("linkedin", "7EE7776C.LinkedInforWindows", BloatLevel.Safe),

        // ---- careful: useful to some people ----
        new("todo", "Microsoft.Todos", BloatLevel.Careful),
        new("stickynotes", "Microsoft.MicrosoftStickyNotes", BloatLevel.Careful),
        new("alarms", "Microsoft.WindowsAlarms", BloatLevel.Careful),
        new("recorder", "Microsoft.WindowsSoundRecorder", BloatLevel.Careful),
        new("camera", "Microsoft.WindowsCamera", BloatLevel.Careful),
        new("phonelink", "Microsoft.YourPhone", BloatLevel.Careful),
        new("quickassist", "MicrosoftCorporationII.QuickAssist", BloatLevel.Careful),
        new("mediaplayer", "Microsoft.ZuneMusic", BloatLevel.Careful),
        new("xbox", "Microsoft.GamingApp", BloatLevel.Careful),
        new("gamebar", "Microsoft.XboxGamingOverlay", BloatLevel.Careful),
        new("xboxspeech", "Microsoft.XboxSpeechToTextOverlay", BloatLevel.Careful),
        new("outlook", "Microsoft.OutlookForWindows", BloatLevel.Careful),
        new("copilot", "Microsoft.Copilot", BloatLevel.Careful),
        new("teams", "MSTeams", BloatLevel.Careful),
        new("onenote", "Microsoft.Office.OneNote", BloatLevel.Careful),
        new("spotify", "SpotifyAB.SpotifyMusic", BloatLevel.Careful),
    };

    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.DesktopAppInstaller", "Microsoft.Winget.Source",
        "Microsoft.SecHealthUI", "Microsoft.GamingServices", "Microsoft.XboxIdentityProvider", "Microsoft.Xbox.TCUI",
        "Microsoft.XboxGameCallableUI", "Microsoft.AAD.BrokerPlugin", "Microsoft.AccountsControl", "Microsoft.LockApp",
        "Microsoft.Windows.ShellExperienceHost", "Microsoft.Windows.StartMenuExperienceHost", "Microsoft.Windows.CloudExperienceHost",
        "Microsoft.Windows.Photos", "Microsoft.ScreenSketch", "Microsoft.WindowsNotepad", "Microsoft.WindowsCalculator",
        "Microsoft.WindowsTerminal", "Microsoft.Paint", "Microsoft.StartExperiencesApp", "Microsoft.Win32WebViewHost",
        "Microsoft.ECApp", "Microsoft.CredDialogHost", "Microsoft.BioEnrollment", "Microsoft.AsyncTextService",
        "windows.immersivecontrolpanel", "Windows.PrintDialog", "Microsoft.WidgetsPlatformRuntime", "Microsoft.OneDriveSync",
        "Microsoft.Services.Store.Engagement", "MicrosoftWindows.CrossDevice",
    };

    private static readonly string[] ProtectedPrefixes =
    {
        "Microsoft.VCLibs", "Microsoft.NET.", "Microsoft.UI.Xaml", "Microsoft.WindowsAppRuntime", "MicrosoftCorporationII.WinAppRuntime",
        "Microsoft.LanguageExperiencePack", "MicrosoftWindows.Client.", "Microsoft.MicrosoftEdge", "Microsoft.Windows.Apprep",
        "Microsoft.Windows.OOBE", "Microsoft.Windows.SecHealth", "Microsoft.Windows.Search", "Microsoft.Windows.ContentDeliveryManager",
    };

    /// <summary>True for packages Windows, the Store, winget or games need. Never offered for removal.</summary>
    public static bool IsProtected(string packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName)) return true;
        var n = packageName.Trim();
        if (ProtectedNames.Contains(n)) return true;
        if (ProtectedPrefixes.Any(p => n.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return true;
        // Image and video codecs (HEVC, HEIF, WebP, AV1...): photos and videos stop opening without them.
        return n.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) &&
               (n.EndsWith("Extension", StringComparison.OrdinalIgnoreCase) || n.EndsWith("Extensions", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The catalog apps found among the packages, safe ones first, each package once.</summary>
    public static List<BloatItem> Match(IEnumerable<AppxPackage> packages)
    {
        var byName = new Dictionary<string, (string Name, string? Version, bool Installed, bool Provisioned)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in packages)
        {
            if (p.NonRemovable || IsProtected(p.Name)) continue;
            byName.TryGetValue(p.Name, out var cur);
            byName[p.Name] = (cur.Name ?? p.Name, cur.Version ?? p.Version, cur.Installed || !p.Provisioned, cur.Provisioned || p.Provisioned);
        }
        var list = new List<BloatItem>();
        foreach (var spec in All)
            foreach (var (_, v) in byName.Where(kv => spec.Matches(kv.Key)).OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
                if (!list.Any(i => i.PackageName.Equals(v.Name, StringComparison.OrdinalIgnoreCase)))
                    list.Add(new BloatItem(spec, v.Name, v.Version, v.Installed, v.Provisioned));
        return list.OrderBy(i => i.Spec.Level).ToList();
    }
}

/// <summary>
/// Lists and removes Store apps through Windows PowerShell's Appx cmdlets. Scripts go in as -EncodedCommand so no name
/// is ever parsed by a shell; package names are checked against a strict pattern before they reach a script.
/// </summary>
public sealed partial class BloatRemover
{
    public const string Exe = "powershell.exe";
    private readonly IProcessRunner _runner;

    public BloatRemover(IProcessRunner runner) => _runner = runner;

    /// <summary>Package names are letters, digits, dot, dash and underscore only.</summary>
    public static bool IsSafeName(string name) => SafeName().IsMatch(name);

    public static string EncodedArgs(string script) =>
        "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    private const string Utf8 = "[Console]::OutputEncoding = [Text.Encoding]::UTF8\n";

    /// <summary>Lines "P|name|version|nonRemovable" (installed) and "V|name|version" (provisioned for new users).</summary>
    public static string ScanScript =>
        Utf8 +
        // -AllUsers and the provisioned list need administrator rights: without them fall back to this user, quietly.
        "$a = @(); try { $a = @(Get-AppxPackage -AllUsers -ErrorAction Stop) } catch { }\n" +
        "if ($a.Count -eq 0) { try { $a = @(Get-AppxPackage -ErrorAction Stop) } catch { } }\n" +
        "foreach ($x in $a) { if (-not $x.IsFramework) { 'P|' + $x.Name + '|' + $x.Version + '|' + $x.NonRemovable } }\n" +
        "$v = @(); try { $v = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop) } catch { }\n" +
        "foreach ($y in $v) { 'V|' + $y.DisplayName + '|' + $y.Version }\n";

    /// <summary>Removes every installed copy (all users, falling back to the current user) and optionally the provisioned copy.</summary>
    public static string RemoveScript(string name, bool alsoProvisioned)
    {
        if (!IsSafeName(name)) throw new ArgumentException("Invalid package name.", nameof(name));
        var sb = new StringBuilder(Utf8);
        sb.Append("$n = '").Append(name).Append("'; $ok = $true; $any = $false\n");
        sb.Append("$pk = @(); try { $pk = @(Get-AppxPackage -AllUsers -Name $n -ErrorAction Stop) } catch { }\n");
        sb.Append("if ($pk.Count -eq 0) { try { $pk = @(Get-AppxPackage -Name $n -ErrorAction Stop) } catch { } }\n");
        sb.Append("foreach ($x in $pk) {\n");
        sb.Append("  $any = $true\n");
        sb.Append("  try { Remove-AppxPackage -Package $x.PackageFullName -AllUsers -ErrorAction Stop; 'removed: ' + $x.PackageFullName }\n");
        sb.Append("  catch { try { Remove-AppxPackage -Package $x.PackageFullName -ErrorAction Stop; 'removed (this user): ' + $x.PackageFullName }\n");
        sb.Append("          catch { 'error: ' + $_.Exception.Message; $ok = $false } }\n");
        sb.Append("}\n");
        if (alsoProvisioned)
        {
            sb.Append("$pv = @(); try { $pv = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $_.DisplayName -eq $n }) }\n");
            sb.Append("catch { 'error: ' + $_.Exception.Message; $ok = $false }\n");
            sb.Append("foreach ($v in $pv) {\n");
            sb.Append("  $any = $true\n");
            sb.Append("  try { Remove-AppxProvisionedPackage -Online -PackageName $v.PackageName -AllUsers -ErrorAction Stop | Out-Null; 'new users: ' + $v.PackageName }\n");
            sb.Append("  catch { 'error: ' + $_.Exception.Message; $ok = $false }\n");
            sb.Append("}\n");
        }
        sb.Append("if (-not $any) { 'not installed: ' + $n }\n");
        sb.Append("if ($ok) { exit 0 } else { exit 1 }\n");
        return sb.ToString();
    }

    public static List<AppxPackage> ParseScan(IEnumerable<string> lines)
    {
        var list = new List<AppxPackage>();
        foreach (var raw in lines)
        {
            var parts = raw.Trim().Split('|');
            if (parts.Length < 3 || parts[1].Length == 0) continue;
            if (parts[0] == "P")
                list.Add(new AppxPackage(parts[1], Blank(parts[2]), parts.Length > 3 && parts[3].Equals("True", StringComparison.OrdinalIgnoreCase), false));
            else if (parts[0] == "V")
                list.Add(new AppxPackage(parts[1], Blank(parts[2]), false, true));
        }
        return list;
    }

    private static string? Blank(string s) => s.Length == 0 ? null : s;

    public async Task<List<BloatItem>> ScanAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        int code = await _runner.RunAsync(Exe, EncodedArgs(ScanScript), l => { lock (lines) lines.Add(l); }, ct);
        List<AppxPackage> packages;
        lock (lines) packages = ParseScan(lines);
        if (code != 0 && packages.Count == 0) throw new InvalidOperationException($"PowerShell exit code {code}");
        return BloatCatalog.Match(packages);
    }

    /// <summary>True when every copy was removed (or nothing was left to remove).</summary>
    public async Task<bool> RemoveAsync(BloatItem item, bool alsoProvisioned, Action<string> onLine, CancellationToken ct)
    {
        if (BloatCatalog.IsProtected(item.PackageName) || !IsSafeName(item.PackageName)) return false;
        int code = await _runner.RunAsync(Exe, EncodedArgs(RemoveScript(item.PackageName, alsoProvisioned)), onLine, ct);
        return code == 0;
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeName();
}
