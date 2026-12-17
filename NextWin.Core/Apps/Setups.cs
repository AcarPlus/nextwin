using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using NextWin.Core.IO;
using NextWin.Core.Registry;

namespace NextWin.Core.Apps;

/// <summary>Where a setup file was found.</summary>
public enum SetupOrigin { Downloads, PackageCache, Registry, UserFolder, Picked }

/// <summary>A folder to look for setup files in.</summary>
public sealed record SetupRoot(string Path, SetupOrigin Origin, bool Recurse = true);

/// <summary>An installer on disk (.exe / .msi) with what its version resource says about it.</summary>
public sealed record SetupFile(string Path, long Length, DateTime LastWriteUtc, SetupOrigin Origin,
    string? Product = null, string? Company = null, string? Description = null, string? Version = null)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>Reads the version resource of a file (product, company, description, version). Faked in tests.</summary>
public interface IFileDetails
{
    (string? Product, string? Company, string? Description, string? Version) Read(string path);
}

public sealed class WindowsFileDetails : IFileDetails
{
    public (string? Product, string? Company, string? Description, string? Version) Read(string path)
    {
        try
        {
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return default;
            var v = FileVersionInfo.GetVersionInfo(path);
            return (Clean(v.ProductName), Clean(v.CompanyName), Clean(v.FileDescription), Clean(v.ProductVersion ?? v.FileVersion));
        }
        catch { return default; }
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// Finds the installers of apps that were installed by hand: in Downloads, in "ProgramData\Package Cache" (where many
/// installers keep a full copy), in the folders installers registered as InstallSource and in folders the user adds.
/// A file belongs to an app when the app's name is in its product name, description or file name.
/// </summary>
public sealed class SetupFinder
{
    public const int MaxFiles = 20000;
    private readonly IFileSystem _fs;
    private readonly IFileDetails _details;

    public SetupFinder(IFileSystem fs, IFileDetails details) { _fs = fs; _details = details; }

    public static bool IsSetupFile(string path) =>
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".msix", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".msixbundle", StringComparison.OrdinalIgnoreCase);

    /// <summary>The default places: Downloads and the Package Cache.</summary>
    public static List<SetupRoot> DefaultRoots()
    {
        var list = new List<SetupRoot>();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0) list.Add(new SetupRoot(System.IO.Path.Combine(profile, "Downloads"), SetupOrigin.Downloads));
        var data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (data.Length > 0) list.Add(new SetupRoot(System.IO.Path.Combine(data, "Package Cache"), SetupOrigin.PackageCache));
        return list;
    }

