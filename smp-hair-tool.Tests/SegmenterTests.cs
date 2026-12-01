using System.Numerics;
using Xunit;

namespace SmpHairTool.Tests;

public class SegmenterTests
{
    private static readonly Vector3 X = Vector3.UnitX, Y = Vector3.UnitY;

    private static (Segmentation Seg, RigProposal Rig, Vector3[] V) Run(SyntheticHair h)
    {
        var (v, t) = h.Build();
        var seg = Segmenter.Run(v, t, null);
        return (seg, RigPlanner.Plan(seg, v, "T"), v);
    }

    private static HairPiece PieceAt(Segmentation seg, Range r) => seg.Pieces[seg.PieceOf[r.Start.Value]];

    [Fact]
    public void StraightStrandFromScalp_IsOneRootedStrandWithBonesInside()
    {
        var h = new SyntheticHair();
        var r = h.Ribbon(SyntheticHair.Line(new(0, -8, 6), new(0, -10, -30)), 3f, X);
        var (seg, rig, v) = Run(h);

        var p = PieceAt(seg, r);
        Assert.Equal(PieceKind.Rooted, p.Kind);
        Assert.Equal(PieceShape.Strand, p.Shape);
        var line = Assert.Single(rig.Lines, l => l.MergedInto == null);
        Assert.InRange(line.Bones.Length, RigPlanner.MinBones, RigPlanner.MaxBones);
        foreach (var j in line.Joints)
            Assert.True(p.Verts.Min(i => Vector3.Distance(v[i], j)) <= 1f, $"joint {j} is outside the strand");
    }

    [Fact]
    public void CurlWithFreeTip_IsCurlNotFold()
    {
        var h = new SyntheticHair();
        var r = h.Ribbon([new(0, -8, 6), new(0, -9, -12), new(0, -12, -14.5f), new(0, -14.5f, -12), new(0, -14.5f, -6)], 2f, X);
        var (seg, rig, _) = Run(h);

        var p = PieceAt(seg, r);
        Assert.Equal(PieceShape.Curl, p.Shape);
        Assert.All(p.Cards.Select(c => seg.Cards[c]), c => Assert.Equal("", c.Half));
        // Arc length runs from the single root along the curve: the tip has the largest s.
        int tip = p.Verts.MaxBy(i => seg.S[i]);
        Assert.True(seg.S[tip] > 25f, $"s at the tip {seg.S[tip]}");
    }

    [Fact]
    public void CurlWhoseTipRestsOnOtherHairPartWayUp_IsCurlNotFold()
    {
        var h = new SyntheticHair();
        var curl = h.Ribbon([new(0, -8, 6), new(0, -9, -12), new(0, -12, -14.5f), new(0, -14.5f, -12), new(0, -14.5f, -6)], 2f, X);
        // A neighbouring strand right next to the curl's tip, so the tip counts as attached.
        h.Ribbon(SyntheticHair.Line(new(0, -15.2f, 6), new(0, -15.2f, -20)), 3f, X);
        var (seg, _, _) = Run(h);

        var p = PieceAt(seg, curl);
        Assert.True(p.EndB!.Attach <= Segmenter.FoldAttach, $"tip attach {p.EndB.Attach}");
        Assert.Equal(PieceShape.Curl, p.Shape);
        Assert.Contains("part-way up", p.Reason);
    }

    [Fact]
    public void UStripHangingFromTwoAttachments_IsFoldCutIntoTwoHalves()
    {
        var h = new SyntheticHair();
        // Sheet the strip hangs from, behind it.
        h.Ribbon(SyntheticHair.Line(new(0, -10.8f, 6), new(0, -10.8f, -8)), 10f, X, across: 11);
        var u = h.Ribbon(SyntheticHair.U(new(-1.5f, -10, -4), new(1.5f, -10, -4), -24), 1f, Y, across: 2);
        var (seg, rig, _) = Run(h);

        var p = PieceAt(seg, u);
        Assert.Equal(PieceKind.Floating, p.Kind);
        Assert.Equal(PieceShape.Fold, p.Shape);
        var halves = p.Cards.Select(c => seg.Cards[c].Half).Distinct().OrderBy(x => x).ToArray();
        Assert.Equal(["A", "B"], halves);
        // Each half is measured from its own top end (a corner vertex of the 1-unit-wide strip): both ends start near s = 0.
        var ends = p.Verts.Where(i => h.Verts[i].Z > -4.5f).ToArray();
        Assert.All(ends, i => Assert.True(seg.S[i] < 2f, $"end vertex s {seg.S[i]}"));
        // The halves blend at the cut instead of tearing.
        Assert.Equal(0, rig.PieceCoherence[p.Id].TornEdges);
    }

