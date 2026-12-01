using System.Numerics;
using System.Xml.Linq;
using System.Xml.Schema;
using nifly;
using Vector3 = System.Numerics.Vector3;

namespace SmpHairTool;

/// <summary>Structural comparison of two hair NIFs (nodes, extra data, shapes, bones, weights) and their SMP XMLs.</summary>
internal static class Validator
{
    public static int Diff(string aPath, string bPath)
    {
        using var a = Nif.Load(Path.GetFullPath(aPath));
        using var b = Nif.Load(Path.GetFullPath(bPath));
        int diffs = 0;
        void D(string msg) { diffs++; Console.WriteLine("  DIFF " + msg); }
        void Ok(string msg) => Console.WriteLine("  ok   " + msg);

        Console.WriteLine($"A: {aPath}\nB: {bPath}\n\n[extra data]");
        string? xa = Nif.SmpXmlPath(a), xb = Nif.SmpXmlPath(b);
        if (xa == null || xb == null) D($"SMP extra data A={xa ?? "(none)"} B={xb ?? "(none)"}");
        else Ok($"both have '{Nif.SmpExtraDataName}' (A={xa}, B={xb})");

        Console.WriteLine("\n[nodes]");
        var na = Nif.Nodes(a).Where(n => n.Parent != null).ToDictionary(n => n.Name);
        var nb = Nif.Nodes(b).Where(n => n.Parent != null).ToDictionary(n => n.Name);
        string? ra = Nif.Nodes(a).First(n => n.Parent == null).Name, rb = Nif.Nodes(b).First(n => n.Parent == null).Name;
        foreach (var n in na.Keys.Except(nb.Keys)) D($"node only in A: {n}");
        foreach (var n in nb.Keys.Except(na.Keys)) D($"node only in B: {n}");
        int sameNodes = 0;
        foreach (var n in na.Keys.Intersect(nb.Keys))
        {
            string pa = na[n].Parent == ra ? "<root>" : na[n].Parent!, pb = nb[n].Parent == rb ? "<root>" : nb[n].Parent!;
            if (pa != pb) D($"node '{n}' parent A={pa} B={pb}");
            else if (!na[n].Local.IsNearlyEqualTo(nb[n].Local)) D($"node '{n}' transform A {Nif.Fmt(na[n].Local)} B {Nif.Fmt(nb[n].Local)}");
            else sameNodes++;
        }
        Ok($"{sameNodes} nodes match (name, parent, transform)");

        Console.WriteLine("\n[shapes]");
        var sa = Nif.ShapeNames(a); var sb = Nif.ShapeNames(b);
        if (!sa.SequenceEqual(sb)) D($"shape names A=[{string.Join(",", sa)}] B=[{string.Join(",", sb)}]");
        else Ok($"shape names [{string.Join(",", sa)}]");

        using var shA = a.GetShapes(); using var shB = b.GetShapes();
        for (int i = 0; i < Math.Min(shA.Count, shB.Count); i++)
        {
            using var s1 = shA[i]; using var s2 = shB[i];
            Console.WriteLine($"  shape #{i} A='{s1.name.get()}' B='{s2.name.get()}' ({s1.GetBlockName()} / {s2.GetBlockName()})");
            if (s1.GetNumVertices() != s2.GetNumVertices() || s1.GetNumTriangles() != s2.GetNumTriangles())
                D($"verts/tris A={s1.GetNumVertices()}/{s1.GetNumTriangles()} B={s2.GetNumVertices()}/{s2.GetNumTriangles()}");
            else Ok($"verts/tris {s1.GetNumVertices()}/{s1.GetNumTriangles()}");

            var ba = Nif.BoneNames(a, s1); var bb = Nif.BoneNames(b, s2);
            foreach (var x in ba.Except(bb)) D($"bone only in A: {x}");
            foreach (var x in bb.Except(ba)) D($"bone only in B: {x}");
            if (ba.ToHashSet().SetEquals(bb)) Ok($"bone set ({ba.Count}) equal{(ba.SequenceEqual(bb) ? "" : " (order differs)")}");

            int xfOk = 0;
            foreach (var bone in ba.Intersect(bb))
            {
                using var t1 = new MatTransform(); using var t2 = new MatTransform();
                a.GetShapeTransformSkinToBone(s1, (uint)ba.IndexOf(bone), t1);
                b.GetShapeTransformSkinToBone(s2, (uint)bb.IndexOf(bone), t2);
                if (!t1.IsNearlyEqualTo(t2)) D($"skin-to-bone '{bone}' A {Nif.Fmt(t1)} B {Nif.Fmt(t2)}");
                else xfOk++;
            }
            Ok($"{xfOk} skin-to-bone transforms match");

            CompareWeights(a, s1, ba, b, s2, bb, D, Ok);
            ComparePartitions(a, s1, ba, b, s2, bb, D, Ok);
        }

        Console.WriteLine("\n[xml]");
        string? fa = xa != null ? ResolveXml(aPath, xa) : null, fb = xb != null ? ResolveXml(bPath, xb) : null;
        if (fa == null || fb == null) D($"XML file A={fa ?? "(not found)"} B={fb ?? "(not found)"}");
        else CompareXml(fa, fb, D, Ok);

        Console.WriteLine($"\n{diffs} difference(s)");
        return diffs;
    }

