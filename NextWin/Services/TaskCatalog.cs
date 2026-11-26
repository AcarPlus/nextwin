using NextWin.Models;
using static NextWin.Models.OutputEncodingKind;

namespace NextWin.Services;

public static class TaskCatalog
{
    private const string Ps = "powershell";

    public static IReadOnlyList<MaintenanceTask> Build()
    {
        var list = new List<MaintenanceTask>();

        // Runs in-process through RestorePointService (Action set by MainViewModel): it checks System Protection and the
        // 24-hour limit and asks the user instead of failing silently.
        list.Add(new MaintenanceTask("restorepoint", TaskCategory.Safety, true));

        var winget = new MaintenanceTask("winget", TaskCategory.Update, true)
        {
            ChangesSystem = true,
            Availability = SystemProbe.WingetExists,
            UnavailableKey = "Unavail_winget",
            LinkUri = "ms-windows-store://pdp/?productid=9NBLGGH4NNS1",
            LinkLabelKey = "GetAppInstaller"
        };
        // 0x8A15002B = "no applicable upgrade found", not a real failure.
        winget.Steps.Add(new CommandStep("winget",
            "upgrade --all --include-unknown --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
            Utf8, OkExitCodes: new[] { unchecked((int)0x8A15002B) }));
        list.Add(winget);

        var dism = new MaintenanceTask("dism", TaskCategory.Repair, true) { ChangesSystem = true };
        dism.Steps.Add(new CommandStep("DISM", "/Online /Cleanup-Image /RestoreHealth", Oem));
        list.Add(dism);

        var sfc = new MaintenanceTask("sfc", TaskCategory.Repair, true) { ChangesSystem = true };
        sfc.Steps.Add(new CommandStep("sfc", "/scannow", Unicode)); // sfc writes UTF-16LE
        list.Add(sfc);

        // Disk cleanup runs in-process through DiskCleaner (Action set by MainViewModel via CleanupSteps).
        list.Add(new MaintenanceTask("cleantemp", TaskCategory.Disk, true));
        list.Add(new MaintenanceTask("cleanupdates", TaskCategory.Disk, false)
        {
            RequiresAdmin = true,
            Availability = SystemProbe.IsElevated,
            UnavailableKey = "Unavail_admin"
        });
        // Superseded component versions are removed for good: installed updates can no longer be uninstalled.
        list.Add(new MaintenanceTask("cleanwinsxs", TaskCategory.Disk, false)
        {
            ChangesSystem = true,
            RequiresAdmin = true,
            Availability = SystemProbe.IsElevated,
            UnavailableKey = "Unavail_admin"
        });
        list.Add(new MaintenanceTask("recyclebin", TaskCategory.Disk, false));

        var scan = new MaintenanceTask("chkdskscan", TaskCategory.Disk, true);
        scan.Steps.Add(new CommandStep("chkdsk", "C: /scan", Oem, OkExitCodes: new[] { 1 }));
        list.Add(scan);

        var fix = new MaintenanceTask("chkdskfix", TaskCategory.Disk, false, requiresReboot: true) { ChangesSystem = true };
        // Repair-Volume avoids the localized Y/N prompt of "chkdsk /F".
        fix.Steps.Add(new CommandStep(Ps, "-NoProfile -Command \"Repair-Volume -DriveLetter C -OfflineScanAndFix\"", Oem));
        list.Add(fix);

        var report = new MaintenanceTask("report", TaskCategory.Diagnostics, true) { IsReport = true };
        report.Steps.Add(new CommandStep("systeminfo", "", Oem));
        report.Steps.Add(new CommandStep("ipconfig", "/all", Oem));
        report.Steps.Add(new CommandStep("netstat", "-ano", Oem));
        report.Steps.Add(new CommandStep("powercfg", "/batteryreport /output \"{reportdir}\\battery-report.html\"", Oem,
            Condition: SystemProbe.HasBattery));
        list.Add(report);

        if (SystemProbe.HasWslDistros())
        {
            var wsl = new MaintenanceTask("wsl", TaskCategory.Advanced, false);
            wsl.Steps.Add(new CommandStep("wsl", "--shutdown", Unicode)); // wsl.exe writes UTF-16
            list.Add(wsl);
        }

        var mem = new MaintenanceTask("memoryusage", TaskCategory.Advanced, false) { ChangesSystem = true };
        mem.Steps.Add(new CommandStep("fsutil", "behavior set memoryusage 2", Oem));
        list.Add(mem);

        var winsat = new MaintenanceTask("winsat", TaskCategory.Advanced, false);
        winsat.Steps.Add(new CommandStep("winsat", "formal", Oem));
        list.Add(winsat);

        return list;
    }
}