    [Fact]
    public void WideCard_IsTracedAsThreeLines()
    {
        var h = new SyntheticHair();
        var r = h.Ribbon(SyntheticHair.Line(new(0, -9, 6), new(0, -11, -25)), 12f, X, across: 9);
        var (seg, rig, _) = Run(h);

        var p = PieceAt(seg, r);
        var card = seg.Cards[Assert.Single(p.Cards)];
        Assert.True(card.Wide);
        Assert.Equal(3, card.Lines.Count);
        Assert.Equal(3, rig.Lines.Count(l => l.Card == card.Id));
        Assert.Equal(0, rig.PieceCoherence[p.Id].TornEdges);
    }

    [Fact]
    public void ThinWisp_FollowsTheNearestLine()
    {
        var h = new SyntheticHair();
        var strand = h.Ribbon(SyntheticHair.Line(new(0, -9, 6), new(0, -9, -25)), 3f, X);
        var wisp = h.Ribbon(SyntheticHair.Line(new(2.2f, -9, -5), new(2.6f, -9, -15)), 0.8f, X, across: 2);
        var (seg, rig, _) = Run(h);

        var wc = seg.Cards[Assert.Single(PieceAt(seg, wisp).Cards)];
        Assert.True(wc.Wisp);
        int strandCard = Assert.Single(PieceAt(seg, strand).Cards);
        var follows = rig.WispFollows[wc.Id];
        Assert.NotNull(follows);
        Assert.Equal(strandCard, rig.Lines[follows!.Value].Card);
        // No bones of its own, and every wisp vertex is weighted to that line's bones.
        Assert.DoesNotContain(rig.Lines, l => l.Card == wc.Id);
        var bones = rig.Lines[follows.Value].Bones.ToHashSet();
        Assert.All(wc.Verts, i => Assert.All(rig.Weights[i], w => Assert.True(bones.Contains(w.Bone) || w.Bone == RigPlanner.Head)));
    }

    [Fact]
    public void NearbyParallelStrandsShareABundle_DistantOnesDoNot()
    {
        var h = new SyntheticHair();
        var a = h.Ribbon(SyntheticHair.Line(new(0, -9, 6), new(0, -10, -25)), 2f, X);
        var b = h.Ribbon(SyntheticHair.Line(new(2.5f, -9, 6), new(2.5f, -10, -25)), 2f, X);
        var c = h.Ribbon(SyntheticHair.Line(new(30, -9, 6), new(30, -10, -25)), 2f, X);
        var (seg, rig, _) = Run(h);

        int Bundle(Range r) => rig.Lines.Single(l => l.Piece == PieceAt(seg, r).Id).Bundle;
        Assert.Equal(Bundle(a), Bundle(b));
        Assert.NotEqual(Bundle(a), Bundle(c));
    }

    [Fact]
    public void CurlWeights_RunDownTheChainInOrder()
    {
        var h = new SyntheticHair();
        var r = h.Ribbon([new(0, -8, 6), new(0, -9, -12), new(0, -12, -14.5f), new(0, -14.5f, -12), new(0, -14.5f, -6)], 2f, X);
        var (seg, rig, _) = Run(h);

        var p = PieceAt(seg, r);
        var line = rig.Lines.Single(l => l.Piece == p.Id && l.MergedInto == null);
        float Index(int v) => rig.Weights[v].Sum(w => w.W * Math.Max(0, Array.IndexOf(line.Bones, w.Bone)));
        var ordered = p.Verts.OrderBy(i => seg.S[i]).Select(Index).ToArray();
        // The weighted bone index never runs backwards along the curve by more than smoothing noise.
        for (int i = 1; i < ordered.Length; i++) Assert.True(ordered[i] >= ordered[i - 1] - 0.15f, $"bone index drops at {i}: {ordered[i - 1]} -> {ordered[i]}");
        Assert.Equal(0, rig.PieceCoherence[p.Id].TornEdges);
    }