    private static readonly (RegHive Hive, string Path)[] UninstallRoots =
    {
        (RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
    };

    /// <summary>Folders installers registered as "InstallSource" (not searched below; never a drive root or Windows itself).</summary>
    public static List<SetupRoot> RegistryRoots(IRegistryStore reg)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, root) in UninstallRoots)
        {
            IReadOnlyList<string> subs;
            try { subs = reg.SubKeyNames(hive, root); } catch { continue; }
            foreach (var sub in subs)
            {
                try
                {
                    var src = reg.Get(hive, root + "\\" + sub, "InstallSource")?.Text?.Trim().Trim('"');
                    if (string.IsNullOrEmpty(src) || !System.IO.Path.IsPathFullyQualified(src) || src.StartsWith(@"\\")) continue;
                    var full = src.TrimEnd('\\');
                    if (System.IO.Path.GetPathRoot(full)?.TrimEnd('\\').Equals(full, StringComparison.OrdinalIgnoreCase) == true) continue;
                    var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                    if (win.Length > 0 && full.StartsWith(win, StringComparison.OrdinalIgnoreCase)) continue;
                    set.Add(full);
                }
                catch { /* one unreadable entry must not stop the scan */ }
            }
        }
        return set.Select(p => new SetupRoot(p, SetupOrigin.Registry, Recurse: false)).ToList();
    }

    /// <summary>Every .exe / .msi under the roots (each file once), with its version details.</summary>
    public List<SetupFile> Collect(IEnumerable<SetupRoot> roots, CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<SetupFile>();
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root.Path) || !_fs.DirectoryExists(root.Path)) continue;
            foreach (var f in _fs.EnumerateFiles(root.Path))
            {
                ct.ThrowIfCancellationRequested();
                if (!IsSetupFile(f.Path)) continue;
                if (!root.Recurse && !string.Equals(System.IO.Path.GetDirectoryName(f.Path)?.TrimEnd('\\'), root.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(f.Path)) continue;
                var d = _details.Read(f.Path);
                list.Add(new SetupFile(f.Path, f.Length, f.LastWriteUtc, root.Origin, d.Product, d.Company, d.Description, d.Version));
                if (list.Count >= MaxFiles) return list;
            }
        }
        return list;
    }

    /// <summary>A file the user picked by hand.</summary>
    public SetupFile Describe(string path, long length, DateTime lastWriteUtc)
    {
        var d = _details.Read(path);
        return new SetupFile(path, length, lastWriteUtc, SetupOrigin.Picked, d.Product, d.Company, d.Description, d.Version);
    }

    private static readonly HashSet<string> GenericWords = new(StringComparer.Ordinal)
    {
        "setup", "installer", "install", "installation", "x64", "x86", "64", "32", "bit", "win", "win64", "win32", "windows",
        "en", "us", "tr", "full", "the", "for", "and", "app", "application", "inc", "llc", "ltd", "corporation", "corp", "msi", "exe",
        "nsis", "inno", "kurulum", "user", "system", "amd64", "arm64", "online", "offline", "web", "latest", "release", "portable",
    };

    private static HashSet<string> Words(string? s) =>
        AppRules.Normalize(AppSearch.Fold(s ?? "")).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> KeyWords(string? s)
    {
        var w = Words(s);
        w.RemoveWhere(x => GenericWords.Contains(x) || x.All(char.IsDigit));
        return w;
    }

    /// <summary>How well a file fits an app: 0 = not this app's installer; higher is better.</summary>
    public static int Score(AppEntry app, SetupFile f)
    {
        var name = KeyWords(app.Name);
        if (name.Count == 0) return 0;
        var product = KeyWords(f.Product);
        var desc = KeyWords(f.Description);
        var file = KeyWords(System.IO.Path.GetFileNameWithoutExtension(f.Path).Replace('_', ' ').Replace('-', ' ').Replace('.', ' '));

        int score;
        if (product.Count > 0 && product.SetEquals(name)) score = 100;
        else if (product.Count > 0 && name.IsSubsetOf(product)) score = 90;
        // "Mozilla Firefox (x64)" vs product "Firefox": fine. "NVIDIA HD Audio Driver" vs "NVIDIA App": not the same program.
        else if (product.Count > 0 && product.IsSubsetOf(name) && product.Sum(w => w.Length) >= 4 && name.Count(w => !product.Contains(w)) <= 1) score = 80;
        else if (desc.Count > 0 && name.IsSubsetOf(desc)) score = 75;
        else if (name.IsSubsetOf(file)) score = 65;
        else return 0;

        var company = Words(f.Company);
        var publisher = KeyWords(app.Publisher);
        if (publisher.Count > 0 && company.Overlaps(publisher)) score += 10;
        if (!string.IsNullOrEmpty(app.Version) && !string.IsNullOrEmpty(f.Version) &&
            AppRules.CleanVersion(f.Version)?.StartsWith(app.Version, StringComparison.OrdinalIgnoreCase) == true) score += 15;
        var plain = AppSearch.Fold(f.FileName + " " + f.Description);
        if (f.Path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) || plain.Contains("setup") || plain.Contains("install")) score += 5;
        return score;
    }

    /// <summary>The best installer for the app, or null.</summary>
    public static SetupFile? Best(AppEntry app, IEnumerable<SetupFile> files) =>
        files.Select(f => (f, s: Score(app, f))).Where(x => x.s > 0)
            .OrderByDescending(x => x.s).ThenByDescending(x => x.f.LastWriteUtc).Select(x => x.f).FirstOrDefault();
}

/// <summary>One installer in a collected setups folder or zip.</summary>
public sealed class SetupManifestItem
{
    public string Name { get; set; } = "";
    public string? Publisher { get; set; }
    public string? Version { get; set; }
    /// <summary>File name inside the folder / zip (no path).</summary>
    public string File { get; set; } = "";
    public long Size { get; set; }
}

