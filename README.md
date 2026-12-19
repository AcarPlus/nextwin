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
- **My apps:** builds a setup package before a Windows reset: the apps you tick (winget / Store
  apps, apps whose installer was found in Downloads, Package Cache, install sources or your own
  folders, and apps without one), their installers, optionally the winget installers, the app list
  or a profile with your settings, and NextWin.exe itself, in one zip on the Desktop. After the reset,
  start NextWin.exe from the package: the list opens by itself, winget apps install with one click and
  saved installers with an Install button (download links for the rest). Also removes unneeded Store
  apps you pick from a curated list (nothing ticked for you, system parts never listed, reinstall
  from the Store).
- **Back up files:** copies one or more folders to a folder you choose on a USB disk, by hand (never in the background):
  it shows what changed first and writes only new and changed files (a backup you moved to another folder of the disk
  is found again); deleted files are kept for
  30 days. Virtual environments, node_modules and build output are skipped, but every backup records
  the environment (Python versions and packages of each .venv, global packages, node projects, tool
  versions). After a reset, copy the folder back and let NextWin reinstall the missing tools,
  recreate the .venvs and run npm.
- **Phone backup:** shows a QR code; the nextwin Android app (`mobile/`) scans it and sends the new photos and
  videos of the gallery to a folder on the PC. Local network only, encrypted, pinned to the scanned code; nothing is
  deleted on the phone, and pictures you deleted on the PC are not sent again. Photos lie side by side, named by
  the moment they were taken (`2024-08-12_18-56-47.jpg`); videos keep their names in a folder of their own.

## Build

    dotnet build -c Debug      # runs as the invoking user (asInvoker manifest)
    dotnet build -c Release    # requireAdministrator manifest

## Publish (single file, self-contained)

    dotnet publish NextWin/NextWin.csproj -c Release -o publish

Most repair tasks need administrator rights. The Release build requests elevation;
the Debug build shows a warning banner instead.

## License

[MIT](LICENSE)
