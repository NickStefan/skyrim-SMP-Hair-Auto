using System.Numerics;
using nifly;
using Vector3 = System.Numerics.Vector3;

namespace SmpHairTool;

/// <summary>Body collider at bind pose in skeleton space, with its skin weights, for penetration checks and the idle-arms pose.</summary>
internal sealed class BodyModel
{
    public required Vector3[] Verts { get; init; }
    public required int[] Tris { get; init; }
    public required (string Bone, float W)[][] Weights { get; init; }
    public required Dictionary<string, Vector3> BoneOrigin { get; init; }
    public required string Name { get; init; }

    private static readonly Dictionary<string, BodyModel?> Cache = new();
    private static readonly object CacheLock = new();

    /// <summary>The widest generated body collider (level 2: torso, arms, pelvis, thighs), or null.</summary>
    public static BodyModel? From(CollisionSetup col)
    {
        var c = col.Colliders.Where(x => x.Level > 0 && x.File != null).OrderByDescending(x => x.Level).FirstOrDefault();
        if (c?.File == null) return null;
        lock (CacheLock) return Load(col, c);
    }

    private static BodyModel? Load(CollisionSetup col, ColliderBuilder.ColliderNif c)
    {
        string file = c.File!;
        if (Cache.TryGetValue(file, out var hit)) return hit;
        using var nif = Nif.Load(file);
        using var shapes = nif.GetShapes();
        var s = shapes[0];
        var g = col.GlobalVerts(nif, s, "NPC Spine2 [Spn2]");
        BodyModel? res = null;
        if (g != null)
        {
            using var tv = new vectorTriangle();
            s.GetTriangles(tv);
            var tris = new int[tv.Count * 3];
            for (int i = 0; i < tv.Count; i++) using (var t = tv[i]) { tris[3 * i] = t.p1; tris[3 * i + 1] = t.p2; tris[3 * i + 2] = t.p3; }
            var names = Nif.BoneNames(nif, s);
            var w = Nif.Weights(nif, s).Select(x => x.Where(p => p.Bone < names.Count).Select(p => (names[p.Bone], p.W)).ToArray()).ToArray();
            var origin = new Dictionary<string, Vector3>();
            foreach (var b in names.Distinct())
                if (col.Skeleton.TryGetValue(b, out var m)) origin[b] = Nif.Apply(m, Vector3.Zero);
            res = new BodyModel { Verts = g, Tris = tris, Weights = w, BoneOrigin = origin, Name = $"VirtualHairCollision_{c.Level}" };
        }
        foreach (var x in shapes) x.Dispose();
        return Cache[file] = res;
    }

    /// <summary>The collider with both arms lowered from the bind pose to an idle stance (upper arm 15 degrees off vertical).</summary>
    public Vector3[] IdleArms()
    {
        var pose = new Dictionary<string, Matrix4x4>();
        foreach (var side in new[] { "L", "R" })
        {
            string upper = BoneOrigin.Keys.FirstOrDefault(b => b.StartsWith($"NPC {side} UpperArm ", StringComparison.OrdinalIgnoreCase)) ?? "";
            string fore = BoneOrigin.Keys.FirstOrDefault(b => b.StartsWith($"NPC {side} Forearm ", StringComparison.OrdinalIgnoreCase)) ?? "";
            if (upper == "" || fore == "") continue;
            var shoulder = BoneOrigin[upper];
            var dir = Vector3.Normalize(BoneOrigin[fore] - shoulder);
            var target = Vector3.Normalize(new Vector3(MathF.Sign(dir.X) * MathF.Sin(15 * MathF.PI / 180), 0, -MathF.Cos(15 * MathF.PI / 180)));
            var axis = Vector3.Cross(dir, target);
            if (axis.LengthSquared() < 1e-6f) continue;
            float angle = MathF.Acos(Math.Clamp(Vector3.Dot(dir, target), -1, 1));
            var m = Matrix4x4.CreateTranslation(-shoulder) * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), angle) * Matrix4x4.CreateTranslation(shoulder);
            foreach (var b in BoneOrigin.Keys.Where(b => b.StartsWith($"NPC {side} ", StringComparison.OrdinalIgnoreCase) &&
                         (b.Contains("arm", StringComparison.OrdinalIgnoreCase) || b.Contains("Hand", StringComparison.OrdinalIgnoreCase) ||
                          b.Contains("Finger", StringComparison.OrdinalIgnoreCase))))
                pose[b] = m;
        }
        return Verts.Select((v, i) =>
        {
            var p = Vector3.Zero; float sum = 0;
            foreach (var (b, w) in Weights[i]) { p += w * (pose.TryGetValue(b, out var m) ? Vector3.Transform(v, m) : v); sum += w; }
            return sum > 0 ? p / sum : v;
        }).ToArray();
    }
}