/// <summary>"nextwin-setups.json": which installer belongs to which app. Holds no paths of the PC it was made on.</summary>
public sealed class SetupManifest
{
    public const string FileName = "nextwin-setups.json";
    public const string FormatName = "nextwin-setups";
    public const int CurrentVersion = 1;

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = CurrentVersion;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public List<SetupManifestItem> Items { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Parses a manifest and drops entries whose file name is not a plain installer name (never a path).</summary>
    public static SetupManifest Parse(string json)
    {
        SetupManifest? m;
        try { m = JsonSerializer.Deserialize<SetupManifest>(json, Json); }
        catch (JsonException ex) { throw new InvalidDataException("Not a nextwin setups file.", ex); }
        if (m == null || m.Format != FormatName) throw new InvalidDataException("Not a nextwin setups file.");
        if (m.Version > CurrentVersion) throw new InvalidDataException("Saved by a newer nextwin.");
        m.Items = (m.Items ?? new()).Where(i => i != null && !string.IsNullOrWhiteSpace(i.Name) && IsPlainSetupName(i.File)).ToList();
        return m;
    }

    public static bool IsPlainSetupName(string? file) =>
        !string.IsNullOrWhiteSpace(file) && file == System.IO.Path.GetFileName(file) && file != ".." && file.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0
        && SetupFinder.IsSetupFile(file);
}

public sealed record SetupPick(AppEntry App, string SourcePath, long Size);

/// <summary>
/// Optional extras for a collection: winget apps whose installers winget downloads, a profile file, and nextwin itself
/// (the running single-file exe), so the new PC only has to start NextWin.exe from the folder.
/// With <see cref="Downloads"/> nextwin downloads the winget installers itself and keeps them; winget only steps in where that fails.
/// </summary>
public sealed record CollectExtras(IReadOnlyList<AppEntry> WingetApps, IProcessRunner? Runner, string? ProfileJson, string? SelfExe = null,
    SetupDownloader? Downloads = null, Action<CollectStatus>? Status = null, string? ArchiveText = null);
public sealed record CollectResult(string Output, int Copied, int Failed, long Bytes, bool Zipped);

/// <summary>Copies the chosen installers into one dated folder with a manifest (and the app list), optionally zips it.</summary>
public static class SetupCollector
{
    public const string AppListName = "nextwin-uygulamalar.json";

    public static string FolderName(DateTime local) => $"nextwin-kurulumlar-{local:yyyy-MM-dd}";

    public const string ProfileName = "nextwin-profil.json";
    public const string SelfName = "NextWin.exe";

    /// <summary>"winget download" arguments for one package (exact id, winget source, no prompts, only the package itself).</summary>
    public static string WingetDownloadArgs(string id, string dir) =>
        $"download --id \"{id}\" --exact --source winget --download-directory \"{dir.TrimEnd('\\')}\" " +
        "--skip-dependencies --accept-source-agreements --accept-package-agreements --disable-interactivity";

    public static async Task<CollectResult> CollectAsync(IReadOnlyList<SetupPick> picks, string folder, bool zip, string? appListJson,
        Action<int, int, string> progress, Action<string> log, CancellationToken ct, CollectExtras? extras = null)
    {
        Directory.CreateDirectory(folder);
        var wingetApps = extras?.Runner == null ? new List<AppEntry>()
            : extras.WingetApps.Where(a => a.Source == AppSource.Winget && a.PackageId != null && AppRules.IsSafePackageId(a.PackageId)).ToList();
        int grand = picks.Count + wingetApps.Count, done = 0;
        var manifest = new SetupManifest();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(folder)) used.Add(Path.GetFileName(f));
        int copied = 0, failed = 0;
        long bytes = 0, doneBytes = 0, totalBytes = picks.Sum(p => p.Size);

        var speed = new SpeedWindow();
        long fetched = 0, told = 0;
        void Tell(CollectStage stage, string name, long at = 0, long size = 0, bool now = true)
        {
            if (extras?.Status == null || (!now && Environment.TickCount64 - told < 250)) return;
            told = Environment.TickCount64;
            extras.Status(new CollectStatus(stage, done, grand, name, at, size, doneBytes + at, totalBytes,
                stage == CollectStage.Downloading ? speed.Add(told, fetched) : 0));
        }
        void Add(AppEntry app, string name, string? version, string how)
        {
            var size = new FileInfo(Path.Combine(folder, name)).Length;
            manifest.Items.Add(new SetupManifestItem { Name = app.Name, Publisher = app.Publisher, Version = version, File = name, Size = size });
            copied++;
            bytes += size;
            log("✓ " + app.Name + how + " → " + name);
        }

