# nextwin

A Windows maintenance desktop app (WPF, .NET 10, no external packages).

It runs common repair and maintenance tasks in a sensible order (restore point,
winget upgrades, DISM, SFC, chkdsk, a system report and a few advanced options),
streams the output live, and logs every run to `%LOCALAPPDATA%\nextwin\logs`.

UI languages: Turkish and English (switchable at runtime).

## Build

    dotnet build -c Debug      # runs as the invoking user (asInvoker manifest)
    dotnet build -c Release    # requireAdministrator manifest

## Publish (single file, self-contained)

    dotnet publish NextWin/NextWin.csproj -c Release -o publish

Most repair tasks need administrator rights. The Release build requests elevation;
the Debug build shows a warning banner instead.