/// <summary>Signed distance to a collider surface (nearest vertex and its normal; negative = inside).</summary>
internal sealed class ColliderField
{
    private readonly Vector3[] _v, _n;
    private readonly PointGrid _grid;

    public ColliderField(Vector3[] verts, int[] tris)
    {
        _v = verts;
        _n = new Vector3[verts.Length];
        for (int t = 0; t + 2 < tris.Length; t += 3)
        {
            var fn = Vector3.Cross(verts[tris[t + 1]] - verts[tris[t]], verts[tris[t + 2]] - verts[tris[t]]);
            _n[tris[t]] += fn; _n[tris[t + 1]] += fn; _n[tris[t + 2]] += fn;
        }
        for (int i = 0; i < _n.Length; i++) _n[i] = _n[i].LengthSquared() > 0 ? Vector3.Normalize(_n[i]) : Vector3.UnitZ;
        _grid = new PointGrid(verts, Enumerable.Range(0, verts.Length), 2f);
    }

    public float Signed(Vector3 p)
    {
        int q = _grid.NearestIndex(p, 6);
        return q < 0 ? float.MaxValue : Vector3.Dot(p - _v[q], _n[q]);
    }
}

internal sealed class StressFailure
{
    public required int Line { get; init; }
    public required string Check { get; init; }
    public required string Pose { get; init; }
    public required float Value { get; init; }
    /// <summary>Link (bone index on the line) that carries the failing vertices.</summary>
    public int Joint { get; init; }
}

internal sealed class StressReport
{
    public string Status { get; set; } = "PASS";
    public List<string> Poses { get; } = [];
    public float MaxStretch { get; set; } = 1;
    public string MaxStretchPose { get; set; } = "";
    public float MinStretch { get; set; } = 1;
    /// <summary>Worst visible stretch / compression in the moderate poses and in the extreme (60-degree swing) poses.</summary>
    public float MaxStretchModerate { get; set; } = 1;
    public float MaxStretchExtreme { get; set; } = 1;
    public float MinStretchModerate { get; set; } = 1;
    public float MinStretchExtreme { get; set; } = 1;
    public float WispDetachment { get; set; }
    public float RestPenetrationPct { get; set; }
    public float PosedPenetrationPct { get; set; }
    public string PosedPenetrationPose { get; set; } = "";
    public List<StressFailure> Failures { get; } = [];
    public List<string> Warnings { get; } = [];
    /// <summary>The most stretched edges (vertex A, vertex B, rest length, ratio, pose), for diagnosis.</summary>
    public List<(int A, int B, float Len, float Ratio, string Pose)> WorstEdges { get; } = [];
    /// <summary>Lines whose roots sit inside the body in the idle-arms pose (before any fallback).</summary>
    public List<int> TrappedRootsIdle { get; } = [];
    /// <summary>Per mesh piece: share of its moving vertices inside the body with the arms lowered (only pieces above 1%).</summary>
    public Dictionary<int, float> IdleArmsInsideByPiece { get; } = new();
    /// <summary>Per line: share of its root vertices inside the body with the arms lowered.</summary>
    public Dictionary<int, float> IdleArmsRootShare { get; } = new();
    public HashSet<int> FailingLines => Failures.Select(f => f.Line).Where(l => l >= 0).ToHashSet();

