using System.Text;
using SmpHairTool;
using Xunit;

/// <summary>
/// 1.2: NPC face patching. The pass skips what it cannot patch safely, a hair record gets colliders only when every NPC wearing it
/// was patched, and the byte-level steps and the offline check behave as the hand-built, in-game-proven faces need them to.
/// </summary>
public class NpcFaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smp-hair-npcface-" + Guid.NewGuid().ToString("N"));

    public NpcFaceTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    private static byte[] Z(string s) => Encoding.Latin1.GetBytes(s + "\0");

    private static EspRecord Hair(uint id, string edid, string model, params uint[] extras) => new()
    {
        Type = "HDPT", FormId = id,
        Subs = [new("EDID", Z(edid)), new("MODL", Z(model)), new("DATA", [0x05]), new("PNAM", BitConverter.GetBytes(3u)),
                .. extras.Select(e => new Subrecord("HNAM", BitConverter.GetBytes(e)))],
    };

    private static EspRecord Npc(uint id, string edid, uint template = 0, ushort templateFlags = 0, params uint[] parts)
    {
        var acbs = new byte[24]; BitConverter.GetBytes(templateFlags).CopyTo(acbs, 18);
        var subs = new List<Subrecord> { new("EDID", Z(edid)), new("ACBS", acbs) };
        if (template != 0) subs.Add(new("TPLT", BitConverter.GetBytes(template)));
        subs.AddRange(parts.Select(h => new Subrecord("PNAM", BitConverter.GetBytes(h))));
        return new EspRecord { Type = "NPC_", FormId = id, Subs = subs };
    }

    private static ColliderBuilder.ColliderNif Collider(string shape, string tag, string mesh, bool femaleOnly, int level = 0) =>
        new(new EmbeddedCollider(shape, tag, 1f, 1f), mesh, femaleOnly, ["NPC Head [Head]", "NPC Spine2 [Spn2]"], level);

    // ------------------------------------------------------------------ the colliders a hair record gets

    [Fact]
    public void ExtrasFor_FollowsTheHairsSex_InListOrder()
    {
        var head = Collider("SMPA_HeadCollider", CollisionSetup.HeadTag, "h.nif", femaleOnly: false);
        var body = Collider("SMPA_VirtualHairCollision_2", CollisionSetup.BodyTag, "b.nif", femaleOnly: true, level: 2);
        // female (flag 4) and unknown (0): the female head part; male (2): the male one; unisex (6): both; the body collider always once.
        Assert.Equal([(head, false), (body, false)], HairPlugin.ExtrasFor(0x04, [head, body]));
        Assert.Equal([(head, false), (body, false)], HairPlugin.ExtrasFor(0x00, [head, body]));
        Assert.Equal([(head, true), (body, false)], HairPlugin.ExtrasFor(0x02, [head, body]));
        Assert.Equal([(head, false), (head, true), (body, false)], HairPlugin.ExtrasFor(0x06, [head, body]));
    }

    // ------------------------------------------------------------------ which hair records the plugin may give colliders

    private (ModSource Src, string OutMod, IReadOnlyDictionary<string, List<ColliderBuilder.ColliderNif>> Hairs) Setup()
    {
        string data = Path.Combine(_root, "Data"), mods = Path.Combine(_root, "mods"), outMod = Path.Combine(mods, "SMP Hair Auto");
        Directory.CreateDirectory(data); Directory.CreateDirectory(outMod);
        EspWriter.Write(Path.Combine(data, "Skyrim.esm"), [], [
            Hair(0x000801, "HairSafe", @"Actors\Character\Hair\safe.nif"),
            Hair(0x000802, "HairUnsafe", @"Actors\Character\Hair\unsafe.nif"),
            Hair(0x000803, "HairLine", @"Actors\Character\Hair\line.nif"),
            Hair(0x000804, "HairMain", @"Actors\Character\Hair\main.nif", 0x000803),   // HairLine is an extra part of HairMain
            Npc(0x000900, "Mjoll", 0, 0, 0x000801),
            Npc(0x000901, "Sapphire", 0, 0, 0x000802),
            Npc(0x000902, "Lydia", 0, 0, 0x000804),
        ], light: false, "test", "");
        var src = new ModSource { Root = mods, Layout = "mo2", Mods = [], GameData = data };
        var c = Collider("SMPA_HeadCollider", CollisionSetup.HeadTag, @"SMP Hair Auto\Colliders\head.nif", femaleOnly: false);
        var hairs = new Dictionary<string, List<ColliderBuilder.ColliderNif>>
        {
            [@"meshes\actors\character\hair\safe.nif"] = [c], [@"meshes\actors\character\hair\unsafe.nif"] = [c],
            [@"meshes\actors\character\hair\line.nif"] = [c], [@"meshes\actors\character\hair\main.nif"] = [c],
        };
        return (src, outMod, hairs);
    }

    [Fact]
    public void Plugin_GivesCollidersToNpcWornHair_OnlyWhenEveryWearerWasPatched_NeverToExtraParts()
    {
        var (src, outMod, hairs) = Setup();
        HashSet<(string, uint)> safe = [("skyrim.esm", 0x000801), ("skyrim.esm", 0x000803), ("skyrim.esm", 0x000804)];
        var result = HairPlugin.Build(src, hairs, outMod, null, safe);
        var esp = EspFile.Read(result.Path, "HDPT");
        Assert.Contains(esp.Records, r => r.EditorId == "HairSafe");        // worn, every wearer patched
        Assert.Contains(esp.Records, r => r.EditorId == "HairMain");
        Assert.DoesNotContain(esp.Records, r => r.EditorId == "HairUnsafe"); // worn by an NPC that was not patched
        Assert.DoesNotContain(esp.Records, r => r.EditorId == "HairLine");   // an extra part of a worn hair: even a "safe" one stays alone
        Assert.Contains(result.Notes, n => n.Contains("extra parts of a head part NPCs wear") && n.Contains("HairLine"));
        Assert.Contains(result.Notes, n => n.Contains("faces were not patched") && n.Contains("HairUnsafe"));
        // the colliders were added after the hair's own extras, in order
        var main = esp.Records.Single(r => r.EditorId == "HairMain");
        var hnam = main.Subs.Where(s => s.Type == "HNAM").Select(s => s.U32).ToList();
        Assert.Equal(2, hnam.Count);
        Assert.Equal(0x000803u, hnam[0] & 0xFFFFFF);
    }

    // ------------------------------------------------------------------ the pass skips what it cannot patch

    [Fact]
    public void Pass_SkipsNpcWithoutBakedFace_AndTemplateFaces_AndMakesNoHairSafe()
    {
        var (src, outMod, hairs) = Setup();
        // a second plugin: a templated NPC (Use Traits) wearing HairSafe too
        string data = src.GameData!;
        EspWriter.Write(Path.Combine(data, "Npcs.esp"), ["Skyrim.esm"], [Npc(0x01000800, "Templated", template: 0x00000900, templateFlags: 1, parts: 0x00000801)], light: false, "test", "");
        var report = NpcFaces.Run(src, outMod, hairs, null, _ => { });
        Assert.All(report.Entries, e => Assert.NotEqual("patched", e.Status));
        Assert.Contains(report.Entries, e => e.Npc.StartsWith("Mjoll") && e.Detail.Contains("no baked face file"));
        Assert.Contains(report.Entries, e => e.Npc.StartsWith("Templated") && e.Detail.Contains("template"));
        Assert.Contains(report.Entries, e => e.Npc.StartsWith("Lydia") && e.Detail.Contains("no baked face file"));
        Assert.Empty(report.SafeHairs);
        Assert.False(Directory.Exists(Path.Combine(outMod, "smp-hair-tool-npc-staging")));
    }

    [Fact]
    public void Pass_NpcWithoutConvertedHair_IsNotListed()
    {
        var (src, outMod, hairs) = Setup();
        var report = NpcFaces.Run(src, outMod, new Dictionary<string, List<ColliderBuilder.ColliderNif>>(), null, _ => { });
        Assert.Empty(report.Entries);
    }

    // ------------------------------------------------------------------ what an earlier run left in the output mod

    [Fact]
    public void SafeHairs_AreReadFromTheManifest_AndDropWhenAFaceFileIsGone()
    {
        string outMod = Path.Combine(_root, "out"); Directory.CreateDirectory(outMod);
        string nifA = @"meshes\a.nif", xmlA = @"meshes\a.xml", nifB = @"meshes\b.nif", xmlB = @"meshes\b.xml";
        foreach (var f in new[] { nifA, xmlA, nifB, xmlB }) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(outMod, f))!); File.WriteAllText(Path.Combine(outMod, f), "x"); }
        var m = new NpcFaces.Manifest
        {
            Faces = [new("Skyrim.esm", "000001", nifA, xmlA, ["skyrim.esm|000801"]), new("Skyrim.esm", "000002", nifB, xmlB, ["skyrim.esm|000801", "skyrim.esm|000802"])],
        };
        File.WriteAllText(Path.Combine(outMod, NpcFaces.ManifestName), System.Text.Json.JsonSerializer.Serialize(m));
        Assert.Equal(2, NpcFaces.LoadSafeHairs(outMod).Count);
        File.Delete(Path.Combine(outMod, nifB));                                     // one of the two wearers of 000801 is gone
        var safe = NpcFaces.LoadSafeHairs(outMod);
        Assert.DoesNotContain(("skyrim.esm", 0x000801u), safe);                       // so that hair is no longer safe
        Assert.DoesNotContain(("skyrim.esm", 0x000802u), safe);
        Assert.Empty(NpcFaces.LoadSafeHairs(Path.Combine(_root, "nothing")));
    }

    // ------------------------------------------------------------------ byte-level steps and the offline check (real SE hair NIF fixture)

    private static string? Fixture()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string f = Path.Combine(d.FullName, "test-fixtures", "inspect-old", "meshes", "KS Hairdo's");
            if (Directory.Exists(f)) return Directory.EnumerateFiles(f, "*.nif").OrderBy(x => x).FirstOrDefault();
        }
        return null;
    }

    [Fact]
    public void NifBlocks_RoundTrip_IsByteIdentical_AndCheckAgainstItselfIsClean()
    {
        string? nif = Fixture(); if (nif == null) return;
        var bytes = File.ReadAllBytes(nif);
        var blocks = NifBlocks.Read(bytes);
        Assert.Equal(bytes, blocks.ToBytes());
        string copy = Path.Combine(_root, "copy.nif"); File.WriteAllBytes(copy, bytes);
        var check = NpcFaceNif.Check(nif, copy);
        Assert.Empty(check.Problems);
    }

    [Fact]
    public void Check_FindsABlockThatDoesNotParseToItsEnd()
    {
        string? nif = Fixture(); if (nif == null) return;
        var blocks = NifBlocks.Read(nif);
        int node = Enumerable.Range(0, blocks.Blocks.Count).First(i => blocks.TypeOf(i) is "NiNode" or "BSFadeNode");
        blocks.Blocks[node] = [.. blocks.Blocks[node], 1, 2, 3, 4];
        string bad = Path.Combine(_root, "bad.nif"); File.WriteAllBytes(bad, blocks.ToBytes());
        var check = NpcFaceNif.Check(nif, bad);
        Assert.Contains(check.Problems, p => p.Contains("bytes left over"));
    }

    [Fact]
    public void RestoreTextureSets_PutsTheSourceBlocksBack()
    {
        string? nif = Fixture(); if (nif == null) return;
        var blocks = NifBlocks.Read(nif);
        int ts = Enumerable.Range(0, blocks.Blocks.Count).FirstOrDefault(i => blocks.TypeOf(i) == "BSShaderTextureSet", -1);
        if (ts < 0) return;
        blocks.Blocks[ts] = [.. blocks.Blocks[ts], 0];      // what nifly's rewrite does to a texture set (it changes the block)
        string patched = Path.Combine(_root, "patched.nif"); File.WriteAllBytes(patched, blocks.ToBytes());
        Assert.Equal(1, NpcFaceNif.RestoreTextureSets(nif, patched));
        Assert.Equal(File.ReadAllBytes(nif), File.ReadAllBytes(patched));
        Assert.Equal(0, NpcFaceNif.RestoreTextureSets(nif, patched));
    }
}
