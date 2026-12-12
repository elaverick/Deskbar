using System;
using System.Collections.Generic;
using System.IO;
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
        var cacheKey = isFolder
            ? "folder:" + (entry.IconPath ?? string.Empty)
            : "shortcut:" + (entry.Path ?? string.Empty);

        if (Cache.TryGetValue(cacheKey, out var cached))
            return cached;

        var icon = isFolder
            ? GetFolderIcon(entry.IconPath)
            : GetShortcutIcon(entry.Path);

        if (icon is not null)
            Cache[cacheKey] = icon;

        return icon;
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

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