    private static void CompareWeights(NifFile a, NiShape s1, List<string> ba, NifFile b, NiShape s2, List<string> bb,
        Action<string> D, Action<string> Ok)
    {
        var va = Nif.Verts(a, s1); var vb = Nif.Verts(b, s2);
        var wa = Nif.Weights(a, s1); var wb = Nif.Weights(b, s2);
        bool sameOrder = va.Length == vb.Length && va.Zip(vb).All(p => Vector3.Distance(p.First, p.Second) < 1e-3f);
        int[] map = new int[va.Length];
        if (sameOrder) for (int i = 0; i < map.Length; i++) map[i] = i;
        else
        {
            Console.WriteLine("       (vertex order differs; matching by nearest position)");
            Parallel.For(0, va.Length, i =>
            {
                int best = 0; float bd = float.MaxValue;
                for (int j = 0; j < vb.Length; j++) { float d = Vector3.DistanceSquared(va[i], vb[j]); if (d < bd) { bd = d; best = j; } }
                map[i] = best;
            });
        }
        int differing = 0; float maxDiff = 0;
        for (int i = 0; i < va.Length; i++)
        {
            var d1 = wa[i].ToDictionary(x => ba[x.Bone], x => x.W);
            var d2 = wb[map[i]].ToDictionary(x => bb[x.Bone], x => x.W);
            float m = d1.Keys.Union(d2.Keys).Max(k => Math.Abs(d1.GetValueOrDefault(k) - d2.GetValueOrDefault(k)));
            maxDiff = Math.Max(maxDiff, m);
            if (m > 0.02f && ++differing <= 5)
                Console.WriteLine($"       v{i}: A[{string.Join(" ", d1.Select(k => $"{k.Key}={k.Value:0.###}"))}] " +
                                  $"B[{string.Join(" ", d2.Select(k => $"{k.Key}={k.Value:0.###}"))}]");
        }
        static (double Frac, double Mean) Phys(List<(int Bone, float W)>[] w, List<string> names)
        {
            var pw = w.Select(v => v.Where(x => !names[x.Bone].StartsWith("NPC ")).Sum(x => x.W)).ToArray();
            return (pw.Count(x => x > 0.05) / (double)pw.Length, pw.Average());
        }
        var (fa, ma) = Phys(wa, ba); var (fb, mb) = Phys(wb, bb);
        Console.WriteLine($"       physics-weighted vertices: A {fa:P0} (mean physics weight {ma:0.00})  B {fb:P0} (mean {mb:0.00})");
        if (differing > 0) D($"{differing}/{va.Length} vertices have a bone weight differing by > 0.02 (max {maxDiff:0.###})");
        else Ok($"per-vertex weights match (max abs diff {maxDiff:0.####})");
    }

    /// <summary>
    /// What the game actually skins with: NiSkinPartition blocks (per-partition bone lists, bone indices and
    /// weights) and the SSE global vertex buffer (BSVertexData weights / bone indices into the skin bone list).
    /// </summary>
    private static (int Parts, string Summary, Dictionary<string, float>[] Block, Dictionary<string, float>[] Global)
        Partitions(NifFile nif, NiShape shape, List<string> bones)
    {
        int nv = shape.GetNumVertices();
        var block = Enumerable.Range(0, nv).Select(_ => new Dictionary<string, float>()).ToArray();
        var global = Enumerable.Range(0, nv).Select(_ => new Dictionary<string, float>()).ToArray();
        using var skinRef = shape.SkinInstanceRef();
        using var skin = Nif.Block<NiSkinInstance>(nif, skinRef.index);
        if (skin == null) return (0, "no skin", block, global);
        using var pr = skin.skinPartitionRef;
        using var part = Nif.Block<NiSkinPartition>(nif, pr.index);
        if (part == null) return (0, "no partition", block, global);

        using var parts = part.partitions;
        var summary = new List<string>();
        foreach (var p in parts)
            using (p)
            {
                using var pb = p.bones; using var vm = p.vertexMap; using var bi = p.boneIndices; using var vw = p.vertexWeights;
                var pbones = pb.Select(x => x < bones.Count ? bones[x] : $"#{x}").ToList();
                summary.Add($"{p.numVertices}v/{p.numTriangles}t/{p.numBones}b");
                for (int k = 0; k < vm.Count && k < bi.Count && k < vw.Count; k++)
                {
                    using var ix = bi[k]; using var w = vw[k];
                    int gv = vm[k];
                    if (gv >= nv) continue;
                    foreach (var (i, wt) in new[] { (ix.i1, w.w1), (ix.i2, w.w2), (ix.i3, w.w3), (ix.i4, w.w4) })
                        if (wt > 0 && i < pbones.Count) block[gv][pbones[i]] = block[gv].GetValueOrDefault(pbones[i]) + wt;
                }
            }

        using var vd = part.vertData;
        for (int v = 0; v < vd.Count && v < nv; v++)
            using (var d = vd[v])
            {
                using var ws = d.weights; using var wb = d.weightBones;
                for (int k = 0; k < 4; k++)
                {
                    float wt = ws[k]; int i = wb[k];
                    if (wt > 0 && i < bones.Count) global[v][bones[i]] = global[v].GetValueOrDefault(bones[i]) + wt;
                }
            }
        return ((int)part.numPartitions, string.Join(", ", summary), block, global);
    }

    private static void ComparePartitions(NifFile a, NiShape s1, List<string> ba, NifFile b, NiShape s2, List<string> bb,
        Action<string> D, Action<string> Ok)
    {
        var pa = Partitions(a, s1, ba); var pb = Partitions(b, s2, bb);
        if (pa.Parts != pb.Parts) D($"skin partitions A={pa.Parts} [{pa.Summary}] B={pb.Parts} [{pb.Summary}]");
        else Ok($"{pa.Parts} skin partition(s): A [{pa.Summary}] B [{pb.Summary}]");
        foreach (var (label, wa, wb) in new[] { ("partition-block", pa.Block, pb.Block), ("SSE vertex-buffer", pa.Global, pb.Global) })
        {
            if (wa.Length != wb.Length) continue;
            int differing = 0; float max = 0;
            for (int i = 0; i < wa.Length; i++)
            {
                var keys = wa[i].Keys.Union(wb[i].Keys).ToList();
                float m = keys.Count == 0 ? 0 : keys.Max(k => Math.Abs(wa[i].GetValueOrDefault(k) - wb[i].GetValueOrDefault(k)));
                max = Math.Max(max, m);
                if (m > 0.02f) differing++;
            }
            if (differing > 0) D($"{label} weights: {differing}/{wa.Length} vertices differ by > 0.02 (max {max:0.###})");
            else Ok($"{label} weights match (max abs diff {max:0.####})");
        }
    }

    /// <summary>
    /// Skins every vertex at rest pose the way the game does and measures how far it lands from where the mesh
    /// was authored. Bones under NPC Head that the NIF adds (physics bones) are placed by the NIF's own node
    /// transforms relative to the head, which is what the game uses; skeleton bones contribute exactly their
    /// bind position. A non-zero result means the skinned hair is displaced from the original.
    /// </summary>
    public static (double Max, double Mean) RestPose(string nifPath)
    {
        using var nif = Nif.Load(nifPath);
        var nodes = Nif.Nodes(nif).ToDictionary(n => n.Name);
        var global = new Dictionary<string, MatTransform>();
        MatTransform G(string name)
        {
            if (global.TryGetValue(name, out var g)) return g;
            var n = nodes[name];
            g = n.Parent == null || !nodes.ContainsKey(n.Parent) ? new MatTransform().ComposeTransforms(n.Local) : G(n.Parent).ComposeTransforms(n.Local);
            return global[name] = g;
        }
        bool UnderHead(string name)
        {
            for (var p = nodes.GetValueOrDefault(name)?.Parent; p != null; p = nodes.GetValueOrDefault(p)?.Parent)
                if (p == Nif.HeadBone) return true;
            return false;
        }

        double max = 0, sum = 0; long count = 0;
        using var shapes = nif.GetShapes();
        foreach (var s in shapes)
            using (s)
            {
                if (!s.IsSkinned()) continue;
                var bones = Nif.BoneNames(nif, s);
                if (!bones.Contains(Nif.HeadBone) || !nodes.ContainsKey(Nif.HeadBone)) continue;
                using var h = Nif.HeadXf(nif, s);
                using var headInv = G(Nif.HeadBone).InverseTransform();
                var m = new MatTransform?[bones.Count];
                for (int b = 0; b < bones.Count; b++)
                {
                    if (!nodes.ContainsKey(bones[b]) || !UnderHead(bones[b])) continue;
                    using var stb = new MatTransform();
                    nif.GetShapeTransformSkinToBone(s, (uint)b, stb);
                    using var rel = headInv.ComposeTransforms(G(bones[b]));
                    m[b] = rel.ComposeTransforms(stb); // skin -> head space through this bone
                }
                var verts = Nif.Verts(nif, s);
                var w = Nif.Weights(nif, s);
                for (int i = 0; i < verts.Length; i++)
                {
                    var target = Nif.Apply(h, verts[i]);
                    var posed = Vector3.Zero;
                    foreach (var (b, wt) in w[i]) posed += wt * (m[b] is { } mb ? Nif.Apply(mb, verts[i]) : target);
                    double d = Vector3.Distance(posed, target);
                    max = Math.Max(max, d); sum += d; count++;
                }
                foreach (var x in m) x?.Dispose();
            }
        foreach (var g in global.Values) g.Dispose();
        return (max, count == 0 ? 0 : sum / count);
    }

    /// <summary>Validates an SMP XML against FSMP's hdtSMP64.xsd (elements are moved into its target namespace).</summary>
    public static List<string> ValidateXsd(string xmlPath, string xsdPath)
    {
        var errors = new List<string>();
        var schemas = new System.Xml.Schema.XmlSchemaSet();
        using (var r = System.Xml.XmlReader.Create(xsdPath)) schemas.Add(null, r);
        var doc = XDocument.Load(xmlPath, LoadOptions.SetLineInfo);
        string ns = schemas.Schemas().Cast<System.Xml.Schema.XmlSchema>().First().TargetNamespace ?? "";
        XNamespace x = ns;
        foreach (var e in doc.Descendants()) e.Name = x + e.Name.LocalName;
        doc.Validate(schemas, (_, ev) =>
        {
            int line = (ev.Exception?.LineNumber) ?? 0;
            errors.Add($"{ev.Severity} line {line}: {ev.Message}");
        });
        return errors;
    }

    /// <summary>XML refs are Data-relative: find the mod root as the parent of the NIF's 'meshes' ancestor.</summary>
    public static string? ResolveXml(string nifPath, string xmlRef)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(nifPath))!);
        while (dir != null && !dir.Name.Equals("meshes", StringComparison.OrdinalIgnoreCase)) dir = dir.Parent;
        return dir?.Parent == null ? null : SmpXmlResolver.InMod(dir.Parent.FullName, xmlRef);
    }

