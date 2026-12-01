using SmpHairTool;
using Xunit;

/// <summary>Setup problems users ran into with MO2 (1.1): output folder rules, moved mods/profiles folders, crash logs.</summary>
public class SetupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smp-hair-tests-" + Guid.NewGuid().ToString("N"));

    public SetupTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Dir(params string[] parts) { string d = Path.Combine([_root, .. parts]); Directory.CreateDirectory(d); return d; }

    // ---- output folder (MO2 users pre-creating the output mod) ----

    [Fact]
    public void OutputFolder_NewEmptyOrMetaIniOnlyOrOurs_IsAllowed()
    {
        string mods = Dir("mods");
        Assert.Null(Cli.OutputRefusal(Path.Combine(mods, "SMP Hair Auto"), mods, allowOwnMod: true));   // does not exist yet
        Assert.Null(Cli.OutputRefusal(Dir("mods", "Empty"), mods, allowOwnMod: true));
        string created = Dir("mods", "Created In MO2");
        File.WriteAllText(Path.Combine(created, "meta.ini"), "[General]\nmodid=0\n");
        Assert.Null(Cli.OutputRefusal(created, mods, allowOwnMod: true));
        string ours = Dir("mods", "Ours");
        File.WriteAllText(Path.Combine(ours, ModSource.OutputMarker), "{}");
        Dir("mods", "Ours", "meshes");
        Assert.Null(Cli.OutputRefusal(ours, mods, allowOwnMod: true));
    }

    [Fact]
    public void OutputFolder_AnotherModOrInsideOne_IsRefusedWithWhatToDo()
    {
        string mods = Dir("mods");
        string other = Dir("mods", "Some Hair Mod", "meshes");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(other)!, "meta.ini"), "");
        string why = Cli.OutputRefusal(Path.GetDirectoryName(other)!, mods, allowOwnMod: true)!;
        Assert.Contains("another mod", why);
        Assert.Contains("rename or remove that mod", why);
        Assert.NotNull(Cli.OutputRefusal(Path.Combine(other, "deeper"), mods, allowOwnMod: true));
        Assert.NotNull(Cli.OutputRefusal(mods, mods, allowOwnMod: true));
        Assert.Null(Cli.OutputRefusal(Dir("elsewhere", "out"), mods, allowOwnMod: true));
    }

    [Fact]
    public void IsInside_DataFolderAndBelow()
    {
        string data = Dir("game", "Data");
        Assert.True(Cli.IsInside(Path.Combine(data, "SMP Hair Auto"), data));
        Assert.True(Cli.IsInside(data, data));
        Assert.False(Cli.IsInside(Dir("game", "Data2"), data));
    }

    // ---- MO2 instance: mods and profiles folders from ModOrganizer.ini ----

    [Fact]
    public void Mo2Instance_ModsMovedToAnotherDrive_FindsProfilesThroughTheGlobalIni()
    {
        string mods = Dir("D", "SkyrimMods");                                  // mod_directory moved elsewhere
        string inst = Dir("LocalAppData", "ModOrganizer", "Skyrim Special Edition");
        Dir("LocalAppData", "ModOrganizer", "Skyrim Special Edition", "profiles", "Main");
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"),
            "[General]\nselected_profile=@ByteArray(Main)\n[Settings]\n" +
            $"base_directory={inst.Replace('\\', '/')}\nmod_directory={mods.Replace('\\', '/')}\n");
        var r = Mo2Instance.Resolve(mods, Path.Combine(_root, "LocalAppData"));
        Assert.Equal(Path.Combine(inst, "profiles"), r.ProfilesDir, ignoreCase: true);
        Assert.Equal("Main", r.SelectedProfile);
        Assert.NotNull(r.Ini);
    }

    [Fact]
    public void Mo2Instance_ProfilesDirectoryAndBaseDirSetting_AreExpanded()
    {
        string inst = Dir("Portable");
        string mods = Dir("Portable", "mods");
        string profiles = Dir("E", "MyProfiles");
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"),
            "[Settings]\nmod_directory=%BASE_DIR%/mods\n" + $"profiles_directory={profiles.Replace('\\', '/')}\n");
        var r = Mo2Instance.Resolve(mods, Path.Combine(_root, "NoLocalAppData"));
        Assert.Equal(profiles, r.ProfilesDir, ignoreCase: true);
    }

    [Fact]
    public void Mo2Instance_NoIni_FallsBackToProfilesNextToMods()
    {
        string mods = Dir("Plain", "mods");
        var r = Mo2Instance.Resolve(mods, Path.Combine(_root, "NoLocalAppData"));
        Assert.Null(r.Ini);
        Assert.Equal(Path.Combine(_root, "Plain", "profiles"), r.ProfilesDir, ignoreCase: true);
    }

    [Fact]
    public void ModSource_EnabledOnly_UsesTheMovedProfilesFolder()
    {
        string mods = Dir("D2", "mods");
        Dir("D2", "mods", "Hair A", "meshes");
        Dir("D2", "mods", "Hair B", "meshes");
        string inst = Dir("ModOrganizer", "Inst");
        string prof = Dir("ModOrganizer", "Inst", "profiles", "Default");
        File.WriteAllText(Path.Combine(prof, "modlist.txt"), "+Hair A\n-Hair B\n");
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"),
            "[General]\nselected_profile=Default\n[Settings]\n" + $"base_directory={inst.Replace('\\', '/')}\nmod_directory={mods.Replace('\\', '/')}\n");
        // ModSource.Open looks in the real %LOCALAPPDATA%; resolve through the same code with this test's folder instead.
        var inst2 = Mo2Instance.Resolve(mods, _root);
        Assert.Equal(Path.Combine(inst, "profiles"), inst2.ProfilesDir, ignoreCase: true);
        var (p, list) = Mo2ModList.Find(inst2, null);
        Assert.Equal("Default", p);
        Assert.True(list!["Hair A"].Enabled);
        Assert.False(list["Hair B"].Enabled);
    }

    // ---- MO2's virtual file system: the converter must be blacklisted ----

    [Fact]
    public void Usvfs_DetectedFromLoadedModules()
    {
        Assert.True(Cli.UsvfsLoaded(["ntdll.dll", "usvfs_x64.dll", "kernel32.dll"]));
        Assert.False(Cli.UsvfsLoaded(["ntdll.dll", "kernel32.dll", "smp-hair-tool.dll"]));
    }

    [Fact]
    public void Converter_InsideMo2VirtualFileSystem_RefusesToRunAndSaysHowToFixIt()
    {
        var saved = Cli.ModuleSource;
        var err = Console.Error;
        var text = new StringWriter();
        try
        {
            Cli.ModuleSource = () => ["ntdll.dll", "usvfs_x64.dll"];
            Console.SetError(text);
            int code = Cli.Run(["scan", "--mods", Dir("mods")]);
            Assert.Equal(4, code);
            Assert.Contains("Executables Blacklist", text.ToString());
            Assert.Contains("smp-hair-tool.exe", text.ToString());
        }
        finally { Cli.ModuleSource = saved; Console.SetError(err); }
    }

    // ---- the output mod is always <mods>\SMP Hair Auto: another mod of that name is renamed aside, never deleted ----

    [Fact]
    public void ClaimOutput_ForeignModNamedSmpHairAuto_IsRenamedAsideWithItsFiles()
    {
        string mods = Dir("mods");
        string other = Dir("mods", "SMP Hair Auto", "textures");
        File.WriteAllText(Path.Combine(other, "x.dds"), "someone else's file");
        var when = new DateTime(2026, 12, 1, 15, 20, 0);
        string moved = Cli.ClaimOutput(Path.Combine(mods, "SMP Hair Auto"), mods, when)!;
        Assert.Equal(Path.Combine(mods, "SMP Hair Auto (old 2026-12-01 15-20)"), moved);
        Assert.True(File.Exists(Path.Combine(moved, "textures", "x.dds")));
        Assert.False(Directory.Exists(Path.Combine(mods, "SMP Hair Auto")));
        // a second claim in the same minute gets its own name
        Dir("mods", "SMP Hair Auto", "meshes");
        File.WriteAllText(Path.Combine(mods, "SMP Hair Auto", "readme.txt"), "x");
        string moved2 = Cli.ClaimOutput(Path.Combine(mods, "SMP Hair Auto"), mods, when)!;
        Assert.NotEqual(moved, moved2);
    }

    [Fact]
    public void ClaimOutput_OursEmptyMetaIniOrOtherName_IsLeftAlone()
    {
        string mods = Dir("mods");
        string ours = Dir("mods", "SMP Hair Auto");
        File.WriteAllText(Path.Combine(ours, ModSource.OutputMarker), "{}");
        Assert.Null(Cli.ClaimOutput(ours, mods));
        File.Delete(Path.Combine(ours, ModSource.OutputMarker));
        File.WriteAllText(Path.Combine(ours, "meta.ini"), "");
        Assert.Null(Cli.ClaimOutput(ours, mods));
        string other = Dir("mods", "Some Other Mod", "meshes");
        Assert.Null(Cli.ClaimOutput(Path.GetDirectoryName(other)!, mods));
        Assert.True(Directory.Exists(other));
    }

    // ---- crash log: never a raw stack trace on screen, the details in a file ----

    [Fact]
    public void CrashLog_HoldsVersionCommandAndStack()
    {
        string path;
        try { throw new KeyNotFoundException("The given key 'MouthL' was not present in the dictionary."); }
        catch (Exception ex) { path = Cli.CrashLog(ex, ["convert", "--test"]); }
        try
        {
            string text = File.ReadAllText(path);
            Assert.Contains(Cli.ToolVersion, text);
            Assert.Contains("convert --test", text);
            Assert.Contains("MouthL", text);
            Assert.Contains("KeyNotFoundException", text);
        }
        finally { File.Delete(path); }
    }
}
