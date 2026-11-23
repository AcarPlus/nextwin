using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace NextWin.Services;

/// <summary>Read-only probes of the current machine.</summary>
public static class SystemProbe
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>BatteryFlag 128 means "no system battery"; 255 means unknown.</summary>
    public static bool HasBattery()
    {
        try
        {
            return GetSystemPowerStatus(out var s) && (s.BatteryFlag & 128) == 0 && s.BatteryFlag != 255;
        }
        catch { return false; }
    }

    public static bool WingetExists()
    {
        try
        {
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(local)) return true;
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                try { if (File.Exists(Path.Combine(dir.Trim().Trim('"'), "winget.exe"))) return true; }
                catch { /* invalid PATH entry */ }
            }
        }
        catch { /* ignore */ }
        return false;
    }

    public static bool HasWslDistros()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            return key != null && key.GetSubKeyNames().Length > 0;
        }
        catch { return false; }
    }
}