        // What there is to download, so the whole size is known from the start; what an earlier package downloaded comes first.
        var downloads = extras?.Downloads;
        IReadOnlyDictionary<string, InstallerInfo> infos = new Dictionary<string, InstallerInfo>();
        if (downloads != null && wingetApps.Count > 0)
        {
            void Checked(int n) => extras!.Status?.Invoke(new CollectStatus(CollectStage.Checking, n, wingetApps.Count, "", 0, 0, 0, 0, 0));
            Checked(0);
            downloads.Cache.Prune();
            infos = await downloads.ResolveAsync(wingetApps, Checked, ct);
            wingetApps = wingetApps.OrderBy(a => infos.TryGetValue(a.PackageId!, out var i) && downloads.Cache.Find(a.PackageId!, i.Sha256) != null ? 0 : 1).ToList();
            totalBytes += wingetApps.Sum(a => infos.TryGetValue(a.PackageId!, out var i) && !i.Archive ? i.Size : 0);
        }

        foreach (var p in picks)
        {
            ct.ThrowIfCancellationRequested();
            progress(done, grand, p.App.Name);
            Tell(CollectStage.Copying, p.App.Name);
            var name = UniqueName(Path.GetFileName(p.SourcePath), used);
            try
            {
                var dest = Path.Combine(folder, name);
                await using (var src = new FileStream(p.SourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, true))
                await using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, true))
                    await src.CopyToAsync(dst, 1 << 20, ct);
                Add(p.App, name, p.App.Version, "");
            }
            catch (OperationCanceledException) { TryDelete(Path.Combine(folder, name)); throw; }
            catch (Exception ex)
            {
                used.Remove(name);
                failed++;
                log("✗ " + p.App.Name + ": " + ex.Message);
            }
            done++;
            doneBytes += p.Size;
        }

        foreach (var app in wingetApps)
        {
            ct.ThrowIfCancellationRequested();
            progress(done, grand, app.Name);
            var info = infos.GetValueOrDefault(app.PackageId!);
            long expected = info is { Archive: false } ? info.Size : 0;
            try
            {
                if (info is { Archive: true }) throw new NotSupportedException(extras!.ArchiveText ?? info.Extension);
                if (info == null || !await FromDownloadAsync(app, info)) await FromWingetAsync(app);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { failed++; log("✗ " + app.Name + ": " + ex.Message); }
            done++;
            doneBytes += expected;
        }

        // True = the installer is in the package; false = winget itself should try.
        async Task<bool> FromDownloadAsync(AppEntry app, InstallerInfo info)
        {
            var id = app.PackageId!;
            for (int round = 0; round < 2; round++) // twice: a damaged kept file is downloaded again
            {
                var kept = downloads!.Cache.Find(id, info.Sha256);
                bool fresh = kept == null;
                if (kept == null)
                {
                    long before = -1, size = info.Size;
                    Tell(CollectStage.Downloading, app.Name, 0, size);
                    try
                    {
                        kept = await downloads.DownloadAsync(id, info, (at, all) =>
                        {
                            if (before < 0 || at < before) before = at; // what was there already is not speed
                            fetched += at - before;
                            before = at;
                            if (all > 0 && all != size) { totalBytes += all - size; size = all; }
                            Tell(CollectStage.Downloading, app.Name, at, size, now: false);
                        }, ct);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or HttpIOException or NotSupportedException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
                    {
                        return false;
                    }
                    finally { totalBytes += info.Size - size; }
                }
                else Tell(CollectStage.Copying, app.Name);
                var name = UniqueName(SafeFileName(app.Name + (info.Version is { Length: > 0 } v ? "_" + v : "")) + Path.GetExtension(kept), used);
                if (await SetupDownloader.CopyCheckedAsync(kept, Path.Combine(folder, name), info.Sha256, ct))
                {
                    Add(app, name, info.Version ?? app.Version, fresh ? " (winget)" : " (↺)");
                    return true;
                }
                used.Remove(name);
            }
            return false;
        }

        // winget downloads into a scratch folder; only the installer is kept.
        async Task FromWingetAsync(AppEntry app)
        {
            Tell(CollectStage.Downloading, app.Name);
            var tmp = Path.Combine(folder, ".winget-" + done);
            try
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                int code = await extras!.Runner!.RunAsync("winget", WingetDownloadArgs(app.PackageId!, tmp), _ => { }, ct);
                // Only the top folder: what the package depends on lands in a folder below and may be bigger than the app.
                var file = Directory.Exists(tmp)
                    ? Directory.EnumerateFiles(tmp).Where(SetupFinder.IsSetupFile).OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault()
                    : null;
                if (file == null) throw new InvalidDataException("winget " + code);
                var name = UniqueName(Path.GetFileName(file), used);
                File.Move(file, Path.Combine(folder, name));
                Add(app, name, app.Version, " (winget)");
            }
            finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { } }
        }

        progress(grand, grand, "");
        if (extras?.SelfExe is { } self && File.Exists(self))
        {
            try
            {
                var dest = Path.Combine(folder, SelfName);
                if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                {
                    await using (var src = new FileStream(self, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, true))
                    await using (var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
                        await src.CopyToAsync(dst, 1 << 20, ct);
                }
                log("✓ nextwin → " + SelfName);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { log("✗ nextwin: " + ex.Message); }
        }
        await File.WriteAllTextAsync(Path.Combine(folder, SetupManifest.FileName), manifest.ToJson(), ct);
        if (appListJson != null) await File.WriteAllTextAsync(Path.Combine(folder, AppListName), appListJson, ct);
        if (extras?.ProfileJson != null) await File.WriteAllTextAsync(Path.Combine(folder, ProfileName), extras.ProfileJson, ct);

        if (!zip) return new CollectResult(folder, copied, failed, bytes, false);
        var zipPath = folder.TrimEnd('\\') + ".zip";
        log("zip: " + zipPath);
        TryDelete(zipPath);
        doneBytes = 0;
        try { await ZipAsync(folder, zipPath, (at, all) => { totalBytes = all; Tell(CollectStage.Zipping, "", at, all, now: false); }, ct); }
        catch { TryDelete(zipPath); throw; }
        try { Directory.Delete(folder, recursive: true); } catch { /* the zip is complete; a leftover folder is harmless */ }
        return new CollectResult(zipPath, copied, failed, new FileInfo(zipPath).Length, true);
    }

    private static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        return s.Length == 0 ? "setup" : s.Length > 100 ? s[..100] : s;
    }

    /// <summary>Packs the folder without compressing: installers are compressed already, trying again takes minutes and saves nothing.</summary>
    private static async Task ZipAsync(string folder, string zipPath, Action<long, long> progress, CancellationToken ct)
    {
        var files = new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
        long all = files.Sum(f => f.Length), at = 0;
        var buffer = new byte[1 << 20];
        await using var output = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, true);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create);
        foreach (var f in files)
        {
            var entry = archive.CreateEntry(Path.GetRelativePath(folder, f.FullName).Replace('\\', '/'), CompressionLevel.NoCompression);
            entry.LastWriteTime = f.LastWriteTime.Year is >= 1980 and <= 2107 ? f.LastWriteTime : new DateTime(1980, 1, 1);
            await using var src = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 0, true);
            await using var dst = entry.Open();
            int n;
            while ((n = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                at += n;
                progress(at, all);
            }
        }
    }

    internal static string UniqueName(string name, HashSet<string> used)
    {
        var baseName = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var candidate = name;
        for (int n = 2; used.Contains(candidate); n++) candidate = $"{baseName} ({n}){ext}";
        used.Add(candidate);
        return candidate;
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}

