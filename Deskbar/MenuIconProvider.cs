using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Deskbar.Configuration;

namespace Deskbar;

/// <summary>
/// Resolves shortcut and folder artwork through the Windows Shell. Shortcut
/// files remain the source of truth, so changing a shortcut's icon in Windows
/// is reflected in Deskbar without duplicating image assets in the JSON file.
/// </summary>
internal static class MenuIconProvider
{
    private const uint ShgfiIcon = 0x00000100;
    private const uint ShgsiIcon = 0x00000100;
    private const uint ShgsiSmallIcon = 0x00000001;
    private const uint ShgfiSmallIcon = 0x00000001;
    private const uint ShgfiUseFileAttributes = 0x00000010;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint IconSize = (16u << 16) | 32u;

    private static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets a native Windows Shell stock icon. SIID_NETWORKCONNECT (103) is
    /// used as the fallback network indicator on Windows versions where the
    /// network glyph is not exposed as a legacy notification icon.
    /// </summary>
    public static BitmapSource? GetStockIcon(uint iconId)
    {
        try
        {
            var info = new ShellStockIconInfo
            {
                Size = (uint)Marshal.SizeOf<ShellStockIconInfo>(),
                Path = string.Empty
            };

            var result = SHGetStockIconInfo(iconId, ShgsiIcon | ShgsiSmallIcon, ref info);
            if (result < 0 || info.Icon == IntPtr.Zero)
                return null;

            try
            {
                return CreateBitmapSource(info.Icon);
            }
            finally
            {
                DestroyIcon(info.Icon);
            }
        }
        catch
        {
            return null;
        }
    }

    public static ImageSource? GetIcon(DeskbarMenuEntry entry)
    {
        var isFolder = entry.IsFolder || entry.Children.Count > 0;
        var cacheKey = string.Join("|", entry.TargetType ?? string.Empty,
            entry.Name ?? string.Empty, entry.Path ?? string.Empty,
            entry.IconPath ?? string.Empty, isFolder ? "folder" : "item");

        if (Cache.TryGetValue(cacheKey, out var cached))
            return cached;

        ImageSource? icon;
        switch (entry.TargetType)
        {
            case "settings-category":
                icon = GetSettingsCategoryIcon(entry.Name ?? string.Empty);
                break;
            case "settings":
                icon = GetSettingsPageIcon(entry.Path);
                break;
            case "control-panel":
                icon = GetControlPanelAppletIcon(entry);
                break;
            default:
                icon = isFolder
                    ? GetFolderIcon(entry.IconPath)
                    : GetShortcutIcon(entry.Path);
                break;
        }

        if (icon is not null)
            Cache[cacheKey] = icon;

        return icon;
    }

    private static BitmapSource? GetSettingsCategoryIcon(string name)
    {
        var iconId = name.ToLowerInvariant() switch
        {
            "system settings" or "personalisation" => 94, // SIID_DESKTOPPC
            "devices" => 99,                              // SIID_DEVICECELLPHONE
            "network" => 104,                             // SIID_INTERNET
            "apps" => 82,                                 // SIID_SOFTWARE
            "accounts" => 96,                             // SIID_USERS
            "time & language" => 13,                      // SIID_WORLD
            "privacy & security" => 77,                   // SIID_SHIELD
            "windows update" => 82,                       // SIID_SOFTWARE
            "control panel" => 106,                       // SIID_SETTINGS
            _ => 106
        };

        return GetStockIcon((uint)iconId);
    }

