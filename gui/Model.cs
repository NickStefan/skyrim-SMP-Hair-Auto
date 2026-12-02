using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmpHairAuto;

/// <summary>One hair in the Include / Exclude lists.</summary>
public sealed class HairItem : INotifyPropertyChanged
{
    public required string Mod { get; init; }
    public required string MeshPath { get; init; }
    public string Name => Path.GetFileNameWithoutExtension(MeshPath);
    /// <summary>"Mod|meshes\path": how the engine (smp-hair-tool) names a hair.</summary>
    public string Key => $"{Mod}|{MeshPath}";
    public required string Status { get; init; }
    /// <summary>Already SMP from another mod: never converted, cannot be moved to Include.</summary>
    public bool Locked { get; init; }
    public bool DefaultInclude { get; init; }

    private string _result = "";
    /// <summary>Outcome of the last conversion run (converted / skipped / error ...).</summary>
    public string Result { get => _result; set { _result = value; PropertyChanged?.Invoke(this, new(nameof(Result))); } }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Settings kept between runs in %APPDATA%\SMPHairAuto\settings.json.</summary>
public sealed class Settings
{
    public string SourceMode { get; set; } = "mods";
    public string? ModsDir { get; set; }
    public string? Profile { get; set; }
    public string? DataDir { get; set; }
    public string? OutputDir { get; set; }
    public bool Overwrite { get; set; } = true;
    public bool EnabledOnly { get; set; } = true;
    public bool ReadBsa { get; set; } = true;
    public bool StressTest { get; set; }
    public bool SkseXml { get; set; }
    public bool UseAllCores { get; set; }
    /// <summary>Patch the baked FaceGen files of NPCs that wear a converted hair (on by default).</summary>
    public bool NpcFaces { get; set; } = true;
    /// <summary>Convert short hair (the per-strand rig) too; off by default because it may need hand-tuned weights.</summary>
    public bool ConvertShortHairs { get; set; }
    /// <summary>Hairs the user moved by hand: key -> true (include) / false (exclude). Re-applied after every scan.</summary>
    public Dictionary<string, bool> Manual { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SMPHairAuto", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>The subset of the engine's scan report the GUI needs.</summary>
public sealed class ScanNif
{
    public string Mod { get; set; } = "";
    public bool? ModEnabled { get; set; }
    public string MeshPath { get; set; } = "";
    public bool IsSmp { get; set; }
    public bool IsHdtPe { get; set; }
    public bool IsHairline { get; set; }
    public string? Excluded { get; set; }
    public string? Error { get; set; }
    public bool? IsHeadPart { get; set; }
    public bool ConvertedByTool { get; set; }
    public bool Overridden { get; set; }
}

public sealed class ScanFile
{
    public List<ScanNif> Nifs { get; set; } = [];
}

/// <summary>Finds the MO2 instance the GUI was started from, and its folders.</summary>
public static class Mo2
{
    public sealed record Instance(string BaseDir, string ModsDir, string? SelectedProfile, string[] Profiles, string? Ini = null, string? ProfilesDir = null)
    {
        /// <summary>The MO2 profiles folder (profiles_directory in ModOrganizer.ini; profiles\ in the instance by default).</summary>
        public string ProfilesFolder => ProfilesDir ?? Path.Combine(BaseDir, "profiles");
        /// <summary>True when the window was started from MO2 (ModOrganizer.exe is a parent process).</summary>
        public bool FromMo2 { get; init; }
    }

    /// <summary>Why MO2 could not be detected (an unreadable ini, ...); null when detection worked or there is no MO2.</summary>
    public static string? DetectError { get; private set; }

    /// <summary>The MO2 instance, or null. Never throws: anything unexpected is kept in <see cref="DetectError"/>.</summary>
    public static Instance? Detect()
    {
        try { return DetectCore(); }
        catch (Exception ex)
        {
            DetectError = $"{ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }

    private static Instance? DetectCore()
    {
        string? exe = ParentModOrganizer();
        string? baseDir = exe != null ? Path.GetDirectoryName(exe) : null;
        string? ini = null;
        if (baseDir != null && File.Exists(Path.Combine(baseDir, "ModOrganizer.ini"))) ini = Path.Combine(baseDir, "ModOrganizer.ini");
        else
        {
            // Global instances keep their ini in %LOCALAPPDATA%\ModOrganizer\<instance>.
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModOrganizer");
            if (Directory.Exists(root))
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    string cand = Path.Combine(dir, "ModOrganizer.ini");
                    if (!File.Exists(cand)) continue;
                    string? bd = Value(cand, "base_directory")?.Replace('/', '\\');
                    if (baseDir == null || (bd != null && Path.GetFullPath(bd).Equals(Path.GetFullPath(baseDir), StringComparison.OrdinalIgnoreCase)))
                    {
                        ini = cand; baseDir ??= bd; break;
                    }
                }
        }
        if (baseDir == null) return null;
        string mods = Path.Combine(baseDir, "mods");
        string? modDir = ini != null ? Value(ini, "mod_directory")?.Replace('/', '\\') : null;
        if (modDir != null) mods = modDir.Replace("%BASE_DIR%", baseDir);
        if (!Directory.Exists(mods)) return null;
        // The profiles folder can live elsewhere (profiles_directory), for example when the mods folder moved to another drive.
        string profilesDir = (ini != null ? Value(ini, "profiles_directory")?.Replace('/', '\\') : null)?.Replace("%BASE_DIR%", baseDir) is { Length: > 0 } pd
            ? pd : Path.Combine(baseDir, "profiles");
        var profiles = Directory.Exists(profilesDir) ? Directory.GetDirectories(profilesDir).Select(Path.GetFileName).OfType<string>().ToArray() : [];
        return new Instance(baseDir, mods, ini != null ? Value(ini, "selected_profile") : null, profiles, ini, profilesDir) { FromMo2 = exe != null };
    }

    /// <summary>The game's Data folder from the Steam or GOG install (registry), for Vortex users; null if not found.</summary>
    public static string? GameDataDir()
    {
        try
        {
            foreach (var key in new[] { @"SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition", @"SOFTWARE\WOW6432Node\GOG.com\Games\1711230643",
                                        @"SOFTWARE\WOW6432Node\GOG.com\Games\1162721350" })
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
                if ((k?.GetValue("installed path") ?? k?.GetValue("path")) is string p && Directory.Exists(Path.Combine(p, "Data")))
                    return Path.Combine(p, "Data");
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return null;
    }

    /// <summary>True when this process runs inside MO2's virtual file system (usvfs is loaded into it).</summary>
    public static bool Hooked()
    {
        try { return Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Any(m => m.ModuleName.StartsWith("usvfs", StringComparison.OrdinalIgnoreCase)); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>MO2's executables blacklist (Settings > Workarounds) from its ini; null when it cannot be read.</summary>
    public static string[]? Blacklist(string ini)
    {
        try { return (Value(ini, "executable_blacklist") ?? "").Trim('"').Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); }
        catch (IOException) { return null; }
    }

    /// <summary>The profile's plugins.txt lists the plugin as active ('*'); null when there is no plugins.txt.</summary>
    public static bool? PluginActive(string profilesDir, string profile, string plugin)
    {
        string pt = Path.Combine(profilesDir, profile, "plugins.txt");
        if (!File.Exists(pt)) return null;
        try { return File.ReadLines(pt).Any(l => l.Trim().Equals("*" + plugin, StringComparison.OrdinalIgnoreCase)); }
        catch (IOException) { return null; }
    }

    private static string? Value(string ini, string key)
    {
        foreach (var line in File.ReadLines(ini))
            if (line.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
            {
                string v = line[(key.Length + 1)..].Trim();
                if (v.StartsWith("@ByteArray(")) v = v["@ByteArray(".Length..].TrimEnd(')');
                return v.Replace(@"\\", @"\");
            }
        return null;
    }

    private static string? ParentModOrganizer()
    {
        try
        {
            var p = Process.GetCurrentProcess();
            for (int depth = 0; depth < 6; depth++)
            {
                var pbi = new Pbi();
                if (NtQueryInformationProcess(p.Handle, 0, ref pbi, Marshal.SizeOf(pbi), out _) != 0) return null;
                var parent = Process.GetProcessById(pbi.InheritedFromUniqueProcessId.ToInt32());
                string? exe = null;
                try { exe = parent.MainModule?.FileName; } catch { }
                if (exe != null && Path.GetFileName(exe).Equals("ModOrganizer.exe", StringComparison.OrdinalIgnoreCase)) return exe;
                p = parent;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Pbi { public IntPtr R1, Peb, R2a, R2b, Pid, InheritedFromUniqueProcessId; }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr handle, int cls, ref Pbi info, int len, out int retLen);
}