/// <summary>
/// A collected package on the new PC: when NextWin.exe starts from a folder that holds a collection (installers manifest
/// plus the profile or app list), that list opens by itself in "Restore from a list".
/// </summary>
public static class SetupPackage
{
    /// <summary>The list to open for the folder nextwin was started from (profile first), or null when it is no package.</summary>
    public static string? StartList(string? dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, SetupManifest.FileName))) return null;
            foreach (var name in new[] { SetupCollector.ProfileName, SetupCollector.AppListName })
            {
                var p = Path.Combine(dir, name);
                if (File.Exists(p)) return p;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    /// <summary>
    /// The running exe when it can be copied on its own (published single-file build), else null: a framework-dependent
    /// build has NextWin.dll next to it and would not start without it.
    /// </summary>
    public static string? CopyableExe(string? processPath)
    {
        if (string.IsNullOrEmpty(processPath) || !File.Exists(processPath)) return null;
        var dir = Path.GetDirectoryName(processPath);
        if (dir == null || File.Exists(Path.Combine(dir, Path.GetFileNameWithoutExtension(processPath) + ".dll"))) return null;
        return processPath;
    }
}

/// <summary>A collected setups folder or zip opened on the new PC: finds an app's installer and gets it ready to run.</summary>
public sealed class SetupLibrary
{
    private SetupLibrary(string source, bool isZip, SetupManifest manifest)
    {
        Source = source; IsZip = isZip; Manifest = manifest;
    }