    private static BitmapSource? GetSettingsPageIcon(string? settingsUri)
    {
        var uri = settingsUri ?? string.Empty;
        var iconId = uri.ToLowerInvariant() switch
        {
            var value when value.Contains("windowsdefender") => 77, // SIID_SHIELD
            var value when value.Contains("privacy-location") || value.Contains("regionlanguage") => 13, // SIID_WORLD
            var value when value.Contains("webcam") || value.Contains("camera") => 100, // SIID_DEVICECAMERA
            var value when value.Contains("microphone") || value.Contains("sound") => 102, // SIID_DEVICEAUDIOPLAYER
            var value when value.Contains("printers") => 16, // SIID_PRINTER
            var value when value.Contains("network-wifi") || value.Contains("network-ethernet") => 103, // SIID_NETWORKCONNECT
            var value when value.Contains("network") => 104, // SIID_INTERNET
            var value when value.Contains("bluetooth") => 99, // SIID_DEVICECELLPHONE
            var value when value.Contains("mouse") || value.Contains("touchpad") ||
                           value.Contains("typing") || value.Contains("pen") => 81, // SIID_KEY
            var value when value.Contains("signinoptions") => 47, // SIID_LOCK
            var value when value.Contains("yourinfo") || value.Contains("otherusers") ||
                           value.Contains("emailandaccounts") || value.Contains("workplace") => 96, // SIID_USERS
            var value when value.Contains("appsfeatures") || value.Contains("optionalfeatures") ||
                           value.Contains("fonts") || value.Contains("windowsupdate") => 82, // SIID_SOFTWARE
            var value when value.Contains("defaultapps") || value.Contains("startupapps") => 2, // SIID_APPLICATION
            var value when value.Contains("lockscreen") => 47, // SIID_LOCK
            var value when value.Contains("dateandtime") || value.Contains("notifications") ||
                           value.Contains("quiethours") => 79, // SIID_INFO
            var value when value.Contains("storage") || value.Contains("powersleep") => 8, // SIID_DRIVEFIXED
            var value when value.Contains("clipboard") => 1, // SIID_DOCASSOC
            var value when value.Contains("remotedesktop") => 15, // SIID_SERVER
            var value when value.Contains("about") || value.Contains("display") ||
                           value.Contains("multitasking") || value.Contains("personalization") ||
                           value.Contains("themes") || value.Contains("background") ||
                           value.Contains("colors") || value.Contains("taskbar") ||
                           value.Contains("start") => 94, // SIID_DESKTOPPC
            _ => 106 // SIID_SETTINGS
        };

        return GetStockIcon((uint)iconId) ?? GetStockIcon(106);
    }

