using System.Text.Json;

namespace SmpHairTool;

/// <summary>One NPC in the face report.</summary>
internal sealed record NpcFaceEntry(string Npc, string Origin, string LocalId, string Status, string Detail, List<string> Hairs,
                                    string? SourceFace, string? SourceMod, string? Output, List<string> Shapes);

internal sealed class NpcFaceReport
{
    public List<NpcFaceEntry> Entries { get; } = [];
    public List<string> Notes { get; } = [];
    /// <summary>Hair records worn only by NPCs whose faces were patched: the plugin gives them the colliders.</summary>
    public HashSet<(string, uint)> SafeHairs { get; } = [];
    public int Patched => Entries.Count(e => e.Status == "patched");
    public int Skipped => Entries.Count(e => e.Status == "skipped");
    public int Errors => Entries.Count(e => e.Status == "error");
}

/// <summary>
/// Patches the baked FaceGen face of every NPC that wears a converted hair, so the hair has physics on that NPC too (an NPC's face is
/// pre-built: head, hair and every extra part are baked into one NIF; adding physics means patching that file, not only the hair).
///
/// For each NPC (the winning record of every NPC_ in the load order) that wears a converted hair: find its baked face by origin plugin
/// and form ID (loose files by mod priority, then BSA archives), skip what cannot be patched safely, patch a copy with
/// <see cref="NpcFacePatcher"/>, check the copy offline, and write it into the output mod only (never into a source mod). A hair record
/// gets the colliders as extra parts only when EVERY NPC wearing it was patched (a baked face must list exactly the shapes of the head
/// parts the NPC wears; otherwise the game builds that head at runtime: dark face, hair textures lost), see <see cref="HairPlugin"/>.
/// </summary>
internal static class NpcFaces
{
    public const string ManifestName = "smp-hair-tool-npcfaces.json";
    private const string StagingDir = "smp-hair-tool-npc-staging";

    private sealed record Hdpt((string, uint) Key, string Edid, string Model, uint Type, byte Sex, string From, List<(string, uint)> Extras);
    private sealed record Npc((string, uint) Key, string Origin, string Edid, string Name, List<(string, uint)> Parts, bool TraitsFromTemplate, string? Template);
    private sealed record Stage(Npc Npc, string StagedNif, string StagedXml, string RelNif, string RelXml, List<(string, uint)> WornHairs, NpcFaceEntry Entry);

    public sealed record ManifestFace(string Origin, string Id, string Nif, string Xml, List<string> Hairs);
    public sealed class Manifest { public List<ManifestFace> Faces { get; set; } = []; }

    private static string HairKey((string, uint) k) => $"{k.Item1}|{k.Item2:X6}";
    private static (string, uint) ParseKey(string s) { var p = s.Split('|'); return (p[0], Convert.ToUInt32(p[1], 16)); }

    // ------------------------------------------------------------------ what earlier runs left in the output mod

    public static Manifest LoadManifest(string outMod)
    {
        string p = Path.Combine(outMod, ManifestName);
        if (!File.Exists(p)) return new();
        try { return JsonSerializer.Deserialize<Manifest>(File.ReadAllText(p)) ?? new(); }
        catch (JsonException) { return new(); }
    }

    /// <summary>
    /// Hair records the plugin may give colliders: every one whose patched NPC faces are still in the output mod. Used for every plugin
    /// write, so a plugin written after a cancelled or crashed run still matches the face files that are there.
    /// </summary>
    public static HashSet<(string, uint)> LoadSafeHairs(string outMod)
    {
        var m = LoadManifest(outMod);
        var safe = new HashSet<(string, uint)>();
        var broken = new HashSet<(string, uint)>();
        foreach (var f in m.Faces)
        {
            bool there = File.Exists(Path.Combine(outMod, f.Nif)) && File.Exists(Path.Combine(outMod, f.Xml));
            foreach (var h in f.Hairs.Select(ParseKey)) { if (there) safe.Add(h); else broken.Add(h); }
        }
        safe.ExceptWith(broken);
        return safe;
    }