    [Fact]
    public void StressTest_StraightStrandPasses_AndReportsEveryPose()
    {
        var h = new SyntheticHair();
        h.Ribbon(SyntheticHair.Line(new(0, -8, 6), new(0, -10, -30)), 3f, X);
        var (seg, rig, v) = Run(h);

        var rep = StressTest.Run(seg, rig, v, rig.Weights, Matrix4x4.Identity, null);
        Assert.Equal("PASS", rep.Status);
        Assert.Empty(rep.Failures);
        Assert.Equal(18, rep.Poses.Count);
        Assert.True(rep.MaxStretchModerate < StressTest.StretchFail);
    }

    [Fact]
    public void LocalFallback_TightensOnlyTheFailingLink()
    {
        var h = new SyntheticHair();
        h.Ribbon(SyntheticHair.Line(new(0, -8, 6), new(0, -10, -30)), 3f, X);
        var (v, t) = h.Build();
        var seg = Segmenter.Run(v, t, null);
        var normal = RigPlanner.Plan(seg, v, "T");
        var fb = new Fallback();
        fb.Joint[(0, 2)] = 0.5f;
        var stiff = RigPlanner.Plan(seg, v, "T", fb);

        var chain = stiff.Chains()[0];
        Assert.Equal(1f, normal.Chains()[0].Scale(2));
        Assert.Equal(0.5f, chain.Scale(2));
        Assert.All(Enumerable.Range(0, chain.Bones.Length).Where(j => j != 2), j => Assert.Equal(1f, chain.Scale(j)));
        var a = StressTest.Run(seg, normal, v, normal.Weights, Matrix4x4.Identity, null);
        var b = StressTest.Run(seg, stiff, v, stiff.Weights, Matrix4x4.Identity, null);
        Assert.True(b.TipTravel <= a.TipTravel + 1e-4f);
        Assert.True(b.TipTravel > 0, "a tightened link must not make the strand rigid");
    }

    [Fact]
    public void Ponytail_GetsItsOwnRopeChain_WithNoHeadWeightBelowTheTie()
    {
        var h = new SyntheticHair();
        // A short wide sheet at the back of the head, and a thin ponytail from a tie point down 30 units.
        h.Ribbon(SyntheticHair.Line(new(0, -8, 6), new(0, -9, -3)), 10f, X, across: 9);
        var tail = h.Ribbon(SyntheticHair.Line(new(0, -9, -2), new(0, -10, -32)), 2.5f, X);
        h.Ribbon(SyntheticHair.Line(new(0, -9.6f, -2), new(0, -10.6f, -32)), 2.5f, X);
        var (v, t) = h.Build();
        var seg = Segmenter.Run(v, t, null);
        var rig = RegionRigger.Plan(seg, v, "T");

        var rope = Assert.Single(rig.Lines, l => l.Bones.Any(b => b.Contains("Rope")));
        Assert.Equal(RegionRigger.RopeBones, rope.Bones.Length);
        Assert.InRange(rope.S0, 2f, 10f);
        Assert.True(rope.S0 + rope.Length >= 30f, $"rope reaches {rope.S0 + rope.Length}");
        var depth = RegionRigger.Depth(seg, v);
        for (int i = tail.Start.Value; i < tail.End.Value; i++)
            if (depth[i] >= rope.S0 + RigPlanner.Blend)
                Assert.DoesNotContain(rig.Weights[i], w => w.Bone == RigPlanner.Head);
    }

    [Fact]
    public void WideSheet_IsNotARope()
    {
        var h = new SyntheticHair();
        h.Ribbon(SyntheticHair.Line(new(0, -8, 6), new(0, -10, -32)), 14f, X, across: 11);
        var (v, t) = h.Build();
        var seg = Segmenter.Run(v, t, null);
        var all = Enumerable.Range(0, v.Length).ToArray();
        Assert.Null(RegionRigger.RopeStart(all, v, RegionRigger.Depth(seg, v)));
        var rig = RegionRigger.Plan(seg, v, "T");
        Assert.DoesNotContain(rig.Lines, l => l.Bones.Any(b => b.Contains("Rope")));
        // Region rig: below the scalp blend nothing stays on the head.
        var depth = RegionRigger.Depth(seg, v);
        Assert.All(all.Where(i => depth[i] > 5), i => Assert.DoesNotContain(rig.Weights[i], w => w.Bone == RigPlanner.Head));
    }

