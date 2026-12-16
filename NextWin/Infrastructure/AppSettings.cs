using System.Text.Json;
using NextWin.Core.Backup;

namespace NextWin.Infrastructure;

public static class AppPaths
{
    public static string Root { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "nextwin");
    public static string LogDir { get; } = Path.Combine(Root, "logs");
    public static string SettingsFile { get; } = Path.Combine(Root, "settings.json");
    /// <summary>Original registry values saved by the Settings page before the first change of each tweak.</summary>
    public static string TweakBackupFile { get; } = Path.Combine(Root, "tweak-backups.json");
}

public sealed class AppSettings
{
    public string? Language { get; set; }
    public string? ReportDir { get; set; }
    /// <summary>Create a System Restore point before nextwin changes the system (tweaks, maintenance, profile). On by default.</summary>
    public bool AutoRestorePoint { get; set; } = true;
    /// <summary>The user's own folders searched for installers (My apps › Setup files).</summary>
    public List<string> SetupFolders { get; set; } = new();
    /// <summary>My apps › Back up files: the folders, the disk last used (its marker id), the skip list (null = default).</summary>
    public List<BackupFolder>? BackupFolders { get; set; }
    /// <summary>The first folder: all that versions up to 1.3.0 know.</summary>
    public string? BackupSource { get; set; }
    public string? BackupDiskId { get; set; }
    /// <summary>The backup folder the user chose: its drive ("D:\\") and the folder on it; null = "ProjelerYedek".</summary>
    public string? BackupTargetRoot { get; set; }
    public string? BackupTargetFolder { get; set; }
    public string? BackupExcludes { get; set; }
    public int BackupKeepDays { get; set; } = 30;
    /// <summary>My apps › Phone: where the gallery goes, and folders whose pictures count as backed up.</summary>
    public string? PhoneTarget { get; set; }
    public List<string>? PhoneAlsoIn { get; set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile)) ?? new AppSettings();
        }
        catch { /* corrupt settings: fall back to defaults */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(AppPaths.SettingsFile,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* non-fatal */ }
    }
}
