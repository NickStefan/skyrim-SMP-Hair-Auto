using System.Text;
using System.Text.Json;

namespace SmpHairTool;

/// <summary>One wig: a piece of armor that carries a converted hair, handed to the NPCs whose face the tool could not patch.</summary>
internal sealed class Wig
{
    /// <summary>Editor ID of the wig armor (and of its armor addon with an "AA" suffix).</summary>
    public string Name { get; set; } = "";
    /// <summary>Name shown in game.</summary>
    public string Display { get; set; } = "";
    /// <summary>Converted hair meshes (relative to meshes\) the wig shows: the hair and any converted hairline.</summary>
    public List<string> Meshes { get; set; } = [];
    /// <summary>Races of the NPCs that get it ("plugin|FORMID"), so the armor addon covers them.</summary>
    public List<string> Races { get; set; } = [];
    /// <summary>The NPCs that get it ("plugin|FORMID").</summary>
    public List<string> Npcs { get; set; } = [];
}

/// <summary>
/// The wigs of an output mod (smp-hair-tool-wigs.json next to the plugin). The plugin and the SPID file are always built from it, so
/// they match even after a run that was cancelled. SPID (Spell Perk Item Distributor) gives each wig to its NPCs as an item: it does
/// not touch their outfits.
/// </summary>
internal static class Wigs
{
    public const string ManifestName = "smp-hair-tool-wigs.json";
    public const string SpidName = "SMP Hair Auto_DISTR.ini";

    /// <summary>Biped slots of a wig: 31 (Hair) and 41 (Long Hair), the convention of wig mods. Nothing else, so circlets and helmets that use other slots do not replace it.</summary>
    public const uint BipedSlots = 0x2 | 0x800;

    public static List<Wig> Load(string outMod)
    {
        string p = Path.Combine(outMod, ManifestName);
        if (!File.Exists(p)) return [];
        try { return JsonSerializer.Deserialize<List<Wig>>(File.ReadAllText(p)) ?? []; }
        catch (JsonException) { return []; }
    }

    public static void Save(string outMod, List<Wig> wigs)
    {
        string p = Path.Combine(outMod, ManifestName);
        File.WriteAllText(p + ".partial", JsonSerializer.Serialize(wigs, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(p + ".partial", p, overwrite: true);
    }

    /// <summary>Removes the wigs of an earlier run (the option is off): the manifest and the SPID file.</summary>
    public static void Clear(string outMod)
    {
        foreach (var f in new[] { ManifestName, SpidName })
            try { string p = Path.Combine(outMod, f); if (File.Exists(p)) File.Delete(p); } catch (IOException) { }
    }

    /// <summary>The plugin parts of a "plugin|FORMID" reference: (plugin, local form ID).</summary>
    public static (string Plugin, uint Id) Parse(string s) { int i = s.LastIndexOf('|'); return (s[..i], Convert.ToUInt32(s[(i + 1)..], 16)); }
    public static string Key(string plugin, uint id) => $"{plugin}|{id & 0xFFFFFF:X6}";

    /// <summary>Editor ID safe characters only.</summary>
    public static string Safe(string s) => new string(s.Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_').ToArray());

    /// <summary>
    /// The SPID file: one Outfit line per outfit, giving it to exactly its NPCs (a form filter of NPC form IDs). An outfit holds the
    /// NPC's own default outfit plus the wig, so the NPC wears the wig and keeps its clothes (an item added to the inventory is not worn
    /// by itself). Form IDs are the ones the plugin gave the outfits this run (local IDs of the plugin).
    /// </summary>
    public static void WriteSpid(string outMod, IReadOnlyList<(Wig Wig, uint OutfitId, List<string> Npcs)> outfits, string pluginName)
    {
        string path = Path.Combine(outMod, SpidName);
        if (outfits.Count == 0) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } return; }
        var sb = new StringBuilder();
        sb.AppendLine("; Written by SMP Hair Auto. Needs Spell Perk Item Distributor (SPID).");
        sb.AppendLine("; Each line gives an outfit (the NPC's own outfit plus a wig holding a converted SMP hair) to the NPCs whose baked face could not be patched.");
        sb.AppendLine("; Outfit = outfit | no string filter | the NPCs it goes to");
        foreach (var (w, id, npcsOf) in outfits)
        {
            var npcs = npcsOf.Select(Parse).Select(n => $"0x{n.Id:X6}~{n.Plugin}");
            sb.AppendLine($"; {w.Display}: {npcsOf.Count} NPC(s)");
            sb.AppendLine($"Outfit = 0x{id & 0xFFFFFF:X}~{pluginName}|NONE|{string.Join(",", npcs)}");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    /// <summary>Outfit record: the given items (form IDs of armor or leveled items) as one INAM array.</summary>
    public static EspRecord Outfit(uint id, string name, byte[] items) => new()
    {
        Type = "OTFT", FormId = id,
        Subs = [new("EDID", EspWriter.Z(name)), new("INAM", items)],
    };

    // ------------------------------------------------------------------ plugin records

    /// <summary>Armor addon: the wig's meshes for the races of the NPCs that wear it. Both sexes use the same meshes (a wig only goes to NPCs that wear that very hair).</summary>
    public static EspRecord Addon(uint id, string name, string mesh, uint defaultRace, IEnumerable<uint> races)
    {
        var dnam = new byte[12];
        dnam[0] = 2; dnam[1] = 2;       // male / female priority
        var bod2 = new byte[8];
        BitConverter.GetBytes(BipedSlots).CopyTo(bod2, 0);
        BitConverter.GetBytes(2u).CopyTo(bod2, 4);   // armor type: clothing
        var subs = new List<Subrecord>
        {
            new("EDID", EspWriter.Z(name)),
            new("BOD2", bod2),
            new("RNAM", BitConverter.GetBytes(defaultRace)),
            new("DNAM", dnam),
            new("MOD2", EspWriter.Z(mesh)),
            new("MOD3", EspWriter.Z(mesh)),
        };
        foreach (var r in races.Distinct()) subs.Add(new("MODL", BitConverter.GetBytes(r)));
        return new EspRecord { Type = "ARMA", FormId = id, Subs = subs };
    }

    /// <summary>The wig armor: a clothing item on slots 31 and 41 listing its armor addons.</summary>
    public static EspRecord Armor(uint id, string name, string display, uint defaultRace, IEnumerable<uint> addons)
    {
        var bod2 = new byte[8];
        BitConverter.GetBytes(BipedSlots).CopyTo(bod2, 0);
        BitConverter.GetBytes(2u).CopyTo(bod2, 4);
        var subs = new List<Subrecord>
        {
            new("EDID", EspWriter.Z(name)),
            new("OBND", new byte[12]),
            new("FULL", EspWriter.Z(display)),
            new("BOD2", bod2),
            new("RNAM", BitConverter.GetBytes(defaultRace)),
        };
        foreach (var a in addons) subs.Add(new("MODL", BitConverter.GetBytes(a)));
        subs.Add(new("DATA", new byte[8]));      // value 0, weight 0
        subs.Add(new("DNAM", new byte[4]));      // armor rating 0
        return new EspRecord { Type = "ARMO", FormId = id, Subs = subs };
    }
}
