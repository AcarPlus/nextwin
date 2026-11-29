# nextwin

A Windows maintenance desktop app (WPF, .NET 10, no external packages).

It runs common repair and maintenance tasks in a sensible order (restore point,
winget upgrades, DISM, SFC, chkdsk, a system report and a few advanced options),
streams the output live, and logs every run to `%LOCALAPPDATA%\nextwin\logs`.

UI languages: Turkish and English (switchable at runtime).

## What it does

- **Maintenance:** restore point, winget upgrades, DISM, SFC, chkdsk, a system report, and disk
  cleanup (temp folders, Windows Update downloads, component store, Recycle Bin). Before cleaning,
  the estimate on each cleanup card opens a read-only list of exactly what would be deleted.
- **Settings:** 40 Windows tweaks in categories (privacy, taskbar, Explorer, gaming and performance,
  updates, comfort), each one applied and reverted individually with a backup of the old values;
  an automatic restore point before changes; startup apps manager.
- **My apps:** scans installed apps, saves the list and reinstalls it on a new PC with winget
  (manual download links for the rest); winget bulk updates; driver backup and restore (pnputil);
  a single profile file with apps and settings for a fresh install; remove unneeded Store apps you pick
  from a curated list (nothing ticked for you, system parts never listed, reinstall from the Store).

## Build

    dotnet build -c Debug      # runs as the invoking user (asInvoker manifest)
    dotnet build -c Release    # requireAdministrator manifest

## Publish (single file, self-contained)

    dotnet publish NextWin/NextWin.csproj -c Release -o publish

Most repair tasks need administrator rights. The Release build requests elevation;
the Debug build shows a warning banner instead.

## License

[MIT](LICENSE)