    [Fact]
    public void HighPonytailWithBraid_RopeStartsAtTheTie_AndCoversTheMassAndTheBraid()
    {
        var h = new SyntheticHair();
        // Scalp cover, then a ponytail mass 8 units wide gathered at the back, then a thin braid; under 30 units in all.
        h.Ribbon(SyntheticHair.Line(new(0, -8, 6), new(0, -8.5f, 3)), 12f, X, across: 9);
        h.Ribbon(SyntheticHair.Line(new(0, -8.5f, 3), new(0, -9, -6)), 8f, X, across: 7);
        h.Ribbon(SyntheticHair.Line(new(0, -9, -6), new(0, -10, -22)), 2.5f, X);
        var (v, t) = h.Build();
        var seg = Segmenter.Run(v, t, null);
        var depth = RegionRigger.Depth(seg, v);
        Assert.True(RegionRigger.Length(seg, v) < RegionRigger.MinLength);

        float? tie = RegionRigger.RopeStart(Enumerable.Range(0, v.Length).ToArray(), v, depth);
        Assert.NotNull(tie);
        Assert.InRange(tie!.Value, 2f, 4f);   // the top of the 8-wide mass, not where it narrows (about 10)
        var rig = RegionRigger.Plan(seg, v, "T");
        var rope = Assert.Single(rig.Lines, l => l.Bones.Any(b => b.Contains(" Rope ")));
        Assert.True(rope.S0 + rope.Length >= 25f);
        // Nothing below the tie (after the blend) stays on the head.
        for (int i = 0; i < v.Length; i++)
            if (depth[i] >= rope.S0 + RigPlanner.Blend) Assert.DoesNotContain(rig.Weights[i], w => w.Bone == RigPlanner.Head);
    }

    [Fact]
    public void LongRope_GetsSevenBones()
    {
        var h = new SyntheticHair();
        h.Ribbon(SyntheticHair.Line(new(0, -8, 6), new(0, -9, -3)), 10f, X, across: 9);
        h.Ribbon(SyntheticHair.Line(new(0, -9, -2), new(0, -10, -50)), 2.5f, X);
        var (v, t) = h.Build();
        var rig = RegionRigger.Plan(Segmenter.Run(v, t, null), v, "T");
        var rope = Assert.Single(rig.Lines, l => l.Bones.Any(b => b.Contains(" Rope ")));
        Assert.Equal(RegionRigger.LongRopeBones, rope.Bones.Length);
    }

    /// <summary>One braid from the back of the head, curling over the left shoulder and down the front (Atlantic).</summary>
    private static (Segmentation Seg, RigProposal Rig, Vector3[] V, int[] T, Range[] Braid) CurlingBraid()
    {
        var h = new SyntheticHair();
        h.Ribbon(SyntheticHair.Line(new(0, -6, 7), new(0, -8, -1)), 12f, X, across: 13);
        var braid = new[]
        {
            // Separate overlapping braid sections (cards), as braids are modelled: the upper ones hang behind the head,
            // the lower ones in front of the shoulder.
            h.Ribbon([new(1, -8, -1), new(3, -7, -4), new(5, -5, -7)], 2.5f, Vector3.Normalize(new(1, 1, 0)), across: 5, step: 0.25f),
            h.Ribbon([new(5.3f, -5.5f, -6.5f), new(6, -3, -9), new(6.3f, 0, -10.5f)], 2.5f, X, across: 5, step: 0.25f),
            h.Ribbon([new(6.6f, -0.5f, -10), new(6.5f, 3, -11.5f), new(6, 7, -15)], 2.5f, X, across: 5, step: 0.25f),
            h.Ribbon([new(6.3f, 6.5f, -14.5f), new(5.5f, 11, -21), new(5, 13, -28)], 2.5f, X, across: 5, step: 0.25f),
        };
        var (v, t) = h.Build();
        var seg = Segmenter.Run(v, t, null);
        return (seg, RegionRigger.Plan(seg, v, "T"), v, t, braid);
    }

    [Fact]
    public void BraidCurlingFromTheBackOverTheShoulder_IsOneRope_HangingFromTheSheet()
    {
        var (seg, rig, v, t, braid) = CurlingBraid();
        var rope = Assert.Single(rig.Lines, l => l.Bones.Any(b => b.Contains(" Rope ")));
        var depth = RegionRigger.Depth(seg, v);
        // The rope starts near the top of the braid, not beside the head where there is no braid hair, and runs to its tip.
        Assert.InRange(rope.S0, 4f, 9f);
        Assert.True(rope.S0 + rope.Length >= 30f, $"rope reaches {rope.S0 + rope.Length}");
        Assert.True(rope.ParentLine != null || rope.SwingsFromHead);
        // Rope bone 1 carries hair.
        Assert.Contains(Enumerable.Range(0, v.Length), i => rig.Weights[i].Any(w => w.Bone == rope.Bones[0] && w.W > 0.3f));
        // Painted last: every braid vertex below the tie blend is on the rope alone (no head, no sheet chain).
        foreach (var r in braid)
            for (int i = r.Start.Value; i < r.End.Value; i++)
                if (depth[i] >= rope.S0 + RigPlanner.Blend)
                    Assert.All(rig.Weights[i], w => Assert.Contains(w.Bone, rope.Bones));
        Assert.NotNull(rig.RopeVerts);
    }

