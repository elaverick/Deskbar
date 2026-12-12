# Deskbar

A BeOS R5-inspired Deskbar for Windows, written in C# and WPF, using [ManagedShell](https://www.nuget.org/packages/ManagedShell/).

## Features

- Native Windows AppBar registration via ManagedShell.
- Be Menu-style launcher with system search and JSON-backed Applications and Demos menus.
- First-run import of user and all-users Start Menu shortcuts, retaining folder hierarchy.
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

## Limitations

The BeOS Replicant protocol is not implemented by Windows or ManagedShell. Recent items are surfaced through the Windows Recent folder. Applications and Demos are loaded from `%APPDATA%\\Deskbar\\menu.json`. On first launch, Applications is populated from the user and all-users Start Menu Programs folders; Demos starts empty. Preferences remains a placeholder. Tray behaviour depends on Windows' notification-area integration.

ManagedShell supplies the AppBar, task/window tracking and notification-area infrastructure; Deskbar supplies the BeOS-style layout and interaction model.

## Launcher menu configuration

On first launch, Deskbar creates:

```
%APPDATA%\\Deskbar\\menu.json
```

The initial import copies the folder structure and shortcut references from both the current user's and the all-users Start Menu **Programs** folders into `applications`. It imports `.lnk` and `.url` shortcuts; the shortcuts themselves remain in their original locations. The `demos` collection starts empty and can be populated by editing the JSON file.

Example:

```json
{
  "version": 1,
  "applications": [
    {
      "name": "Accessories",
      "children": [
        {
          "name": "Notepad",
          "path": "C:\\\\Users\\\\Example\\\\AppData\\\\Roaming\\\\Microsoft\\\\Windows\\\\Start Menu\\\\Programs\\\\Accessories\\\\Notepad.lnk"
        }
      ]
    }
  ],
  "demos": []
}
```

The importer runs only when the configuration file does not exist. Editing the JSON is therefore safe: Deskbar will not re-import or overwrite it on subsequent launches. A malformed existing file is backed up with an `.invalid-` timestamp suffix before a fresh initial configuration is generated.
