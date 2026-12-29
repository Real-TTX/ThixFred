using System.Diagnostics;
using ThixFred.Core.Business;
using ThixFred.Core.Infrastructure;

namespace ThixFred.Core.Platform;

/// <summary>
/// The programs of Linux: the entries of the menu (.desktop files of the system, of the person, of Flatpak and Snap) and of extra folders. An entry of the person replaces one of the system with the same
/// file name; what the menu hides is left out. Its icon comes from the icon themes.
/// </summary>
internal static class LinuxApps
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The folders with "applications" and "icons", the person's own first.</summary>
    private static readonly string[] DataFolders =
    [
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } own ? own : Path.Combine(Home, ".local/share"),
        Path.Combine(Home, ".local/share/flatpak/exports/share"),
        .. (Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } all ? all : "/usr/local/share:/usr/share").Split(':', StringSplitOptions.RemoveEmptyEntries),
        "/var/lib/flatpak/exports/share",
        "/var/lib/snapd/desktop",
    ];

    public static IEnumerable<string> WatchedFolders() => DataFolders.Select(folder => Path.Combine(folder, "applications")).Distinct();

    public static IEnumerable<AppEntry> Scan(IReadOnlyList<string> extraFolders)
    {
        var entries = new Dictionary<string, AppEntry?>(StringComparer.Ordinal);
        foreach (var file in WatchedFolders().Concat(extraFolders).Distinct().SelectMany(Files))
        {
            if (!entries.ContainsKey(Path.GetFileName(file)))
            {
                entries[Path.GetFileName(file)] = Read(file);
            }
        }

        return entries.Values.OfType<AppEntry>();
    }

    /// <summary>The entry of a .desktop file; null when the menu does not show it.</summary>
    internal static AppEntry? Read(string file)
    {
        var values = Values(file);
        if (values.GetValueOrDefault("Type") != "Application" || values.GetValueOrDefault("NoDisplay") == "true" || values.GetValueOrDefault("Hidden") == "true" || !values.TryGetValue("Name", out var name)
            || (values.GetValueOrDefault("TryExec") is { Length: > 0 } needed && Shell.FindProgram(needed) is null && !File.Exists(needed)))
        {
            return null;
        }

        var shown = Translated(values, "Name") ?? name;
        var program = values.GetValueOrDefault("Exec", "").Split(' ', 2)[0].Trim('"');
        return new AppEntry
        {
            Name = shown,
            Path = file,
            Kind = AppEntryKind.Shortcut,
            Target = program.StartsWith('/') ? program : Shell.FindProgram(program) ?? "",
            Keywords = string.Join(',', new[] { shown == name ? "" : name, Translated(values, "GenericName") ?? values.GetValueOrDefault("GenericName", ""), Path.GetFileName(program) }.Where(word => word.Length > 0)),
        };
    }

    /// <summary>The icon of a .desktop file as a PNG in <paramref name="target"/>.</summary>
    public static string? ExtractIcon(string file, string target)
    {
        if (!file.EndsWith(".desktop", StringComparison.Ordinal) || !File.Exists(file) || Values(file).GetValueOrDefault("Icon") is not { Length: > 0 } icon || FindIcon(icon) is not { } picture)
        {
            return null;
        }

        if (picture.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(picture, target, overwrite: true);
            return target;
        }

        foreach (var (program, arguments) in new[] { ("gdk-pixbuf-thumbnailer", new[] { "-s", "64", picture, target }), ("rsvg-convert", ["-w", "64", "-h", "64", "-o", target, picture]) })
        {
            if (Shell.FindProgram(program) is { } found)
            {
                using var process = Process.Start(new ProcessStartInfo(found, arguments) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true });
                if (process is not null && process.WaitForExit(5000) && process.ExitCode == 0 && File.Exists(target))
                {
                    return target;
                }
            }
        }

        return null;
    }

    private static string? FindIcon(string icon)
    {
        if (icon.StartsWith('/'))
        {
            return File.Exists(icon) ? icon : null;
        }

        var folders = DataFolders.Select(folder => Path.Combine(folder, "icons")).Append(Path.Combine(Home, ".icons")).Where(Directory.Exists).ToList();
        var places = new[] { "hicolor/64x64/apps", "hicolor/128x128/apps", "hicolor/256x256/apps", "hicolor/512x512/apps", "hicolor/48x48/apps", "hicolor/scalable/apps", "Yaru/48x48/apps", "Yaru/scalable/apps", "Papirus/64x64/apps", "breeze/apps/64", "breeze/apps/48", "Adwaita/scalable/apps", "Adwaita/48x48/apps", "hicolor/32x32/apps" };
        return places.SelectMany(place => folders.SelectMany(folder => new[] { ".png", ".svg" }.Select(ending => Path.Combine(folder, place, icon + ending))))
            .Concat(new[] { ".png", ".svg", "" }.Select(ending => "/usr/share/pixmaps/" + icon + ending)).FirstOrDefault(File.Exists);
    }

    private static string? Translated(Dictionary<string, string> values, string key) => IsGerman ? values.GetValueOrDefault(key + "[de]") : null;

    /// <summary>The lines of [Desktop Entry].</summary>
    private static Dictionary<string, string> Values(string file)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var line in File.ReadLines(file).SkipWhile(line => line.Trim() != "[Desktop Entry]").Skip(1).TakeWhile(line => !line.StartsWith('[')))
            {
                if (line.Split('=', 2) is [var key, var value] && !key.StartsWith('#'))
                {
                    values[key.Trim()] = value.Trim();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"{file} cannot be read: {exception.Message}");
        }

        return values;
    }

    private static IEnumerable<string> Files(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.desktop") : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