    // Liveliness, comparable with KS's hand rigs: share of vertices with physics, mean physics weight, and how far the
    // hair travels in the 30-degree swings (mean over all vertices, and the 95th percentile: the tips).
    public float PhysicsShare { get; set; }
    public float MeanPhysics { get; set; }
    public float MeanTravel { get; set; }
    public float TipTravel { get; set; }
    /// <summary>Longest hang distance of the shape (units): its length class for comparisons.</summary>
    public float Length { get; set; }
}

/// <summary>
/// Offline stress test: bends the proposed bones with linear-blend skinning and checks that the hair stays in one piece,
/// keeps its wisps attached, stays out of the body, and that no strand root is trapped inside the body when the arms
/// drop to an idle stance. Thresholds are starting values (see the plan, section 2).
/// </summary>
internal static class StressTest
{
    // Calibrated on KS's 96 hand-made SMP hairs (KS Hairdos - HDT SMP), which work in game: a hair fails only where it is
    // worse than 90% of them (moderate poses: stretch p90 2.57, compression p10 0.20; extreme poses: p90 3.23, p10 0.10),
    // and warns above their median (1.59 / 1.83).
    public const float StretchFail = 2.6f, CompressFail = 0.2f, StretchWarn = 1.6f;
    /// <summary>Limits in the extreme poses (all links at their limits at once).</summary>
    public const float ExtremeStretchFail = 3.3f, ExtremeCompressFail = 0.1f, ExtremeWispFail = 2.0f;
    /// <summary>Length change (units) below which an edge's stretch is not visible and never fails, however small the edge.</summary>
    public const float VisibleChange = 0.3f;
    public const float WispFail = 1.0f, WispWarn = 0.5f;
    public const float RestPenetrationFail = 0.005f;
    /// <summary>Hair inside the body by less than this at rest is resting on it: SMP collision lifts it out gently.</summary>
    public const float RestDepth = 0.5f;
    public const float PosedPenetrationWarn = 0.02f, PosedDepth = 1.0f;
    public const float TrappedRootShare = 0.3f;
    public const float MovingWeight = 0.3f;

    /// <param name="Extreme">The 60-degree swings: every link at its limit at once. Only gross damage fails there.</param>
    private sealed record Pose(string Name, Func<RigLine, int, Matrix4x4?> Bone, bool Extreme = false);