    // ------------------------------------------------------------------ the pass

    /// <param name="converted">Converted hair mesh (lower-case, relative to meshes\) -> the collider head parts it gets.</param>
    public static NpcFaceReport Run(ModSource src, string outMod, IReadOnlyDictionary<string, List<ColliderBuilder.ColliderNif>> converted,
                                    Action<object>? emit = null, Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        var report = new NpcFaceReport();
        var wanted = converted.ToDictionary(kv => HeadPartIndex.Norm(kv.Key), kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        string stage = Path.Combine(outMod, StagingDir);
        if (Directory.Exists(stage)) Directory.Delete(stage, true);

        // ---- 1. the winning HDPT and NPC_ records
        var order = HairPlugin.LoadOrder(src); var files = HairPlugin.PluginFiles(src);
        var hdpt = new Dictionary<(string, uint), Hdpt>();
        var npcs = new Dictionary<(string, uint), Npc>();
        var allWorn = new HashSet<(string, uint)>();     // head parts listed by ANY NPC_ record (the plugin builder leaves those alone)
        foreach (var name in HairPlugin.Implicit.Concat(order).Distinct(StringComparer.OrdinalIgnoreCase)
                     .Where(n => !n.Equals(HairPlugin.PluginName, StringComparison.OrdinalIgnoreCase)))
        {
            if (!files.TryGetValue(name, out var path)) continue;
            EspFile f;
            try { f = EspFile.Read(path, "HDPT", "NPC_"); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException) { report.Notes.Add($"could not read {name}: {ex.Message}"); continue; }
            foreach (var r in f.Records)
            {
                var key = (f.Owner(r.FormId).ToLowerInvariant(), r.FormId & 0xFFFFFF);
                if (r.Type == "HDPT")
                {
                    if (r.EditorId == null || r.Model == null) { hdpt.Remove(key); continue; }
                    var pn = r.Subs.FirstOrDefault(s => s.Type == "PNAM" && s.Data.Length == 4);
                    var dt = r.Subs.FirstOrDefault(s => s.Type == "DATA");
                    var extras = r.Subs.Where(s => s.Type == "HNAM" && s.Data.Length == 4).Select(s => (f.Owner(s.U32).ToLowerInvariant(), s.U32 & 0xFFFFFF)).ToList();
                    hdpt[key] = new Hdpt(key, r.EditorId, r.Model, pn?.U32 ?? 0, dt is { Data.Length: > 0 } ? dt.Data[0] : (byte)0, name, extras);
                }
                else
                {
                    var parts = r.Subs.Where(s => s.Type == "PNAM" && s.Data.Length == 4).Select(s => (f.Owner(s.U32).ToLowerInvariant(), s.U32 & 0xFFFFFF)).ToList();
                    allWorn.UnionWith(parts);
                    var acbs = r.Subs.FirstOrDefault(s => s.Type == "ACBS"); var tplt = r.Subs.FirstOrDefault(s => s.Type == "TPLT");
                    bool traits = tplt is { Data.Length: >= 4 } && acbs is { Data.Length: >= 20 } && (BitConverter.ToUInt16(acbs.Data, 18) & 1) != 0 && tplt.U32 != 0;
                    // A localized plugin keeps a 4-byte string ID here instead of the name.
                    var fn = r.Subs.FirstOrDefault(s => s.Type == "FULL");
                    string full = fn is { Data.Length: > 4 } && fn.Data.All(c => c is 0 or >= 32 and < 127) ? fn.Text : "";
                    npcs[key] = new Npc(key, f.Owner(r.FormId), r.EditorId ?? "", full, parts, traits, traits ? f.Owner(tplt!.U32) + ":" + (tplt.U32 & 0xFFFFFF).ToString("X6") : null);
                }
            }
        }
        // Extra parts of a worn head part (a hairline): the plugin never adds colliders to them, so their faces carry physics only.
        var wornExtras = allWorn.Where(hdpt.ContainsKey).SelectMany(k => hdpt[k].Extras).ToHashSet();
        var hdptModel = hdpt.Values.GroupBy(h => h.Edid, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last().Model, StringComparer.OrdinalIgnoreCase);
        var hdptType = hdpt.Values.GroupBy(h => h.Edid, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last().Type, StringComparer.OrdinalIgnoreCase);
        var ctx = new NpcFacePatcher.Context { Conv = outMod, HdptModel = hdptModel, HdptType = hdptType };

        // ---- 2. NPCs wearing a converted hair
        string Label(Npc n) => (n.Edid.Length > 0 ? n.Edid : n.Key.Item2.ToString("X6")) + (n.Name.Length > 0 && n.Name != n.Edid ? $" ({n.Name})" : "");
        var candidates = new List<(Npc Npc, List<(string, uint)> Worn)>();
        foreach (var n in npcs.Values.OrderBy(n => n.Origin, StringComparer.OrdinalIgnoreCase).ThenBy(n => n.Key.Item2))
        {
            var worn = n.Parts.Where(k => hdpt.TryGetValue(k, out var h) && wanted.ContainsKey(HeadPartIndex.Norm(h.Model))).Distinct().ToList();
            if (worn.Count > 0) candidates.Add((n, worn));
        }
        emit?.Invoke(new { Event = "npc-start", Total = candidates.Count });
        log($"\nNPC faces: {candidates.Count} NPC(s) wear a converted hair.");

        var faceFinder = new FaceFinder(src, outMod);
        var staged = new List<Stage>();
        var wearers = new Dictionary<(string, uint), List<Npc>>();     // hair record -> the NPCs whose own head parts list it
        int index = 0;
        foreach (var (npc, worn) in candidates)
        {
            index++;
            emit?.Invoke(new { Event = "npc", Index = index, Total = candidates.Count, Npc = Label(npc) });
            var hairNames = worn.Select(k => hdpt[k].Edid).ToList();
            NpcFaceEntry Fail(string status, string detail, string? srcFace = null, string? srcMod = null) =>
                new(Label(npc), npc.Origin, npc.Key.Item2.ToString("X6"), status, detail, hairNames, srcFace, srcMod, null, []);
            if (npc.TraitsFromTemplate)
            {
                report.Entries.Add(Fail("skipped", $"its face comes from the template NPC {npc.Template} (the template's own face is patched when it wears a converted hair)"));
                continue;
            }
            foreach (var k in worn) { if (!wearers.TryGetValue(k, out var l)) wearers[k] = l = []; l.Add(npc); }
            try
            {
                // Which collider head parts the hair records list for this NPC.
                var asExtra = worn.Where(k => wanted[HeadPartIndex.Norm(hdpt[k].Model)].Count > 0 && wornExtras.Contains(k)).ToList();
                if (asExtra.Count > 0)
                { report.Entries.Add(Fail("skipped", $"{string.Join(", ", asExtra.Select(k => hdpt[k].Edid))} is also an extra part of another head part NPCs wear, which cannot get colliders; the hair's physics needs them")); continue; }
                var withCollider = worn.Where(k => wanted[HeadPartIndex.Norm(hdpt[k].Model)].Count > 0).ToList();
                if (withCollider.Count > 1)
                { report.Entries.Add(Fail("skipped", $"wears {withCollider.Count} converted head parts that all get colliders ({string.Join(", ", withCollider.Select(k => hdpt[k].Edid))}); not supported")); continue; }
                var colliders = new List<FaceCollider>();
                if (withCollider.Count == 1)
                {
                    var h = hdpt[withCollider[0]];
                    foreach (var (c, male) in HairPlugin.ExtrasFor(h.Sex, wanted[HeadPartIndex.Norm(h.Model)]))
                    {
                        string shape = male ? ColliderBuilder.MaleShape(c.Declaration.Shape) : c.Declaration.Shape;
                        bool isHead = c.Declaration.Tag == CollisionSetup.HeadTag || c.Declaration.Shape.Contains("HeadCollider", StringComparison.Ordinal);
                        string? body = null;
                        if (!isHead)
                        {
                            body = c.File ?? Path.Combine(outMod, "meshes", c.MeshRel);
                            if (!File.Exists(body)) throw new InvalidDataException($"collider file missing: {body}");
                        }
                        colliders.Add(new FaceCollider(shape, isHead, body));
                    }
                }
                string fileName = $"00{npc.Key.Item2:X6}.nif";
                string relNif = Path.Combine("meshes", "actors", "character", "facegendata", "facegeom", npc.Origin, fileName);
                string relXml = Path.Combine("meshes", "SMP Hair Auto", "FaceGen", npc.Origin, $"00{npc.Key.Item2:X6}.xml");
                var found = faceFinder.Find(npc.Origin, fileName, stage);
                if (found == null) { report.Entries.Add(Fail("skipped", "no baked face file (not in any enabled mod or game archive): the head is built at runtime")); continue; }
                var (srcPath, srcMod) = found.Value;
                if (NpcFacePatcher.HasSmp(srcPath)) { report.Entries.Add(Fail("skipped", "its face already carries SMP physics", srcPath, srcMod)); continue; }
                uint bsver = NpcFacePatcher.BsVersion(srcPath);
                if (bsver is not (83 or 100)) { report.Entries.Add(Fail("skipped", $"unknown NIF format (bsver {bsver})", srcPath, srcMod)); continue; }

                string sNif = Path.Combine(stage, "out", relNif), sXml = Path.Combine(stage, "out", relXml);
                string xmlRef = @"Data\" + relXml;
                var pr = NpcFacePatcher.Patch(srcPath, sNif, sXml, xmlRef, ctx, colliders);
                if (pr.Skipped != null) { report.Entries.Add(Fail("skipped", pr.Skipped, srcPath, srcMod)); continue; }

                // Byte-level steps and the offline checks (the same ones that cleared the hand-built Mjoll, Ogur and Sapphire faces).
                NpcFaceNif.RestoreTextureSets(srcPath, sNif);
                foreach (var c in colliders.Where(c => !c.IsHead)) NpcFaceNif.SetBodyPart(sNif, c.Shape, NpcFacePatcher.ColliderBodyPart);
                var problems = FaceProblems(srcPath, sNif, pr, colliders);
                if (problems.Count > 0)
                {
                    report.Entries.Add(Fail("error", "failed the offline check, not written: " + string.Join("; ", problems.Take(5)), srcPath, srcMod));
                    continue;
                }
                foreach (var line in pr.Log) log("    " + line);
                string fmt = bsver == 83 ? "old (LE) format" : "SE format";
                var entry = new NpcFaceEntry(Label(npc), npc.Origin, npc.Key.Item2.ToString("X6"), "patched",
                    $"{fmt}; hair {string.Join(", ", pr.HairShapes)}" + (pr.ColliderShapes.Count > 0 ? $"; colliders {string.Join(", ", pr.ColliderShapes)}" : "; no colliders"),
                    hairNames, srcPath, srcMod, relNif, pr.HairShapes.Concat(pr.ColliderShapes).ToList());
                staged.Add(new Stage(npc, sNif, sXml, relNif, relXml, worn, entry));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                report.Entries.Add(Fail("error", $"{ex.GetType().Name}: {ex.Message}"));
            }
        }

        // ---- 3. a hair record may only get colliders when every NPC wearing it was patched; drop the rest until that holds
        var droppedWhy = new Dictionary<Npc, string>();
        bool changed = true;
        while (changed)
        {
            changed = false;
            var ok = staged.Where(s => !droppedWhy.ContainsKey(s.Npc)).Select(s => s.Npc).ToHashSet();
            foreach (var (hair, list) in wearers)
            {
                var bad = list.Where(n => !ok.Contains(n)).ToList();
                if (bad.Count == 0) continue;
                foreach (var s in staged.Where(s => s.WornHairs.Contains(hair) && !droppedWhy.ContainsKey(s.Npc)))
                {
                    droppedWhy[s.Npc] = $"the hair {hdpt[hair].Edid} is also worn by {string.Join(", ", bad.Take(3).Select(Label))}{(bad.Count > 3 ? ", ..." : "")} whose face could not be patched; a shared hair record cannot get colliders for only some of its wearers";
                    changed = true;
                }
            }
        }
        var committed = staged.Where(s => !droppedWhy.ContainsKey(s.Npc)).ToList();
        foreach (var s in staged.Where(s => droppedWhy.ContainsKey(s.Npc)))
            report.Entries.Add(s.Entry with { Status = "skipped", Detail = droppedWhy[s.Npc], Output = null });
        foreach (var s in committed) report.Entries.Add(s.Entry);

        // ---- 4. commit: only into the output mod; faces an earlier run wrote and this one did not are removed (they are ours)
        var old = LoadManifest(outMod);
        var keep = committed.Select(s => s.RelNif).Concat(committed.Select(s => s.RelXml)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in old.Faces.SelectMany(f => new[] { f.Nif, f.Xml }).Where(p => !keep.Contains(p)))
            try { string p = Path.Combine(outMod, f); if (File.Exists(p)) File.Delete(p); } catch (IOException) { }
        var manifest = new Manifest();
        foreach (var s in committed)
        {
            foreach (var rel in new[] { s.RelNif, s.RelXml })
            {
                string dest = Path.Combine(outMod, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(rel == s.RelNif ? s.StagedNif : s.StagedXml, dest, overwrite: true);
            }
            manifest.Faces.Add(new ManifestFace(s.Npc.Origin, s.Npc.Key.Item2.ToString("X6"), s.RelNif, s.RelXml, s.WornHairs.Select(HairKey).ToList()));
        }
        var tmp = Path.Combine(outMod, ManifestName + ".partial");
        File.WriteAllText(tmp, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, Path.Combine(outMod, ManifestName), overwrite: true);
        if (Directory.Exists(stage)) try { Directory.Delete(stage, true); } catch (IOException) { }
        report.SafeHairs.UnionWith(LoadSafeHairs(outMod));

        // ---- 5. notes
        var mods = report.Entries.Where(e => e.Status == "patched" && e.SourceMod != null).Select(e => e.SourceMod!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
        if (mods.Count > 0)
            report.Notes.Add($"The patched faces replace the originals only when the output mod \"{Path.GetFileName(outMod)}\" is BELOW (higher priority than) the mods they come from: {string.Join(", ", mods)}.");

        foreach (var e in report.Entries)
            log($"  {e.Status.ToUpperInvariant(),-7} {e.Npc} [{e.Origin} {e.LocalId}]: {e.Detail}");
        foreach (var n in report.Notes) log("  note: " + n);
        log($"NPC faces: patched {report.Patched}, skipped {report.Skipped}, errors {report.Errors}.");
        emit?.Invoke(new { Event = "npc-done", Patched = report.Patched, Skipped = report.Skipped, Errors = report.Errors });
        return report;
    }

    /// <summary>The checks of a staged face: the offline structural check, only the hair rig's bone nodes added, exactly the expected shapes.</summary>
    private static List<string> FaceProblems(string srcPath, string patched, FacePatchResult pr, IReadOnlyList<FaceCollider> colliders)
    {
        var problems = new List<string>();
        var chk = NpcFaceNif.Check(srcPath, patched);
        problems.AddRange(chk.Problems);
        var before = NifBlocks.Read(srcPath); var after = NifBlocks.Read(patched);
        var oldNodes = Enumerable.Range(0, before.Blocks.Count).Where(i => before.TypeOf(i) is "NiNode" or "BSFadeNode" or "BSFaceGenNiNodeSkinned").Select(before.NameOf).ToHashSet();
        var newNodes = Enumerable.Range(0, after.Blocks.Count).Where(i => after.TypeOf(i) is "NiNode" or "BSFadeNode" or "BSFaceGenNiNodeSkinned").Select(after.NameOf).Where(n => !oldNodes.Contains(n)).ToList();
        var stray = newNodes.Where(n => !pr.AddedNodes.Contains(n)).ToList();
        if (stray.Count > 0) problems.Add("bone nodes that are not part of the hair rig: " + string.Join(", ", stray.Take(5)));
        var shapes = Enumerable.Range(0, after.Blocks.Count).Where(i => after.TypeOf(i) is "NiTriShape" or "BSTriShape" or "BSDynamicTriShape").Select(after.NameOf).ToList();
        foreach (var c in colliders)
            if (shapes.Count(s => s == c.Shape) != 1) problems.Add($"collider shape {c.Shape} found {shapes.Count(s => s == c.Shape)} time(s)");
        var smpShapes = shapes.Where(s => s.StartsWith("SMPA_", StringComparison.Ordinal)).Except(colliders.Select(c => c.Shape)).ToList();
        if (smpShapes.Count > 0) problems.Add("unexpected shapes: " + string.Join(", ", smpShapes));
        foreach (var h in pr.HairShapes) if (!shapes.Contains(h)) problems.Add($"hair shape {h} missing");
        return problems;
    }

    /// <summary>
    /// Finds an NPC's baked face: loose files of the enabled mods by priority (highest wins), then the BSA archives of the mods and of the
    /// game's Data folder. The output mod is never a source (the mod folders the scan skips include it).
    /// </summary>
    private sealed class FaceFinder
    {
        private readonly ModSource _src;
        private Dictionary<string, (BsaArchive Bsa, BsaArchive.Entry Entry, string Where)>? _bsa;
        private readonly string _out;
        public FaceFinder(ModSource src, string outMod) { _src = src; _out = Path.GetFullPath(outMod); }

        public (string Path, string Mod)? Find(string origin, string fileName, string stage)
        {
            string rel = Path.Combine("meshes", "actors", "character", "facegendata", "facegeom", origin, fileName);
            foreach (var m in _src.Mods.Where(m => m.Enabled != false && !Path.GetFullPath(m.Dir).Equals(_out, StringComparison.OrdinalIgnoreCase))
                                       .OrderByDescending(m => m.Priority ?? -1))
            {
                string p = Path.Combine(m.Dir, rel);
                if (File.Exists(p)) return (p, m.Name);
            }
            _bsa ??= IndexArchives();
            string key = (@"meshes\actors\character\facegendata\facegeom\" + origin + "\\" + fileName).ToLowerInvariant();
            if (_bsa.TryGetValue(key, out var hit))
            {
                string dest = Path.Combine(stage, "src", origin, fileName);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.WriteAllBytes(dest, hit.Bsa.Read(hit.Entry));
                return (dest, hit.Where);
            }
            return null;
        }

        private Dictionary<string, (BsaArchive, BsaArchive.Entry, string)> IndexArchives()
        {
            var map = new Dictionary<string, (BsaArchive, BsaArchive.Entry, string)>(StringComparer.OrdinalIgnoreCase);
            var archives = new List<(string File, string Where)>();
            foreach (var m in _src.Mods.Where(m => m.Enabled != false && !Path.GetFullPath(m.Dir).Equals(_out, StringComparison.OrdinalIgnoreCase)).OrderByDescending(m => m.Priority ?? -1))
                foreach (var b in Directory.EnumerateFiles(m.Dir, "*.bsa")) archives.Add((b, m.Name));
            if (_src.GameData != null && Directory.Exists(_src.GameData))
                foreach (var b in Directory.EnumerateFiles(_src.GameData, "*.bsa").OrderBy(b => b, StringComparer.OrdinalIgnoreCase)) archives.Add((b, "game archive " + Path.GetFileName(b)));
            foreach (var (file, where) in archives)
            {
                BsaArchive bsa;
                try { bsa = new BsaArchive(file); } catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException) { continue; }
                foreach (var e in bsa.Entries)
                    if (e.Path.StartsWith(@"meshes\actors\character\facegendata\facegeom\", StringComparison.OrdinalIgnoreCase))
                        map.TryAdd(e.Path.ToLowerInvariant(), (bsa, e, where));
            }
            return map;
        }
    }
}