    [Fact]
    public void CurlingBraid_NoVertexOrEdgeIsSharedBetweenUnlinkedChains()
    {
        var (_, rig, v, t, _) = CurlingBraid();
        var chainOf = rig.Lines.SelectMany(l => l.Bones.Select(b => (b, l.Id))).ToDictionary(x => x.b, x => x.Id);
        bool Linked(int a, int b) => a == b || rig.Lines[a].ParentLine == b || rig.Lines[b].ParentLine == a;
        int? Main(int i) => rig.Weights[i].Where(w => chainOf.ContainsKey(w.Bone)).OrderByDescending(w => w.W).Select(w => (int?)chainOf[w.Bone]).FirstOrDefault();
        for (int i = 0; i < v.Length; i++)
        {
            var cs = rig.Weights[i].Where(w => w.W > 0.01f && chainOf.ContainsKey(w.Bone)).Select(w => chainOf[w.Bone]).Distinct().ToList();
            foreach (var a in cs) foreach (var b in cs) Assert.True(Linked(a, b), $"vertex {i} on unlinked chains {a} and {b}");
        }
        for (int k = 0; k < t.Length; k += 3)
            for (int e = 0; e < 3; e++)
                if (Main(t[k + e]) is { } a && Main(t[k + (e + 1) % 3]) is { } b) Assert.True(Linked(a, b), $"edge {t[k + e]}-{t[k + (e + 1) % 3]} torn between chains {a} and {b}");
    }

    [Fact]
    public void RopeVertices_GetNoWeightFromTheOriginalMesh()
    {
        var (_, rig, v, _, braid) = CurlingBraid();
        var spine = rig.Weights.Select(_ => new (string Bone, float W)[] { ("NPC Spine2 [Spn2]", 0.5f), ("NPC Neck [Neck]", 0.5f) }).ToArray();
        var final = ProceduralConverter.FinalWeightsForTest(rig, spine);
        for (int i = braid[0].Start.Value; i < braid[^1].End.Value; i++)
            if (rig.RopeVerts![i]) Assert.DoesNotContain(final[i], w => w.Bone.StartsWith("NPC Spine") || w.Bone.StartsWith("NPC Neck"));
    }

    /// <summary>A high ponytail tied at the crown, modelled as a stack of overlapping upright cards, with a side strand beside it.</summary>
    private static (Segmentation Seg, RigProposal Rig, Vector3[] V, Range[] Stack, Range Side) CrownPonytail()
    {
        var h = new SyntheticHair();
        h.Ribbon(SyntheticHair.Line(new(0, 6, 9), new(0, -6, 9)), 12f, X, across: 13);
        var stack = new List<Range>();
        for (float top = 11f; top > -30f; top -= 4.5f)
            stack.Add(h.Ribbon(SyntheticHair.Line(new(0.2f * stack.Count % 0.6f, -8, top), new(0, -8.2f, top - 6f)), 2.5f, X, across: 5, step: 0.25f));
        var side = h.Ribbon(SyntheticHair.Line(new(0, -4.5f, 10), new(0, -4.5f, -3)), 2f, X, across: 4, step: 0.25f);
        var (v, t) = h.Build();
        var seg = Segmenter.Run(v, t, null);
        return (seg, RegionRigger.Plan(seg, v, "T"), v, stack.ToArray(), side);
    }

    [Fact]
    public void CrownPonytailStack_TieIsAtTheCrown_AboveTheScalpLine()
    {
        var (_, rig, v, stack, _) = CrownPonytail();
        var rope = Assert.Single(rig.Lines, l => l.Bones.Any(b => b.Contains(" Rope ")));
        // The tie is at the top of the stack (height 11), above the scalp line (height 4): a negative depth.
        Assert.InRange(rope.S0, -8f, -5f);
        // Every card of the stack is on the rope; below the blend under the tie none of it stays on the head.
        foreach (var r in stack)
            for (int i = r.Start.Value; i < r.End.Value; i++)
            {
                Assert.True(rig.RopeVerts![i], $"stack vertex {i} at height {v[i].Z} is not on the rope");
                if (Segmenter.RootHeight - v[i].Z >= rope.S0 + RigPlanner.Blend) Assert.All(rig.Weights[i], w => Assert.Contains(w.Bone, rope.Bones));
            }
        Assert.Contains(Enumerable.Range(0, v.Length), i => rig.Weights[i].Any(w => w.Bone == rope.Bones[0] && w.W > 0.3f));
    }

