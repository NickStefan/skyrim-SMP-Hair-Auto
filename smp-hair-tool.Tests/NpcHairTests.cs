using System.Text;
using SmpHairTool;
using Xunit;

/// <summary>
/// 1.1.1: a hair that any NPC wears gets no override in SMP Hair Auto.esp. An extra part on such a head part makes the game
/// build that NPC's head at runtime instead of using its baked FaceGen (dark face, lost hair texture).
/// </summary>
public class NpcHairTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smp-hair-npc-" + Guid.NewGuid().ToString("N"));

    public NpcHairTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static byte[] Z(string s) => Encoding.Latin1.GetBytes(s + "\0");

    private static EspRecord Hair(uint id, string edid, string model) => new()
    {
        Type = "HDPT", FormId = id,
        Subs = [new("EDID", Z(edid)), new("MODL", Z(model)), new("DATA", [0x05]), new("PNAM", BitConverter.GetBytes(3u))],
    };

    private static EspRecord Npc(uint id, string edid, params uint[] headParts) => new()
    {
        Type = "NPC_", FormId = id,
        Subs = [new("EDID", Z(edid)), .. headParts.Select(h => new Subrecord("PNAM", BitConverter.GetBytes(h)))],
    };

    [Fact]
    public void HairWornByAnNpc_GetsNoOverride_OtherHairsKeepTheirColliders()
    {
        string data = Path.Combine(_root, "Data");
        string mods = Path.Combine(_root, "mods");
        string outMod = Path.Combine(mods, "SMP Hair Auto");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(outMod);
        // Skyrim.esm: three hairs; one NPC wears HairWorn.
        EspWriter.Write(Path.Combine(data, "Skyrim.esm"), [], [
            Hair(0x000801, "HairWorn", @"Actors\Character\Hair\worn.nif"),
            Hair(0x000802, "HairFree", @"Actors\Character\Hair\free.nif"),
            Hair(0x000803, "HairByPlugin", @"Actors\Character\Hair\byplugin.nif"),
            Npc(0x000900, "Mjoll", 0x000801),
        ], light: false, "test", "");
        // Another plugin dresses an NPC of its own in a Skyrim.esm hair (form ID through its master list).
        EspWriter.Write(Path.Combine(data, "Npcs.esp"), ["Skyrim.esm"], [Npc(0x01000800, "Sapphire", 0x00000803)],
            light: false, "test", "");

        var src = new ModSource { Root = mods, Layout = "mo2", Mods = [], GameData = data };
        var collider = new ColliderBuilder.ColliderNif(new EmbeddedCollider("SMPA_HeadCollider", "head", 1f, 1f),
            @"meshes\SMP Hair Auto\colliders\head.nif", FemaleOnly: false, Bones: ["NPC Head [Head]"]);
        var hairs = new Dictionary<string, List<ColliderBuilder.ColliderNif>>
        {
            [@"meshes\actors\character\hair\worn.nif"] = [collider],
            [@"meshes\actors\character\hair\free.nif"] = [collider],
            [@"meshes\actors\character\hair\byplugin.nif"] = [collider],
        };

        var result = HairPlugin.Build(src, hairs, outMod);

        Assert.Single(result.Overridden);
        Assert.StartsWith("HairFree ", result.Overridden[0]);
        Assert.Contains(result.Notes, n => n.Contains("worn by NPCs") && n.Contains("HairWorn") && n.Contains("HairByPlugin"));
        var esp = EspFile.Read(result.Path, "HDPT");
        Assert.DoesNotContain(esp.Records, r => r.EditorId is "HairWorn" or "HairByPlugin");
        var free = Assert.Single(esp.Records, r => r.EditorId == "HairFree");
        Assert.Contains(free.Subs, s => s.Type == "HNAM");
        Assert.Contains(esp.Records, r => r.EditorId == "SMPA_HeadCollider");
    }
}
