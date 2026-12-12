# Deskbar

A BeOS R5-inspired Deskbar for Windows, written in C# and WPF, using [ManagedShell](https://www.nuget.org/packages/ManagedShell/).

## Features

- Native Windows AppBar registration via ManagedShell.
- Be Menu-style launcher with system search, Applications and Preferences folders.
- Live roster of running applications grouped by app, with per-window activation.
- Per-application window menu with show, minimise and close actions.
- Status area with clock/date toggle and pinned notification-area icons.
- Confirmed restart and shutdown commands.
- Runs alongside Explorer by default; it does not replace the Windows shell.

## Requirements

- Windows 10 or Windows 11.
- .NET 10 SDK / Desktop Runtime.
- Internet access for the first NuGet restore.

## Build and run

```powershell
dotnet restore Deskbar/Deskbar.csproj
dotnet build Deskbar/Deskbar.csproj -c Release
dotnet run --project Deskbar/Deskbar.csproj
```

## Notes and limitations

The BeOS Replicant protocol is not implemented by Windows or ManagedShell. Recent items are currently surfaced through the Windows Recent folder. Applications and Preferences open Windows Start Menu locations. Tray behaviour depends on Windows' notification-area integration and shell version.

ManagedShell supplies the AppBar, task/window tracking and notification-area infrastructure; Deskbar supplies the BeOS-style layout and interaction model.