    public string Source { get; }
    public bool IsZip { get; }
    public SetupManifest Manifest { get; }
    public string DisplayName => Path.GetFileName(Source.TrimEnd('\\'));

    /// <summary>Opens a setups folder, its manifest file, or a zip made by nextwin. Null when it is none of these.</summary>
    public static SetupLibrary? TryOpen(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (Directory.Exists(path))
            {
                var m = Path.Combine(path, SetupManifest.FileName);
                return File.Exists(m) ? new SetupLibrary(path, false, SetupManifest.Parse(File.ReadAllText(m))) : null;
            }
            if (!File.Exists(path)) return null;
            if (Path.GetFileName(path).Equals(SetupManifest.FileName, StringComparison.OrdinalIgnoreCase))
                return new SetupLibrary(Path.GetDirectoryName(path)!, false, SetupManifest.Parse(File.ReadAllText(path)));
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var z = ZipFile.OpenRead(path);
                var e = z.GetEntry(SetupManifest.FileName);
                if (e == null) return null;
                using var r = new StreamReader(e.Open());
                return new SetupLibrary(path, true, SetupManifest.Parse(r.ReadToEnd()));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        return null;
    }

    /// <summary>Looks next to an app list: the list's own folder, then "nextwin-kurulumlar-*" folders / zips there (newest first).</summary>
    public static SetupLibrary? FindNear(string listFile)
    {
        var dir = Path.GetDirectoryName(listFile);
        if (string.IsNullOrEmpty(dir)) return null;
        var own = TryOpen(dir);
        if (own != null) return own;
        try
        {
            var candidates = Directory.EnumerateFileSystemEntries(dir, "nextwin-kurulumlar-*")
                .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase);
            foreach (var c in candidates)
                if (TryOpen(c) is { } lib) return lib;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>The installer saved for this app (same name; publisher breaks ties).</summary>
    public SetupManifestItem? Find(AppEntry app)
    {
        var key = AppRules.Normalize(app.Name);
        var same = Manifest.Items.Where(i => AppRules.Normalize(i.Name) == key).ToList();
        return same.FirstOrDefault(i => string.Equals(i.Publisher, app.Publisher, StringComparison.OrdinalIgnoreCase)) ?? same.FirstOrDefault();
    }

    /// <summary>Full path of the installer ready to run: inside the folder, or extracted from the zip into <paramref name="tempDir"/>.</summary>
    public string Prepare(SetupManifestItem item, string tempDir)
    {
        if (!SetupManifest.IsPlainSetupName(item.File)) throw new InvalidDataException("Invalid setup file name.");
        if (!IsZip)
        {
            var p = Path.Combine(Source, item.File);
            if (!File.Exists(p)) throw new FileNotFoundException("Setup file not found.", p);
            return p;
        }
        using var z = ZipFile.OpenRead(Source);
        var e = z.GetEntry(item.File) ?? throw new FileNotFoundException("Setup file not in the zip.", item.File);
        Directory.CreateDirectory(tempDir);
        var dest = Path.Combine(tempDir, item.File);
        e.ExtractToFile(dest, overwrite: true);
        return dest;
    }
}
