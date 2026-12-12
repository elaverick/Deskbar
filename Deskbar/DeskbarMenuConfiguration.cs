using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Deskbar.Configuration;

public sealed class DeskbarMenuConfiguration
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public int Version { get; set; } = 1;
    public List<DeskbarMenuEntry> Applications { get; set; } = new();
    public List<DeskbarMenuEntry> Demos { get; set; } = new();

    public static string ConfigurationDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Deskbar");

    public static string ConfigurationPath =>
        Path.Combine(ConfigurationDirectory, "menu.json");

    public static DeskbarMenuConfiguration LoadOrCreate()
    {
        Directory.CreateDirectory(ConfigurationDirectory);

        if (File.Exists(ConfigurationPath))
        {
            try
            {
                var existing = JsonSerializer.Deserialize<DeskbarMenuConfiguration>(
                    File.ReadAllText(ConfigurationPath), JsonOptions);
                if (existing is not null)
                {
                    existing.Applications ??= new List<DeskbarMenuEntry>();
                    existing.Demos ??= new List<DeskbarMenuEntry>();
                    return existing;
                }
            }
            catch (JsonException)
            {
                // Preserve a malformed user file rather than silently replacing it.
                var backup = ConfigurationPath + ".invalid-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(ConfigurationPath, backup, overwrite: false);
            }
        }

        var configuration = new DeskbarMenuConfiguration
        {
            Applications = ImportStartMenu(),
            Demos = new List<DeskbarMenuEntry>()
        };

        File.WriteAllText(ConfigurationPath, JsonSerializer.Serialize(configuration, JsonOptions));
        return configuration;
    }

    private static List<DeskbarMenuEntry> ImportStartMenu()
    {
        var userPrograms = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Start Menu", "Programs");
        var commonPrograms = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Microsoft", "Windows", "Start Menu", "Programs");

        var roots = new[] { commonPrograms, userPrograms }
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var imported = new List<DeskbarMenuEntry>();
        foreach (var root in roots)
        {
            foreach (var entry in ImportDirectory(root))
                MergeEntry(imported, entry);
        }

        return imported.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static IEnumerable<DeskbarMenuEntry> ImportDirectory(string directory)
    {
        IEnumerable<string> directories;
        IEnumerable<string> shortcuts;

        try
        {
            directories = Directory.EnumerateDirectories(directory)
                .OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            shortcuts = Directory.EnumerateFiles(directory)
                .Where(path =>
                    Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
        catch (UnauthorizedAccessException)
        {
            yield break;
        }
        catch (IOException)
        {
            yield break;
        }

        foreach (var childDirectory in directories)
        {
            var attributes = File.GetAttributes(childDirectory);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                continue;

            var children = ImportDirectory(childDirectory).ToList();
            yield return new DeskbarMenuEntry
            {
                Name = Path.GetFileName(childDirectory),
                IsFolder = true,
                IconPath = childDirectory,
                Children = children
            };
        }

        foreach (var shortcut in shortcuts)
        {
            yield return new DeskbarMenuEntry
            {
                Name = Path.GetFileNameWithoutExtension(shortcut),
                Path = shortcut
            };
        }
    }

    private static void MergeEntry(List<DeskbarMenuEntry> entries, DeskbarMenuEntry incoming)
    {
        var existing = entries.FirstOrDefault(x =>
            x.Name.Equals(incoming.Name, StringComparison.OrdinalIgnoreCase));

        if (existing is null)
        {
            entries.Add(incoming);
            return;
        }

        if (incoming.IsFolder)
        {
            existing.IsFolder = true;
            existing.IconPath ??= incoming.IconPath;
        }

        if (incoming.Children.Count > 0)
        {
            foreach (var child in incoming.Children)
                MergeEntry(existing.Children, child);
        }
    }
}

public sealed class DeskbarMenuEntry
{
    public string Name { get; set; } = string.Empty;
    public string? Path { get; set; }
    public bool IsFolder { get; set; }
    public string? IconPath { get; set; }
    public string? TargetType { get; set; }
    public List<DeskbarMenuEntry> Children { get; set; } = new();
}