    [Fact]
    public void SideStrandBesideARope_KeepsItsOwnWeights()
    {
        var (_, rig, _, _, side) = CrownPonytail();
        var rope = Assert.Single(rig.Lines, l => l.Bones.Any(b => b.Contains(" Rope ")));
        for (int i = side.Start.Value; i < side.End.Value; i++)
        {
            Assert.False(rig.RopeVerts![i], $"side strand vertex {i} was taken by the rope");
            Assert.DoesNotContain(rig.Weights[i], w => rope.Bones.Contains(w.Bone));
        }
    }

    [Fact]
    public void WithTheHeadKnown_NapeStrandOnTheHeadStaysOffTheRope_AndTheStackClimbsToTheCrown()
    {
        var h = new SyntheticHair();
        h.Ribbon(SyntheticHair.Line(new(0, 6, 9), new(0, -6, 9)), 12f, X, across: 13);
        var stack = new List<Range>();
        for (float top = 11f; top > -30f; top -= 4.5f)
            stack.Add(h.Ribbon(SyntheticHair.Line(new(0, -8, top), new(0, -8.2f, top - 6f)), 2.5f, X, across: 5, step: 0.25f));
        // A strand lying on the back of the head down to the nape, right next to the ponytail.
        var nape = h.Ribbon(SyntheticHair.Line(new(1.5f, -6.8f, 8), new(1.5f, -6.8f, -3)), 2f, X, across: 4, step: 0.25f);
        var (v, t) = h.Build();
        // Head surface: the strand lies on it, the ponytail stands 3 units off it.
        var headDist = Enumerable.Range(0, v.Length).Select(i => i >= nape.Start.Value && i < nape.End.Value ? 0.3f : 3f).ToArray();
        var seg = Segmenter.Run(v, t, null, headDist);
        var rig = RegionRigger.Plan(seg, v, "T");
        var rope = Assert.Single(rig.Lines, l => l.Bones.Any(b => b.Contains(" Rope ")));
        Assert.InRange(rope.S0, -8f, -5f);
        for (int i = nape.Start.Value; i < nape.End.Value; i++)
        {
            Assert.False(rig.RopeVerts![i], $"nape vertex {i} was taken by the rope");
            Assert.All(rig.Weights[i], w => Assert.Equal(RigPlanner.Head, w.Bone));
        }
    }

    [Fact]
    public void LockHangingBesideTheNeck_IsNotTreatedAsLyingOnTheHead()
    {
        var h = new SyntheticHair();
        h.Ribbon(SyntheticHair.Line(new(0, 6, 9), new(0, -6, 9)), 12f, X, across: 13);
        for (float top = 11f; top > -30f; top -= 4.5f)
            h.Ribbon(SyntheticHair.Line(new(0, -8, top), new(0, -8.2f, top - 6f)), 2.5f, X, across: 5, step: 0.25f);
        // A side lock from above the ear down beside the neck, close to the head surface (jaw, neck) all the way.
        var side = h.Ribbon(SyntheticHair.Line(new(-6f, -2f, 6), new(-6f, -2f, -12)), 2.5f, Y, across: 5, step: 0.25f);
        var (v, t) = h.Build();
        var headDist = Enumerable.Range(0, v.Length).Select(i => i >= side.Start.Value && i < side.End.Value ? 0.6f : 3f).ToArray();
        var rig = RegionRigger.Plan(Segmenter.Run(v, t, null, headDist), v, "T");
        // It hangs free below the jaw: it moves on a chain (not frozen on the head) and is not part of the ponytail's rope.
        var low = Enumerable.Range(side.Start.Value, side.End.Value - side.Start.Value).Where(i => v[i].Z < -6).ToArray();
        Assert.All(low, i => Assert.False(rig.RopeVerts![i]));
        Assert.Contains(low, i => rig.Weights[i].Any(w => w.Bone != RigPlanner.Head));
    }
}
