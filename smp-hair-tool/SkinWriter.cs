using nifly;
using Vector3 = System.Numerics.Vector3;

namespace SmpHairTool;

/// <summary>Rewrites a skinned shape's bone list, skin-to-bone transforms, bounds and weights.</summary>
internal static class SkinWriter
{
    /// <summary>
    /// Sets the shape's bones to <paramref name="bones"/> (existing bones must come first, in their original order)
    /// and writes the weights to NiSkinData and the vertex buffer, then rebuilds the skin partitions.
    /// </summary>
    /// <param name="newSkinToBone">Skin-to-bone transform for bones the shape did not have before.</param>
    /// <param name="perVert">Per vertex: (index into <paramref name="bones"/>, weight), at most 4, summing to 1.</param>
    public static void Apply(NifFile nif, NiShape shape, List<string> bones,
        Func<string, MatTransform> newSkinToBone, (int Bone, float W)[][] perVert)
    {
        string shapeName = shape.name.get();
        var verts = Nif.Verts(nif, shape);
        int nv = verts.Length;
        var oldBones = Nif.BoneNames(nif, shape);
        for (int i = 0; i < oldBones.Count; i++)
            if (i >= bones.Count || bones[i] != oldBones[i])
                throw new InvalidOperationException("existing bones must keep their order");

        var xfs = new MatTransform[bones.Count];
        for (int b = 0; b < bones.Count; b++)
        {
            if (b < oldBones.Count)
            {
                xfs[b] = new MatTransform();
                nif.GetShapeTransformSkinToBone(shape, (uint)b, xfs[b]);
            }
            else xfs[b] = newSkinToBone(bones[b]);
        }

        var ids = new List<int>();
        foreach (var b in bones)
        {
            using var node = nif.FindBlockByNameNiNode(b) ?? throw new InvalidOperationException($"bone node '{b}' missing");
            ids.Add((int)nif.GetBlockID(node));
        }
        using (var idv = new vectorint(ids)) nif.SetShapeBoneIDList(shape, idv);

        using var skinRef = shape.SkinInstanceRef();
        using var skin = Nif.Block<NiSkinInstance>(nif, skinRef.index) ?? throw new InvalidOperationException("no skin instance");
        using var dataRef = skin.dataRef;
        using var data = Nif.Block<NiSkinData>(nif, dataRef.index) ?? throw new InvalidOperationException("no NiSkinData");
        using var boneData = data.bones;
        while (boneData.Count < bones.Count) using (var bd = new NiSkinData.BoneData()) boneData.Add(bd);
        data.numBones = (uint)bones.Count;
        data.hasVertWeights = 1;

        var byBone = new List<(int V, float W)>[bones.Count];
        for (int b = 0; b < bones.Count; b++) byBone[b] = [];
        for (int i = 0; i < nv; i++) foreach (var (b, w) in perVert[i]) byBone[b].Add((i, w));

        for (int b = 0; b < bones.Count; b++)
        {
            nif.SetShapeTransformSkinToBone(shape, (uint)b, xfs[b]);
            using var bd = boneData[b];
            using var list = bd.vertexWeights;
            list.Clear();
            foreach (var (v, w) in byBone[b]) using (var sw = new SkinWeight((ushort)v, w)) list.Add(sw);
            bd.numVertices = (ushort)list.Count;
            SetBounds(nif, shapeName, (uint)b, byBone[b].Select(x => Nif.Apply(xfs[b], verts[x.V])).ToList());
        }

        for (int i = 0; i < nv; i++)
        {
            using var bi = new vectoruchar(perVert[i].Select(x => (byte)x.Bone));
            using var bw = new vectorfloat(perVert[i].Select(x => x.W));
            nif.SetShapeVertWeights(shapeName, (ushort)i, bi, bw);
        }

        nif.UpdateSkinPartitions(shape);
        foreach (var x in xfs) x.Dispose();
    }

    /// <summary>Bounding sphere of the bone's weighted vertices in bone space (box centre, max radius).</summary>
    private static void SetBounds(NifFile nif, string shapeName, uint bone, List<Vector3> pts)
    {
        using var bs = new BoundingSphere();
        if (pts.Count > 0)
        {
            var c = (pts.Aggregate(Vector3.Min) + pts.Aggregate(Vector3.Max)) / 2;
            using var center = new nifly.Vector3(c.X, c.Y, c.Z);
            bs.center = center;
            bs.radius = pts.Max(p => Vector3.Distance(p, c));
        }
        nif.SetShapeBoneBounds(shapeName, bone, bs);
    }
}