    private static BitmapSource? GetControlPanelAppletIcon(DeskbarMenuEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.Path))
        {
            var appletName = entry.Path.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            var appletPath = Path.Combine(Environment.SystemDirectory, appletName);
            var icon = ExtractControlPanelAppletIcon(appletPath, entry.Name);
            if (icon is not null)
                return icon;
        }

        return GetControlPanelFallbackIcon(entry.Name);
    }

    private static BitmapSource? GetControlPanelFallbackIcon(string name)
    {
        var value = name.ToLowerInvariant();
        var iconId =
            value.Contains("mouse") || value.Contains("keyboard") ? 81 :
            value.Contains("network") || value.Contains("internet") ? 104 :
            value.Contains("printer") ? 16 :
            value.Contains("date") || value.Contains("time") ? 79 :
            value.Contains("display") || value.Contains("system") ? 94 :
            value.Contains("sound") ? 102 :
            value.Contains("power") ? 8 :
            value.Contains("region") ? 13 :
            value.Contains("font") || value.Contains("program") ? 82 :
            value.Contains("firewall") || value.Contains("security") ? 77 :
            106;

        return GetStockIcon((uint)iconId) ?? GetStockIcon(106);
    }

    private static BitmapSource? ExtractControlPanelAppletIcon(string appletPath, string entryName)
    {
        if (!File.Exists(appletPath))
            return null;

        IntPtr module = IntPtr.Zero;
        var appletData = new List<(int Index, IntPtr Data)>();
        CplAppletProc? applet = null;
        var initialized = false;

        try
        {
            module = LoadLibrary(appletPath);
            if (module == IntPtr.Zero)
                return null;

            var procedure = GetProcAddress(module, "CPlApplet");
            if (procedure == IntPtr.Zero)
                return null;

            applet = Marshal.GetDelegateForFunctionPointer<CplAppletProc>(procedure);
            initialized = applet(IntPtr.Zero, CplInit, IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero;
            if (!initialized)
                return null;

            var countValue = applet(IntPtr.Zero, CplGetCount, IntPtr.Zero, IntPtr.Zero).ToInt64();
            var count = (int)Math.Clamp(countValue, 0, 64);
            if (count == 0)
                return null;

            var wantedName = NormalizeAppletName(entryName);
            var candidates = new List<(int IconResource, IntPtr Data, string Name)>();

            for (var index = 0; index < count; index++)
            {
                var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<ControlPanelInfo>());
                try
                {
                    Marshal.StructureToPtr(new ControlPanelInfo(), buffer, false);
                    applet(IntPtr.Zero, CplInquire, new IntPtr(index), buffer);
                    var info = Marshal.PtrToStructure<ControlPanelInfo>(buffer);
                    var resourceName = LoadResourceString(module, info.NameResource);
                    candidates.Add((info.IconResource, info.Data, resourceName));
                    appletData.Add((index, info.Data));
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            var selected = candidates.FirstOrDefault(candidate =>
            {
                if (candidate.IconResource <= 0)
                    return false;

                var candidateName = NormalizeAppletName(candidate.Name);
                return candidateName.Length > 0 &&
                       (candidateName == wantedName ||
                        candidateName.Contains(wantedName, StringComparison.Ordinal) ||
                        wantedName.Contains(candidateName, StringComparison.Ordinal));
            });

            if (selected.IconResource <= 0)
                selected = candidates.FirstOrDefault(candidate => candidate.IconResource > 0);

            if (selected.IconResource <= 0)
                return null;

            var iconHandle = LoadImage(module, new IntPtr(selected.IconResource),
                ImageIcon, 16, 16, 0);
            if (iconHandle == IntPtr.Zero)
                return null;

            try
            {
                return CreateBitmapSource(iconHandle);
            }
            finally
            {
                DestroyIcon(iconHandle);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (initialized && applet is not null)
            {
                foreach (var item in appletData)
                    applet(IntPtr.Zero, CplStop, new IntPtr(item.Index), item.Data);

                applet(IntPtr.Zero, CplExit, IntPtr.Zero, IntPtr.Zero);
            }

            if (module != IntPtr.Zero)
                FreeLibrary(module);
        }
    }

    private static string NormalizeAppletName(string? value) =>
        new((value ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string LoadResourceString(IntPtr module, int resourceId)
    {
        if (resourceId <= 0)
            return string.Empty;

        var buffer = new StringBuilder(256);
        var length = LoadString(module, (uint)resourceId, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString() : string.Empty;
    }

    private static BitmapSource? GetFolderIcon(string? folderPath)
    {
        if (!string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath))
        {
            var icon = GetShellFileIcon(folderPath, 0, 0);
            if (icon is not null)
                return icon;
        }

        // Entries authored manually in menu.json may not have an IconPath.
        return GetShellFileIcon("folder", FileAttributeDirectory, ShgfiUseFileAttributes);
    }

    private static BitmapSource? GetShortcutIcon(string? shortcutPath)
    {
        if (string.IsNullOrWhiteSpace(shortcutPath) || !File.Exists(shortcutPath))
            return null;

        var extension = Path.GetExtension(shortcutPath);
        if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var location = GetLinkIconLocation(shortcutPath);
            if (location is not null)
            {
                var icon = ExtractIcon(location.Value.Path, location.Value.Index);
                if (icon is not null)
                    return icon;
            }
        }
        else if (extension.Equals(".url", StringComparison.OrdinalIgnoreCase))
        {
            var location = GetInternetShortcutIconLocation(shortcutPath);
            if (location is not null)
            {
                var icon = ExtractIcon(location.Value.Path, location.Value.Index);
                if (icon is not null)
                    return icon;
            }
        }

        // This fallback lets the Shell resolve links with no explicit icon
        // location and supplies the registered browser icon for ordinary URLs.
        return GetShellFileIcon(shortcutPath, 0, 0);
    }

    private static (string Path, int Index)? GetLinkIconLocation(string shortcutPath)
    {
        object? instance = null;
        try
        {
            var shellLinkType = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), throwOnError: true);
            instance = Activator.CreateInstance(shellLinkType!);
            if (instance is not IShellLinkW shellLink)
                return null;

            ((IPersistFile)shellLink).Load(shortcutPath, 0);
            var buffer = new StringBuilder(1024);
            if (shellLink.GetIconLocation(buffer, buffer.Capacity, out var index) < 0)
                return null;

            var iconPath = Environment.ExpandEnvironmentVariables(buffer.ToString().Trim().Trim('"'));
            if (string.IsNullOrWhiteSpace(iconPath))
                return null;

            return (iconPath, index);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (instance is not null && Marshal.IsComObject(instance))
                Marshal.ReleaseComObject(instance);
        }
    }

    private static (string Path, int Index)? GetInternetShortcutIconLocation(string shortcutPath)
    {
        try
        {
            var inInternetShortcut = false;
            string? iconFile = null;
            var iconIndex = 0;

            foreach (var rawLine in File.ReadLines(shortcutPath))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
                {
                    inInternetShortcut = line.Equals("[InternetShortcut]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inInternetShortcut)
                    continue;

                var separator = line.IndexOf('=');
                if (separator <= 0)
                    continue;

                var key = line[..separator].Trim();
                var value = line[(separator + 1)..].Trim().Trim('"');
                if (key.Equals("IconFile", StringComparison.OrdinalIgnoreCase))
                    iconFile = value;
                else if (key.Equals("IconIndex", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(value, out var parsedIndex))
                    iconIndex = parsedIndex;
            }

            if (string.IsNullOrWhiteSpace(iconFile))
                return null;

            iconFile = Environment.ExpandEnvironmentVariables(iconFile);
            if (!Path.IsPathRooted(iconFile))
                iconFile = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(shortcutPath)!, iconFile));

            return (iconFile, iconIndex);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? ExtractIcon(string iconPath, int index)
    {
        if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath))
            return null;

        IntPtr largeIcon = IntPtr.Zero;
        IntPtr smallIcon = IntPtr.Zero;
        try
        {
            var result = SHDefExtractIcon(iconPath, index, 0, out largeIcon, out smallIcon, IconSize);
            if (result < 0)
                return null;

            var selectedIcon = smallIcon != IntPtr.Zero ? smallIcon : largeIcon;
            if (selectedIcon == IntPtr.Zero)
                return null;

            return CreateBitmapSource(selectedIcon);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (smallIcon != IntPtr.Zero)
                DestroyIcon(smallIcon);
            if (largeIcon != IntPtr.Zero && largeIcon != smallIcon)
                DestroyIcon(largeIcon);
        }
    }

    private static BitmapSource? GetShellFileIcon(string path, uint attributes, uint extraFlags)
    {
        try
        {
            var info = new ShellFileInfo();
            var result = SHGetFileInfo(path, attributes, ref info,
                (uint)Marshal.SizeOf<ShellFileInfo>(), ShgfiIcon | ShgfiSmallIcon | extraFlags);
            if (result == IntPtr.Zero || info.Icon == IntPtr.Zero)
                return null;

            try
            {
                return CreateBitmapSource(info.Icon);
            }
            finally
            {
                DestroyIcon(info.Icon);
            }
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource CreateBitmapSource(IntPtr iconHandle)
    {
        var source = Imaging.CreateBitmapSourceFromHIcon(
            iconHandle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(16, 16));
        source.Freeze();
        return source;
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int maxPath, IntPtr findData, uint flags);
        [PreserveSig] int GetIDList(out IntPtr itemIdList);
        [PreserveSig] int SetIDList(IntPtr itemIdList);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int maxName);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int maxPath);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int maxPath);
        [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        [PreserveSig] int GetHotkey(out short hotkey);
        [PreserveSig] int SetHotkey(short hotkey);
        [PreserveSig] int GetShowCmd(out int showCommand);
        [PreserveSig] int SetShowCmd(int showCommand);
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int maxPath, out int iconIndex);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellStockIconInfo
    {
        public uint Size;
        public IntPtr Icon;
        public int SystemImageIndex;
        public int IconIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHDefExtractIconW", PreserveSig = true)]
    private static extern int SHDefExtractIcon(string iconFile, int iconIndex, uint flags,
        out IntPtr largeIcon, out IntPtr smallIcon, uint iconSize);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    private static extern IntPtr SHGetFileInfo(string path, uint fileAttributes, ref ShellFileInfo fileInfo,
        uint fileInfoSize, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetStockIconInfo", PreserveSig = true)]
    private static extern int SHGetStockIconInfo(uint stockIconId, uint flags, ref ShellStockIconInfo iconInfo);

    private const uint CplInit = 1;
    private const uint CplGetCount = 2;
    private const uint CplInquire = 3;
    private const uint CplStop = 6;
    private const uint CplExit = 7;
    private const uint ImageIcon = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct ControlPanelInfo
    {
        public int IconResource;
        public int NameResource;
        public int InfoResource;
        public IntPtr Data;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr CplAppletProc(IntPtr window, uint message, IntPtr parameter1, IntPtr parameter2);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string fileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string procedureName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(IntPtr module);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadImageW", SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr instance, IntPtr name, uint type, int width, int height, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadStringW", SetLastError = true)]
    private static extern int LoadString(IntPtr instance, uint identifier, StringBuilder buffer, int bufferMax);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