    public static StressReport Run(Segmentation seg, RigProposal rig, Vector3[] hv, (string Bone, float W)[][] weights,
        Matrix4x4 headToGlobal, BodyModel? body)
    {
        var rep = new StressReport();
        var lineOfBone = rig.Lines.Where(l => l.Live).SelectMany(l => l.Bones.Select(b => (b, l.Id))).ToDictionary(x => x.b, x => x.Id);
        var live = rig.Lines.Where(l => l.Live && l.Bones.Length > 0).ToList();
        if (live.Count == 0) { rep.Status = "PASS"; rep.Warnings.Add("no physics bones"); return rep; }

        // Edges between welded vertices, and each vertex's dominant line and physics share.
        var edges = new List<(int A, int B, float Len)>();
        for (int a = 0; a < seg.Adj.Length; a++)
            foreach (int b in seg.Adj[a].Distinct())
                if (b > a) { float d = Vector3.Distance(hv[a], hv[b]); if (d > 0.05f) edges.Add((a, b, d)); }
        var phys = weights.Select(w => w.Where(x => lineOfBone.ContainsKey(x.Bone)).Sum(x => x.W)).ToArray();
        var lineOf = weights.Select(w => w.Where(x => lineOfBone.ContainsKey(x.Bone)).OrderByDescending(x => x.W).Select(x => lineOfBone[x.Bone]).DefaultIfEmpty(-1).First()).ToArray();
        var jointOfBone = rig.Lines.Where(l => l.Live).SelectMany(l => l.Bones.Select((b, j) => (b, j))).ToDictionary(x => x.b, x => x.j);
        var jointOf = weights.Select(w => w.Where(x => jointOfBone.ContainsKey(x.Bone)).OrderByDescending(x => x.W).Select(x => jointOfBone[x.Bone]).DefaultIfEmpty(0).First()).ToArray();
        rep.PhysicsShare = phys.Count(x => x > 0.1f) / (float)Math.Max(1, phys.Length);
        rep.MeanPhysics = phys.Length == 0 ? 0 : phys.Average();
        rep.Length = seg.S.Length == 0 ? 0 : seg.S.Max();
        var travel = new List<float>();

        var poses = Poses(rig);
        foreach (var pose in poses) rep.Poses.Add(pose.Name);

        // Wisp anchors: the nearest vertex of the line each wisp follows.
        var wispPairs = new List<(int Wisp, int Anchor, int Line, float Len)>();
        foreach (var (card, follows) in rig.WispFollows)
        {
            if (follows is not { } fl || !rig.Lines[fl].Live) continue;
            var c = seg.Cards[card];
            int root = c.Verts.MinBy(i => seg.S[i]);
            var anchorCard = seg.Cards[rig.Lines[fl].Card];
            int anchor = anchorCard.Verts.MinBy(i => Vector3.DistanceSquared(hv[i], hv[root]));
            wispPairs.Add((root, anchor, fl, Vector3.Distance(hv[root], hv[anchor])));
        }

        ColliderField? restField = body == null ? null : new ColliderField(body.Verts, body.Tris);
        foreach (var pose in poses)
        {
            var m = BoneMatrices(rig, pose);
            var p = new Vector3[hv.Length];
            Parallel.For(0, hv.Length, v =>
            {
                if (seg.Rep[v] != v) return;
                var acc = Vector3.Zero;
                foreach (var (b, w) in weights[v]) acc += w * (m.TryGetValue(b, out var mb) ? Vector3.Transform(hv[v], mb) : hv[v]);
                p[v] = acc;
            });
            if (pose.Name.StartsWith("swing") && pose.Name.EndsWith(" 30"))
            {
                var d = Enumerable.Range(0, hv.Length).Where(v => seg.Rep[v] == v).Select(v => Vector3.Distance(p[v], hv[v])).ToArray();
                travel.Add(d.Average());
                Array.Sort(d);
                rep.TipTravel += d[(int)(0.95 * (d.Length - 1))] / 4f;
            }
            foreach (var (a, b, rest) in edges)
            {
                if (phys[a] <= 0 && phys[b] <= 0) continue;
                float r = Vector3.Distance(p[a], p[b]) / rest;
                // Only changes big enough to see count: tiny edges give huge ratios from sub-millimetre moves.
                bool visible = MathF.Abs(Vector3.Distance(p[a], p[b]) - rest) > VisibleChange;
                if (!visible) continue;
                if (r > rep.MaxStretch) { rep.MaxStretch = r; rep.MaxStretchPose = pose.Name; }
                if (r > StretchFail && (rep.WorstEdges.Count < 12 || r > rep.WorstEdges.Min(e => e.Ratio)))
                {
                    rep.WorstEdges.Add((a, b, rest, r, pose.Name));
                    if (rep.WorstEdges.Count > 12) rep.WorstEdges.Remove(rep.WorstEdges.MinBy(e => e.Ratio));
                }
                rep.MinStretch = MathF.Min(rep.MinStretch, r);
                if (pose.Extreme) { rep.MaxStretchExtreme = MathF.Max(rep.MaxStretchExtreme, r); rep.MinStretchExtreme = MathF.Min(rep.MinStretchExtreme, r); }
                else { rep.MaxStretchModerate = MathF.Max(rep.MaxStretchModerate, r); rep.MinStretchModerate = MathF.Min(rep.MinStretchModerate, r); }
                float sf = pose.Extreme ? ExtremeStretchFail : StretchFail, cf = pose.Extreme ? ExtremeCompressFail : CompressFail;
                if (r > sf || r < cf)
                {
                    // Extreme poses (every link at its limit at once) only warn; realistic poses decide.
                    // A seam between two lines: blame the shorter one, and the link that carries the vertex.
                    var ls = new[] { (L: lineOf[a], J: jointOf[a]), (L: lineOf[b], J: jointOf[b]) }.Where(x => x.L >= 0).ToArray();
                    if (ls.Length > 0)
                    {
                        var who = ls.MinBy(x => (rig.Lines[x.L].Length, x.L));
                        if (pose.Extreme) Warn(rep, $"{(r > 1 ? "stretch" : "compress")} {r:0.00} on line {who.L} in {pose.Name} (extreme pose: warning only)");
                        else Fail(rep, who.L, r > 1 ? "stretch" : "compress", pose.Name, r, who.J);
                    }
                }
            }
            foreach (var (wv, an, fl, rest) in wispPairs)
            {
                float d = MathF.Abs(Vector3.Distance(p[seg.Rep[wv]], p[seg.Rep[an]]) - rest);
                rep.WispDetachment = MathF.Max(rep.WispDetachment, d);
                if (d > (pose.Extreme ? ExtremeWispFail : WispFail))
                {
                    if (pose.Extreme) Warn(rep, $"wisp detached {d:0.00} from line {fl} in {pose.Name} (extreme pose: warning only)");
                    else Fail(rep, fl, "wisp detached", pose.Name, d, jointOf[seg.Rep[an]]);
                }
            }
            if (restField != null)
            {
                int moving = 0, deep = 0;
                for (int v = 0; v < hv.Length; v++)
                {
                    if (seg.Rep[v] != v || phys[v] < MovingWeight) continue;
                    moving++;
                    if (restField.Signed(Vector3.Transform(p[v], headToGlobal)) < -PosedDepth) deep++;
                }
                float pct = moving == 0 ? 0 : deep / (float)moving;
                if (pct > rep.PosedPenetrationPct) { rep.PosedPenetrationPct = pct; rep.PosedPenetrationPose = pose.Name; }
            }
        }
        rep.MeanTravel = travel.Count == 0 ? 0 : travel.Average();
        if (rep.MaxStretchModerate > StretchWarn) rep.Warnings.Add($"edge stretch up to {rep.MaxStretchModerate:0.00} in moderate poses (KS hand rigs: median 1.59)");
        if (rep.PosedPenetrationPct > PosedPenetrationWarn)
            rep.Warnings.Add($"{rep.PosedPenetrationPct:P1} of moving vertices more than {PosedDepth} inside the body in pose {rep.PosedPenetrationPose} (SMP collision pushes them out at runtime)");

        if (body != null && restField != null)
        {
            // Rest: moving hair already inside the body.
            var g = hv.Select(v => Vector3.Transform(v, headToGlobal)).ToArray();
            var inside = new bool[hv.Length];
            int moving = 0, inCount = 0, shallow = 0;
            for (int v = 0; v < hv.Length; v++)
            {
                if (seg.Rep[v] != v || phys[v] < MovingWeight) continue;
                moving++;
                float sd = restField.Signed(g[v]);
                if (sd < 0) shallow++;
                if (sd < -RestDepth) { inside[v] = true; inCount++; }
            }
            rep.RestPenetrationPct = moving == 0 ? 0 : inCount / (float)moving;
            if (shallow > inCount && moving > 0)
                rep.Warnings.Add($"{(shallow - inCount) / (float)moving:P1} of moving vertices rest on the body (inside by under {RestDepth}): collision lifts them out");
            if (rep.RestPenetrationPct > RestPenetrationFail)
                foreach (var grp in Enumerable.Range(0, hv.Length).Where(v => inside[v] && lineOf[v] >= 0).GroupBy(v => lineOf[v]))
                    if (grp.Count() >= 3) Fail(rep, grp.Key, "rest penetration", "rest", grp.Count());

            // Idle arms: strand roots (first quarter of each line) inside the lowered arms or the body.
            var idle = new ColliderField(body.IdleArms(), body.Tris);
            foreach (var grp in Enumerable.Range(0, hv.Length).Where(v => seg.Rep[v] == v && phys[v] >= MovingWeight).GroupBy(v => seg.PieceOf[v]))
            {
                float share = grp.Count(v => idle.Signed(g[v]) < 0) / (float)grp.Count();
                if (share > 0.01f) rep.IdleArmsInsideByPiece[grp.Key] = MathF.Round(share, 3);
            }
            foreach (var l in live.Where(l => !l.Synthetic))
            {
                var c = seg.Cards[l.Card];
                var root = c.Verts.Where(v => seg.Rep[v] == v && seg.S[v] - l.S0 <= 0.25f * l.Length && phys[v] >= MovingWeight).ToArray();
                if (root.Length == 0) continue;
                float share = root.Count(v => idle.Signed(g[v]) < 0) / (float)root.Length;
                rep.IdleArmsRootShare[l.Id] = MathF.Round(share, 3);
                if (share > TrappedRootShare) { rep.TrappedRootsIdle.Add(l.Id); Fail(rep, l.Id, "root trapped in body (idle arms)", "idle arms", share); }
            }
        }

        // Bones must sit inside their strand.
        foreach (var l in live.Where(l => !l.Synthetic))
        {
            var c = seg.Cards[l.Card];
            float limit = MathF.Max(1f, 0.6f * c.Width / 2);
            foreach (var j in l.Joints)
            {
                float d = c.Verts.Min(i => Vector3.Distance(hv[i], j));
                if (d > limit * 1.05f) { Fail(rep, l.Id, "bone outside strand", "rest", d); break; }
            }
        }
        // Weights: sum to 1, at most 4 influences.
        for (int v = 0; v < weights.Length; v++)
        {
            float sum = weights[v].Sum(x => x.W);
            if (weights[v].Length > 4 || MathF.Abs(sum - 1) > 1e-3f) { Fail(rep, -1, "weights", "rest", sum); break; }
        }

        rep.Status = rep.Failures.Count == 0 ? "PASS" : "FAIL";
        return rep;
    }

