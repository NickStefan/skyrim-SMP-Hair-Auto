using System.IO;
using System.Text.Json;

namespace SmpHairAuto;

/// <summary>
/// Where the app keeps its own files: the settings file, the BSA hair cache, the reports and the logs. The chosen folder is stored in
/// SMPHairAuto.config.json next to the exe (so the app never has to touch AppData to find it). Until a folder is chosen the old
/// default places are used (%APPDATA%\SMPHairAuto for the settings, %LOCALAPPDATA%\SMPHairAuto for the rest) and the window refuses to
/// run until the user confirms a location.
/// </summary>
public static class DataLocation
{
    private const string SubFolder = "SMPHairAuto";

    public static string ConfigPath => Path.Combine(AppContext.BaseDirectory, "SMPHairAuto.config.json");

    private sealed class Config { public string? DataFolder { get; set; } }

    /// <summary>The chosen folder (the one that holds settings.json, bsa-cache, reports and logs), or null until the user confirms one.</summary>
    public static string? Root { get; private set; } = LoadRoot();

    public static bool Confirmed => Root != null;

    private static string LegacySettingsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), SubFolder);
    private static string LegacyLocalRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), SubFolder);

    public static string SettingsFile => Path.Combine(Root ?? LegacySettingsRoot, "settings.json");
    public static string Reports => Path.Combine(Root ?? LegacyLocalRoot, "reports");
    public static string Logs => Path.Combine(Root ?? LegacyLocalRoot, "logs");
    public static string Cache => Path.Combine(Root ?? LegacyLocalRoot, "bsa-cache");

    /// <summary>The folder shown to the user: the chosen one, or the old default place while none is confirmed.</summary>
    public static string Display => Root ?? LegacyLocalRoot;

    private static string? LoadRoot()
    {
        try
        {
            if (File.Exists(ConfigPath) && JsonSerializer.Deserialize<Config>(File.ReadAllText(ConfigPath))?.DataFolder is { Length: > 0 } f) return f;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>
    /// Moves everything the app keeps (settings, cache, reports, logs) from the current places into <c>&lt;parent&gt;\SMPHairAuto</c>,
    /// removes what is left behind in the old places, and remembers the new folder. Returns null on success, otherwise why it failed
    /// (nothing is remembered then).
    /// </summary>
    public static string? MoveTo(string parent)
    {
        try
        {
            string newRoot = Path.GetFullPath(Path.Combine(parent, SubFolder));
            if (Root != null && Same(Root, newRoot)) return null;
            Directory.CreateDirectory(newRoot);
            // The config file first: when the exe's folder cannot be written, nothing is moved at all.
            string? previous = File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : null;
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(new Config { DataFolder = newRoot }, new JsonSerializerOptions { WriteIndented = true }));
            try
            {
            // Every place the app's files can be in: the folder chosen before, and the old default places (an earlier version, or a
            // run before a folder was confirmed, leaves files there).
            var places = new List<(string Dir, string Settings)>();
            if (Root != null) places.Add((Root, Root));
            places.Add((LegacyLocalRoot, LegacySettingsRoot));
            foreach (var (dir, settingsDir) in places)
            {
                string from = Path.Combine(settingsDir, "settings.json"), to = Path.Combine(newRoot, "settings.json");
                if (File.Exists(from) && !Same(from, to)) File.Move(from, to, overwrite: true);
                foreach (var name in new[] { "reports", "logs", "bsa-cache" })
                {
                    string src = Path.Combine(dir, name), dst = Path.Combine(newRoot, name);
                    if (Directory.Exists(src) && !Same(src, dst)) MoveDir(src, dst);
                }
            }
            var oldRoots = places.SelectMany(p => new[] { p.Dir, p.Settings });
            // Leave nothing behind: the emptied old folders go too (only when they are empty, so unknown files are never deleted).
            foreach (var old in oldRoots.Where(o => !Same(o, newRoot)).Distinct(StringComparer.OrdinalIgnoreCase))
                RemoveIfEmpty(old);
            Root = newRoot;
            return null;
            }
            catch
            {
                if (previous != null) File.WriteAllText(ConfigPath, previous); else File.Delete(ConfigPath);
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return ex.Message;
        }
    }

    private static bool Same(string a, string b) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Moves a folder's content (across drives too), merging with what is already there, then removes the source folder.</summary>
    private static void MoveDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from))
            File.Move(f, Path.Combine(to, Path.GetFileName(f)), overwrite: true);
        foreach (var d in Directory.EnumerateDirectories(from))
            MoveDir(d, Path.Combine(to, Path.GetFileName(d)));
        Directory.Delete(from, recursive: false);
    }

    private static void RemoveIfEmpty(string dir)
    {
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
