using System.Reflection;
using System.Runtime.InteropServices;
using nifly;

namespace SmpHairTool;

/// <summary>Helpers over the SWIG-generated nifly API.</summary>
internal static class Nif
{
    public const string SmpExtraDataName = "HDT Skinned Mesh Physics Object";
    public const string HeadBone = "NPC Head [Head]";

    /// <summary>
    /// Load(string) marshals the path as a narrow (ANSI) string, so non-ASCII paths go through the
    /// in-memory byte constructor instead.
    /// </summary>
    public static NifFile Load(string path)
    {
        if (path.All(c => c < 128))
        {
            var nif = new NifFile();
            if (nif.Load(path) == 0) return nif;
            nif.Dispose();
        }
        using var bytes = new vectoruchar(File.ReadAllBytes(path));
        return new NifFile(bytes);
    }

    /// <summary>Saves via a temp ASCII path when needed (Save(string) has the same narrow-string issue).</summary>
    public static void Save(NifFile nif, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (path.All(c => c < 128))
        {
            int rc = nif.Save(path);
            if (rc != 0) throw new IOException($"nifly Save failed ({rc}) for {path}");
            return;
        }
        string tmp = Path.Combine(Path.GetTempPath(), $"smp-hair-{Guid.NewGuid():N}.nif");
        int r = nif.Save(tmp);
        if (r != 0) throw new IOException($"nifly Save failed ({r}) for {path}");
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>
    /// NiHeader.GetBlockById returns a base NiObject proxy with no C# downcast. nifly's block types use
    /// single inheritance from NiObject, so the native pointer is valid for the derived proxy; we rewrap it
    /// through SWIG's non-public (IntPtr, bool) constructor without taking ownership.
    /// </summary>
    public static T? Block<T>(NifFile nif, uint id) where T : NiObject
    {
        if (id == uint.MaxValue) return null;
        using var hdr = nif.GetHeader();
        if (id >= hdr.GetNumBlocks()) return null;
        string want = typeof(T).Name;
        string actual = hdr.GetBlockTypeStringById(id);
        var obj = hdr.GetBlockById(id);
        if (obj == null) return null;
        if (!IsA(actual, want)) { obj.Dispose(); return null; }
        var ptr = CPtr(obj);
        obj.Dispose();
        return (T)Activator.CreateInstance(typeof(T), BindingFlags.Instance | BindingFlags.NonPublic, null, [ptr, false], null)!;
    }

    private static readonly Dictionary<string, string[]> KnownSubtypes = new()
    {
        ["NiSkinInstance"] = ["NiSkinInstance", "BSDismemberSkinInstance"],
        ["BSDismemberSkinInstance"] = ["BSDismemberSkinInstance"],
        ["NiSkinData"] = ["NiSkinData"],
        ["NiSkinPartition"] = ["NiSkinPartition"],
        ["NiNode"] = ["NiNode", "BSFadeNode", "BSLeafAnimNode", "BSTreeNode", "BSMultiBoundNode", "BSOrderedNode", "BSValueNode", "NiBillboardNode", "NiSwitchNode", "NiLODNode", "BSMasterParticleSystem", "BSRangeNode", "BSDamageStage", "BSBlastNode", "BSDebrisNode", "NiBone", "NiSortAdjustNode"],
        ["BSTriShape"] = ["BSTriShape", "BSDynamicTriShape", "BSSubIndexTriShape", "BSMeshLODTriShape", "BSLODTriShape"],
        ["BSDynamicTriShape"] = ["BSDynamicTriShape"],
        ["NiStringExtraData"] = ["NiStringExtraData"],
    };

    private static bool IsA(string actual, string want) =>
        KnownSubtypes.TryGetValue(want, out var ok) ? ok.Contains(actual) : actual == want;

    private static IntPtr CPtr(object swigObj)
    {
        var f = swigObj.GetType().GetField("swigCPtr", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException("swigCPtr");
        return ((HandleRef)f.GetValue(swigObj)!).Handle;
    }

    public static string? SmpXmlPath(NifFile nif)
    {
        using var root = nif.GetRootNode();
        if (root == null) return null;
        // The bool must be true: with false (and the no-arg overload) nifly returns nothing, even when the
        // root's extraDataRefs point at a NiStringExtraData.
        using var extras = nif.StringExtraDataChildren(root, true);
        foreach (var sed in extras)
            using (sed)
                if (sed.name.get().Equals(SmpExtraDataName, StringComparison.OrdinalIgnoreCase))
                    return sed.stringData.get();
        return null;
    }

    public static List<string> ShapeNames(NifFile nif)
    {
        using var names = nif.GetShapeNames();
        return names.ToList();
    }

    public static List<string> BoneNames(NifFile nif, NiShape shape)
    {
        using var v = new vectorstring();
        nif.GetShapeBoneList(shape, v);
        return v.ToList();
    }

    public static List<int> BoneIds(NifFile nif, NiShape shape)
    {
        using var v = new vectorint();
        nif.GetShapeBoneIDList(shape, v);
        return v.ToList();
    }

    /// <summary>Per-vertex (boneIndex, weight) lists, read from the shape's NiSkinData.</summary>
    public static List<(int Bone, float W)>[] Weights(NifFile nif, NiShape shape)
    {
        int n = shape.GetNumVertices();
        var result = new List<(int, float)>[n];
        for (int i = 0; i < n; i++) result[i] = [];
        using var skinRef = shape.SkinInstanceRef();
        using var skin = Block<NiSkinInstance>(nif, skinRef.index);
        if (skin == null) return result;
        using var dataRef = skin.dataRef;
        using var data = Block<NiSkinData>(nif, dataRef.index);
        if (data == null) return result;
        using var bones = data.bones;
        for (int b = 0; b < bones.Count; b++)
        {
            using var bd = bones[b];
            using var vw = bd.vertexWeights;
            foreach (var sw in vw)
                using (sw)
                    if (sw.index < n && sw.weight > 0) result[sw.index].Add((b, sw.weight));
        }
        return result;
    }

    public static System.Numerics.Vector3[] Verts(NifFile nif, NiShape shape)
    {
        using var v = nif.GetVertsForShape(shape);
        var r = new System.Numerics.Vector3[v.Count];
        for (int i = 0; i < r.Length; i++)
            using (var p = v[i]) r[i] = new(p.x, p.y, p.z);
        return r;
    }

    /// <summary>The shape's skin-to-bone transform for a named bone, or null if the shape does not use it.</summary>
    public static MatTransform? SkinToBone(NifFile nif, NiShape shape, string bone)
    {
        int idx = BoneNames(nif, shape).IndexOf(bone);
        if (idx < 0) return null;
        var xf = new MatTransform();
        nif.GetShapeTransformSkinToBone(shape, (uint)idx, xf);
        return xf;
    }

    /// <summary>Skin space to NPC Head bone space (identity when the shape has no head bone).</summary>
    public static MatTransform HeadXf(NifFile nif, NiShape shape) => SkinToBone(nif, shape, HeadBone) ?? new MatTransform();

    public static System.Numerics.Vector3[] HeadSpaceVerts(NifFile nif, NiShape shape)
    {
        using var h = HeadXf(nif, shape);
        return Verts(nif, shape).Select(v => Apply(h, v)).ToArray();
    }

    public static System.Numerics.Vector3 Apply(MatTransform xf, System.Numerics.Vector3 v)
    {
        using var p = new Vector3(v.X, v.Y, v.Z);
        using var q = xf.ApplyTransform(p);
        return new(q.x, q.y, q.z);
    }

    public sealed record NodeInfo(string Name, uint Id, string? Parent, MatTransform Local);

    /// <summary>All NiNodes with their parent names, in block order.</summary>
    public static List<NodeInfo> Nodes(NifFile nif)
    {
        var list = new List<NodeInfo>();
        using var nodes = nif.GetNodes();
        foreach (var node in nodes)
        {
            using (node)
            {
                using var parent = nif.GetParentNode(node);
                list.Add(new NodeInfo(node.name.get(), nif.GetBlockID(node), parent?.name.get(),
                    node.transform));
            }
        }
        return list;
    }

    public static string Fmt(MatTransform t)
    {
        using var tr = t.translation;
        return $"t=({tr.x:0.###},{tr.y:0.###},{tr.z:0.###}) s={t.scale:0.###}";
    }

    /// <summary>Prints nodes, shapes, bones and extra data for debugging.</summary>
    public static void Dump(string path)
    {
        using var nif = Load(path);
        using var hdr = nif.GetHeader();
        Console.WriteLine($"{path}\nvalid={nif.IsValid()} blocks={hdr.GetNumBlocks()}");
        for (uint i = 0; i < hdr.GetNumBlocks(); i++)
            Console.WriteLine($"  [{i}] {hdr.GetBlockTypeStringById(i)}");
        Console.WriteLine($"SMP xml: {SmpXmlPath(nif) ?? "(none)"}");
        Console.WriteLine("Nodes:");
        foreach (var n in Nodes(nif))
            Console.WriteLine($"  [{n.Id}] '{n.Name}' parent='{n.Parent}' {Fmt(n.Local)}");
        using var shapes = nif.GetShapes();
        foreach (var s in shapes)
        {
            using (s)
            {
                Console.WriteLine($"Shape '{s.name.get()}' [{nif.GetBlockID(s)}] {s.GetBlockName()} verts={s.GetNumVertices()} tris={s.GetNumTriangles()} skinned={s.IsSkinned()}");
                var bones = BoneNames(nif, s);
                var ids = BoneIds(nif, s);
                var w = Weights(nif, s);
                for (int b = 0; b < bones.Count; b++)
                {
                    int cnt = w.Count(v => v.Any(x => x.Bone == b));
                    using var xf = new MatTransform();
                    nif.GetShapeTransformSkinToBone(s, (uint)b, xf);
                    Console.WriteLine($"   bone[{b}] '{bones[b]}' block={ids[b]} verts={cnt} skinToBone {Fmt(xf)}");
                }
                Console.WriteLine($"   unweighted verts: {w.Count(v => v.Count == 0)}  max influences: {w.Max(v => v.Count)}");
            }
        }
    }
}