    private static void Fail(StressReport rep, int line, string check, string pose, float value, int joint = 0)
    {
        // One entry per line, link and check: the worst value.
        var f = rep.Failures.FirstOrDefault(x => x.Line == line && x.Check == check && x.Joint == joint);
        if (f == null) rep.Failures.Add(new StressFailure { Line = line, Check = check, Pose = pose, Value = value, Joint = joint });
        else if (MathF.Abs(value - 1) > MathF.Abs(f.Value - 1))
        {
            rep.Failures.Remove(f);
            rep.Failures.Add(new StressFailure { Line = line, Check = check, Pose = pose, Value = value, Joint = joint });
        }
    }

    private static void Warn(StressReport rep, string w)
    {
        if (rep.Warnings.Count < 40 && !rep.Warnings.Contains(w)) rep.Warnings.Add(w);
    }

    private enum Axis { Swing, Side, Twist }

    /// <summary>
    /// Poses: each bone bends by the requested share of the pose, but never beyond what its SMP link allows (the XML's
    /// angular limits), so only reachable shapes are tested. A chain rooted on the head has a kinematic first bone, which
    /// does not bend; a chain hanging from another bends from its first bone.
    /// </summary>
    private static List<Pose> Poses(RigProposal rig)
    {
        float maxLen = rig.Lines.Where(l => l.Live && l.Bones.Length > 0).Select(l => l.Length).DefaultIfEmpty(0).Max();
        var (swing, side, twist) = ProcXml.Limits(maxLen);
        float Limit(Axis a) => (a switch { Axis.Swing => swing, Axis.Side => side, _ => twist }) * 180 / MathF.PI;
        bool Moves(RigLine l, int j) => j > 0 || (l.ParentLine is { } p && rig.Lines[p].Live);
        int Links(RigLine l) => Math.Max(1, l.Bones.Length - (Moves(l, 0) ? 0 : 1));
        Matrix4x4 About(Vector3 at, Vector3 axis, float deg) =>
            Matrix4x4.CreateTranslation(-at) * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), deg * MathF.PI / 180) * Matrix4x4.CreateTranslation(at);
        Vector3 Dir(RigLine l, int j) => Vector3.Normalize((j + 1 < l.Joints.Length ? l.Joints[j + 1] : l.Points[^1]) - l.Joints[j]);
        Matrix4x4? Bend(RigLine l, int j, Axis kind, Vector3 axis, float perBone)
        {
            if (!Moves(l, j)) return null;
            float lim = Limit(kind) * l.Scale(j) * (l.Contact ? RigPlanner.ContactLimit : 1f);
            return About(l.Joints[j], axis, Math.Clamp(perBone, -lim, lim));
        }

        var list = new List<Pose>();
        foreach (float total in new[] { 30f, 60f })
            foreach (var (name, axis, kind, sign) in new[] { ("forward", Vector3.UnitX, Axis.Swing, -1f), ("back", Vector3.UnitX, Axis.Swing, 1f),
                                                             ("left", Vector3.UnitY, Axis.Side, 1f), ("right", Vector3.UnitY, Axis.Side, -1f) })
                list.Add(new Pose($"swing {name} {total}", (l, j) => Bend(l, j, kind, axis, sign * total / Links(l)), total > 45));
        foreach (float t in new[] { 30f, -30f })
            list.Add(new Pose($"twist {t:+0;-0}", (l, j) => Bend(l, j, Axis.Twist, Dir(l, j), t / Links(l))));
        foreach (float w in new[] { 20f, -20f })
            list.Add(new Pose($"whip {w:+0;-0}", (l, j) => Bend(l, j, Axis.Swing, Vector3.UnitX, j % 2 == 0 ? w : -w)));
        foreach (float sh in new[] { 30f, -30f })
            list.Add(new Pose($"shear {sh:+0;-0}", (l, j) => Bend(l, j, Axis.Swing, Vector3.UnitX, (l.Bundle % 2 == 0 ? sh : -sh) / Links(l))));
        // Turning the head leaves the strands behind: relative to the head they turn the other way, link by link.
        foreach (var (name, axis, kind, deg) in new[] { ("head yaw +60", Vector3.UnitZ, Axis.Twist, 60f), ("head yaw -60", Vector3.UnitZ, Axis.Twist, -60f),
                                                        ("head pitch +30", Vector3.UnitX, Axis.Swing, 30f), ("head pitch -30", Vector3.UnitX, Axis.Swing, -30f) })
            list.Add(new Pose(name, (l, j) => l.ParentLine == null ? Bend(l, j, kind, axis, -deg / Links(l)) : null));
        return list;
    }

    /// <summary>Head-space transform of every live bone in a pose; a hanging line starts from its parent's bone.</summary>
    private static Dictionary<string, Matrix4x4> BoneMatrices(RigProposal rig, Pose pose)
    {
        var res = new Dictionary<string, Matrix4x4>();
        var done = new HashSet<int>();
        void Do(RigLine l, int depth)
        {
            if (done.Contains(l.Id) || depth > 16) return;
            var baseM = Matrix4x4.Identity;
            if (l.ParentLine is { } pl && rig.Lines[pl] is { Live: true, Bones.Length: > 0 } p)
            {
                Do(p, depth + 1);
                baseM = res.GetValueOrDefault(p.Bones[Math.Clamp((int)(l.ParentArc / MathF.Max(1e-4f, p.Segment)), 0, p.Bones.Length - 1)], Matrix4x4.Identity);
            }
            var acc = Matrix4x4.Identity;
            var local = new Matrix4x4[l.Bones.Length];
            for (int j = 0; j < l.Bones.Length; j++) local[j] = pose.Bone(l, j) ?? Matrix4x4.Identity;
            // Bone j moves with its own rotation and every rotation above it, then with the parent.
            for (int j = 0; j < l.Bones.Length; j++)
            {
                var m = local[j];
                for (int k = j - 1; k >= 0; k--) m *= local[k];
                res[l.Bones[j]] = m * baseM;
            }
            done.Add(l.Id);
        }
        foreach (var l in rig.Lines.Where(l => l.Live && l.Bones.Length > 0)) Do(l, 0);
        return res;
    }

    /// <summary>Converts a nifly transform (head bone space to skeleton space) to a row-vector matrix.</summary>
    public static Matrix4x4 ToMatrix(MatTransform t)
    {
        var o = Nif.Apply(t, Vector3.Zero);
        var x = Nif.Apply(t, Vector3.UnitX) - o; var y = Nif.Apply(t, Vector3.UnitY) - o; var z = Nif.Apply(t, Vector3.UnitZ) - o;
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, o.X, o.Y, o.Z, 1);
    }
}
