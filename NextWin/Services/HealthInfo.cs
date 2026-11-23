using System.Runtime.InteropServices;
using Microsoft.Win32;
using NextWin.Infrastructure;

namespace NextWin.Services;

public sealed record HealthSnapshot(
    string WinName, string WinVersion, string WinBuild,
    double DiskUsedPct, double DiskFreeGb, double DiskTotalGb,
    double MemTotalGb, double MemUsedPct, DateTime? LastMaintenance);

public static class HealthInfo
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemStatus
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemStatus s);

    public static HealthSnapshot Collect()
    {
        string name = "Windows", ver = "", build = "";
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            name = k?.GetValue("ProductName") as string ?? "Windows";
            ver = k?.GetValue("DisplayVersion") as string ?? k?.GetValue("ReleaseId") as string ?? "";
            var cb = k?.GetValue("CurrentBuild") as string ?? "";
            var ubr = k?.GetValue("UBR");
            build = ubr != null ? $"{cb}.{ubr}" : cb;
            if (int.TryParse(cb, out var n) && n >= 22000) name = name.Replace("Windows 10", "Windows 11");
        }
        catch { /* best effort */ }

        double used = 0, free = 0, total = 0;
        try
        {
            var d = new DriveInfo("C");
            total = d.TotalSize / 1073741824.0;
            free = d.AvailableFreeSpace / 1073741824.0;
            used = total > 0 ? (total - free) / total * 100 : 0;
        }
        catch { /* ignore */ }

        double memTotal = 0, memPct = 0;
        try
        {
            var m = new MemStatus { dwLength = (uint)Marshal.SizeOf<MemStatus>() };
            if (GlobalMemoryStatusEx(ref m)) { memTotal = m.ullTotalPhys / 1073741824.0; memPct = m.dwMemoryLoad; }
        }
        catch { /* ignore */ }

        DateTime? last = null;
        try
        {
            if (Directory.Exists(AppPaths.LogDir))
                last = new DirectoryInfo(AppPaths.LogDir).EnumerateFiles()
                    .Select(f => (DateTime?)f.LastWriteTime).OrderByDescending(t => t).FirstOrDefault();
        }
        catch { /* ignore */ }

        return new HealthSnapshot(name, ver, build, used, free, total, memTotal, memPct, last);
    }

    /// <summary>
    /// Health score 0..100 = 100 minus three penalties:
    ///   disk:        free space below 25 % costs 1.6 points per missing percent (max 40);
    ///   memory:      load above 60 % costs 0.5 points per percent (max 20);
    ///   maintenance: older than 7 days costs ~0.75 points per day, reaching 40 at 60 days;
    ///                never maintained (no log yet) counts as 25.
    /// Verdict: 85+ excellent, 65+ good, otherwise maintenance recommended.
    /// </summary>
    public static int Score(HealthSnapshot h, DateTime now)
    {
        double freePct = 100 - h.DiskUsedPct;
        double disk = h.DiskTotalGb <= 0 ? 0 : Math.Min(40, Math.Max(0, 25 - freePct) * 1.6);
        double mem = Math.Min(20, Math.Max(0, h.MemUsedPct - 60) * 0.5);
        double maint = h.LastMaintenance is DateTime t
            ? Math.Min(40, Math.Max(0, (now - t).TotalDays - 7) * 40 / 53)
            : 25;
        return (int)Math.Round(Math.Clamp(100 - disk - mem - maint, 0, 100));
    }

    /// <summary>0 = excellent, 1 = good, 2 = maintenance recommended.</summary>
    public static int Level(int score) => score >= 85 ? 0 : score >= 65 ? 1 : 2;
}