    private static void CompareXml(string fa, string fb, Action<string> D, Action<string> Ok)
    {
        static List<(string Key, string Body)> Items(string f) =>
            XDocument.Load(f).Root!.Elements()
                .Select(e => ($"{e.Name.LocalName}:{(string?)e.Attribute("name") ?? (string?)e.Attribute("bodyA") ?? ""}",
                              Canon(e)))
                .ToList();
        static string Canon(XElement e) => new XElement(e).ToString(SaveOptions.DisableFormatting).Replace(" ", "");

        var ia = Items(fa); var ib = Items(fb);
        var ka = ia.Select(x => x.Key).ToList(); var kb = ib.Select(x => x.Key).ToList();
        foreach (var k in ka.Except(kb)) D($"xml element only in A: {k}");
        foreach (var k in kb.Except(ka)) D($"xml element only in B: {k}");
        int same = 0;
        foreach (var k in ka.Intersect(kb))
        {
            var ea = ia.First(x => x.Key == k).Body; var eb = ib.First(x => x.Key == k).Body;
            if (ea != eb) D($"xml element differs: {k}"); else same++;
        }
        Ok($"{same} xml elements identical{(ka.Intersect(kb).SequenceEqual(kb.Intersect(ka)) ? "" : " (order differs)")}");
    }
}
