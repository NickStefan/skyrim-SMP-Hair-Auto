using System.Text;
using System.Text.Json;
using nifly;
using V3 = System.Numerics.Vector3;

namespace SmpHairTool;

/// <summary>
/// "explain": read-only analysis of a hair NIF. Writes debug NIFs (one shape per card, coloured, plus centerlines and
/// the body collider), a JSON listing and an HTML legend. Never touches the output mod.
/// </summary>
internal static class Explainer
{
    public static int Run(IEnumerable<string> nifPaths, string outRoot, ModSource src)
    {
        Directory.CreateDirectory(outRoot);
        using var cb = new ColliderBuilder(src);
        var col = CollisionSetup.Create(src, Path.Combine(outRoot, "_work"), cb);
        foreach (var path in nifPaths) One(Path.GetFullPath(path), outRoot, col);
        return 0;
    }

    private sealed record Row(string Shape, string Color, int Piece, int Card, string Kind, string Flags, float Width, float Length,
        int Verts, float? BodyNear, float? BodyMin, int? Parent, int? Attach, float? AttachDist, int Lines,
        string Class, string Reason, string Rig, string Coherence);

    private static void One(string path, string outRoot, CollisionSetup col)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        string dir = Path.Combine(outRoot, name);
        Directory.CreateDirectory(dir);
        using var src = Nif.Load(path);
        using var shapes = src.GetShapes();

        using var pieces = NewNif();
        using var problems = NewNif();
        using var rigNif = NewNif();
        int shapeNo = 0;
        var rows = new List<Row>();
        var json = new List<object>();
        col.Skeleton.TryGetValue(Nif.HeadBone, out var headG);

        foreach (var s in shapes)
            using (s)
            {
                if (!s.IsSkinned() || !Nif.BoneNames(src, s).Contains(Nif.HeadBone)) continue;
                var hv = Nif.HeadSpaceVerts(src, s);
                var tris = Triangles(s);
                var g = col.GlobalVerts(src, s, Nif.HeadBone) ?? hv;
                var bd = col.BodyDistances(g);
                var seg = Segmenter.Run(hv, tris, bd, col.HeadDistances(g));
                var rig = RigPlanner.Plan(seg, hv, shapeNo++ == 0 ? $"SMPA {name}" : $"SMPA {name} s{shapeNo - 1}");
                V3 ToG(V3 p) => headG == null ? p : Nif.Apply(headG, p);
                string sn = s.name.get();
                var linesOfCard = rig.Lines.GroupBy(l => l.Card).ToDictionary(gr => gr.Key, gr => gr.ToList());
                var outside = BonesOutside(seg, rig, hv);
                Console.WriteLine($"{name} / {sn}: {hv.Length} verts, {seg.Pieces.Count} pieces, {seg.Cards.Count} cards, " +
                                  $"{rig.Lines.Count(l => l.Live)} lines, {rig.Bundles.Count} bundles, {rig.BoneCount} bones, " +
                                  $"{outside.Count} joints outside their strand");

                // Triangles grouped by the card of their first vertex.
                var trisOf = new Dictionary<int, List<int>>();
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int c = seg.CardOf[tris[t]];
                    if (!trisOf.TryGetValue(c, out var l)) trisOf[c] = l = [];
                    l.Add(t);
                }

                foreach (var c in seg.Cards)
                {
                    var p = seg.Pieces[c.PieceId];
                    var flags = Flags(p, c, hv);
                    string kind = p.Kind switch { PieceKind.ScalpCap => "scalp", PieceKind.Rooted => "rooted", _ => "floating" };
                    string type = p.Kind == PieceKind.ScalpCap ? "cap" : c.Wisp ? "wisp" : c.Wide ? "wide-card" : "card";
                    string cls = p.Shape switch { PieceShape.Cap => "CAP", PieceShape.Fold => "FOLD-" + c.Half, PieceShape.Curl => "CURL", _ => "STRAND" };
                    string rigTag = RigTag(rig, c, linesOfCard);
                    string shapeName = $"P{p.Id:000} C{c.Id:000} {cls} {kind} {type} {rigTag}{(flags.Length > 0 ? " " + flags : "")}";
                    var color = PieceColor(p.Id, c.Id);
                    var prob = ProblemColor(p, c, flags);
                    var clsColor = ClassColor(p, c, rig, linesOfCard);
                    if (trisOf.TryGetValue(c.Id, out var tl))
                    {
                        AddMesh(pieces, shapeName, tl, tris, g, color);
                        AddMesh(problems, shapeName, tl, tris, g, prob);
                        AddMesh(rigNif, shapeName, tl, tris, g, clsColor);
                    }
                    for (int k = 0; k < c.Lines.Count; k++)
                        if (c.Lines[k].Length >= 2 && p.Kind != PieceKind.ScalpCap)
                            AddTube(pieces, $"LINE C{c.Id:000}{(c.Lines.Count > 1 ? "." + (k + 1) : "")}", c.Lines[k].Select(ToG).ToArray(), color);
                    var coh = rig.PieceCoherence.GetValueOrDefault(p.Id);
                    rows.Add(new Row(shapeName, Hex(color), p.Id, c.Id, kind, flags.Trim(), c.Width, c.Length, c.Verts.Length,
                        p.BodyNear, p.BodyMin, c.ParentCard, c.ProposedAttach, c.AttachDistance, c.Lines.Count,
                        cls, p.Reason, rigTag, coh == null ? "" : $"{coh.MaxEdgeJump:0.00} / {coh.TornEdges}"));
                }

                // Proposed bones: thick magenta segments joint to joint (last one to the line's tip), yellow joint markers,
                // thin white centerlines.
                foreach (var l in rig.Lines.Where(l => l.Live))
                {
                    AddTube(rigNif, $"LINE L{l.Id:000} card C{l.Card:000}", l.Points.Select(ToG).ToArray(), new Color4(0.95f, 0.95f, 0.95f, 1), 0.06f);
                    for (int j = 0; j < l.Joints.Length; j++)
                    {
                        var a = l.Joints[j];
                        var b = j + 1 < l.Joints.Length ? l.Joints[j + 1] : l.Points[^1];
                        string bn = $"BONE {l.Bones[j]} bundle B{l.Bundle:00}{(j == 0 ? " (root, kinematic)" : "")}";
                        AddTube(rigNif, bn, [ToG(a), ToG(b)], new Color4(0.9f, 0.1f, 0.85f, 1), 0.22f);
                        var bdir = V3.Normalize(b - a);
                        if (float.IsNaN(bdir.X)) bdir = V3.UnitZ;
                        AddTube(rigNif, $"JOINT {l.Bones[j]}", [ToG(a - 0.35f * bdir), ToG(a + 0.35f * bdir)], new Color4(1f, 0.9f, 0.1f, 1), 0.45f);
                    }
                }

                json.Add(new
                {
                    shape = sn,
                    verts = hv.Length,
                    pieces = seg.Pieces.Select(p => new
                    {
                        id = p.Id, kind = p.Kind.ToString(), shape = p.Shape.ToString(), reason = p.Reason, verts = p.Verts.Length, folded = p.Folded,
                        tortuosity = R(p.Tortuosity), armDrop = R(p.ArmDrop), endHeight = R(p.EndHeight),
                        endA = p.EndA is { } ea ? new { attach = R(ea.Attach), body = ea.Body is { } b1 ? R(b1) : (float?)null, scalp = ea.Scalp, posHeadSpace = Arr(ea.Pos) } : null,
                        endB = p.EndB is { } eb ? new { attach = R(eb.Attach), body = eb.Body is { } b2 ? R(b2) : (float?)null, scalp = eb.Scalp, posHeadSpace = Arr(eb.Pos) } : null,
                        hangMin = R(p.HangMin), hangMax = R(p.HangMax), maxCrossSections = p.MaxCrossSections,
                        bodyMin = p.BodyMin is { } bm ? R(bm) : (float?)null, bodyNearPct = p.BodyNear is { } bn ? R(bn * 100) : (float?)null,
                        centerHeadSpace = Arr(p.Verts.Aggregate(V3.Zero, (a, i) => a + hv[i]) / p.Verts.Length),
                        cards = p.Cards,
                        coherence = rig.PieceCoherence.GetValueOrDefault(p.Id) is { } ch
                            ? new { maxEdgeJump = R(ch.MaxEdgeJump), tornEdges = ch.TornEdges, edges = ch.Edges } : null,
                    }),
                    cards = seg.Cards.Select(c => new
                    {
                        id = c.Id, piece = c.PieceId, half = c.Half, wisp = c.Wisp, wide = c.Wide, width = R(c.Width), length = R(c.Length),
                        verts = c.Verts.Length, parentCard = c.ParentCard, proposedAttach = c.ProposedAttach,
                        attachDistance = c.AttachDistance is { } ad ? R(ad) : (float?)null,
                        lines = c.Lines.Select(l => l.Select(ToG).Select(Arr)),
                        rig = RigTag(rig, c, linesOfCard),
                        followsLine = rig.WispFollows.TryGetValue(c.Id, out var fl) ? fl : null,
                    }),
                    rig = new
                    {
                        boneCount = rig.BoneCount,
                        boneBudget = RigPlanner.BoneBudget,
                        notes = rig.Notes,
                        jointsOutsideStrand = outside.Select(o => new { line = o.Line, joint = o.Joint, distance = R(o.Dist), limit = R(o.Limit) }),
                        bundles = rig.Bundles.Select(b => new { id = b.Id, lines = b.Lines.Where(i => rig.Lines[i].Live) }),
                        lines = rig.Lines.Select(l => new
                        {
                            id = l.Id, card = l.Card, piece = l.Piece, third = l.Third, bundle = l.Bundle, length = R(l.Length),
                            mergedInto = l.MergedInto, attach = l.Attach, parentLine = l.ParentLine, parentArc = R(l.ParentArc),
                            segment = R(l.Segment), bones = l.Bones, joints = l.Joints.Select(ToG).Select(Arr),
                        }),
                    },
                });
            }

        AddBody(problems, col);
        AddBody(pieces, col);
        AddBody(rigNif, col);
        rigNif.Save(Path.Combine(dir, $"{name}.rig.nif"));
        pieces.Save(Path.Combine(dir, $"{name}.pieces.nif"));
        problems.Save(Path.Combine(dir, $"{name}.problems.nif"));
        File.WriteAllText(Path.Combine(dir, $"{name}.explain.json"),
            JsonSerializer.Serialize(new { source = path, shapes = json }, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(dir, $"{name}.legend.html"), Legend(name, path, rows));
        Console.WriteLine($"  -> {dir}");
    }

    private static string RigTag(RigProposal rig, HairCard c, Dictionary<int, List<RigLine>> linesOfCard)
    {
        if (linesOfCard.TryGetValue(c.Id, out var ls))
        {
            var live = ls.Select(l => l.MergedInto is { } m ? $"L{l.Id:000}->L{m:000}" : $"L{l.Id:000}").ToList();
            return $"{string.Join(",", live)} B{ls[0].Bundle:00}";
        }
        if (rig.WispFollows.TryGetValue(c.Id, out var f)) return f is { } fl ? $"follows L{fl:000}" : "on head";
        return c.Wisp || c.Length < RigPlanner.MinLineLength ? "follows parent" : "on head";
    }

    private static Color4 ClassColor(HairPiece p, HairCard c, RigProposal rig, Dictionary<int, List<RigLine>> linesOfCard)
    {
        if (p.Shape == PieceShape.Cap) return new Color4(0.3f, 0.3f, 0.3f, 1);
        if (p.Shape == PieceShape.Fold) return c.Half == "A" ? new Color4(0.95f, 0.15f, 0.15f, 1) : new Color4(0.15f, 0.35f, 1f, 1);
        if (p.Shape == PieceShape.Curl) return new Color4(0.15f, 0.8f, 0.3f, 1);
        if (c.Wisp) return new Color4(0.55f, 0.9f, 0.95f, 1);
        int b = linesOfCard.TryGetValue(c.Id, out var ls) ? ls[0].Bundle : c.Id;
        return Hsv((b * 0.618034f) % 1f, 0.35f, 0.8f);
    }

    private sealed record Outside(int Line, int Joint, float Dist, float Limit);

    /// <summary>Joints further from their own card's vertices than max(1, 0.6 x half the card width).</summary>
    private static List<Outside> BonesOutside(Segmentation seg, RigProposal rig, V3[] hv)
    {
        var res = new List<Outside>();
        foreach (var l in rig.Lines.Where(l => l.Live))
        {
            var c = seg.Cards[l.Card];
            float limit = MathF.Max(1f, 0.6f * c.Width / 2);
            for (int j = 0; j < l.Joints.Length; j++)
            {
                float d = c.Verts.Min(i => V3.Distance(hv[i], l.Joints[j]));
                if (d > limit) res.Add(new Outside(l.Id, j, d, limit));
            }
        }
        return res;
    }

    /// <summary>Flags shown in shape names and the legend.</summary>
    private static string Flags(HairPiece p, HairCard c, V3[] hv)
    {
        var f = new List<string>();
        if (p.Kind != PieceKind.ScalpCap && p.BodyNear >= 0.10f)
        {
            var ctr = p.Verts.Aggregate(V3.Zero, (a, i) => a + hv[i]) / p.Verts.Length;
            f.Add(ctr.Y > 1f ? "FRONT-ON-BODY" : "ON-BODY");
        }
        return string.Join(" ", f);
    }

    private static Color4 PieceColor(int piece, int card)
    {
        // Golden-ratio hues per card; pieces alternate brightness so neighbouring pieces differ.
        float h = (card * 0.618034f) % 1f;
        float v = piece % 2 == 0 ? 0.95f : 0.7f;
        return Hsv(h, 0.85f, v);
    }

    private static Color4 ProblemColor(HairPiece p, HairCard c, string flags)
    {
        if (p.Folded) return c.Half == "A" ? new Color4(0.95f, 0.1f, 0.1f, 1) : new Color4(0.1f, 0.3f, 1f, 1);
        if (flags.Contains("FRONT-ON-BODY")) return new Color4(1f, 0.55f, 0f, 1);
        if (p.Kind == PieceKind.Floating) return new Color4(0.95f, 0.9f, 0.1f, 1);
        if (c.Wisp) return new Color4(0.1f, 0.85f, 0.85f, 1);
        return new Color4(0.45f, 0.45f, 0.45f, 1);
    }

    private static NifFile NewNif()
    {
        var nif = new NifFile();
        using var ver = NiVersion.getSSE();
        nif.Create(ver);
        return nif;
    }

    private static void AddMesh(NifFile nif, string name, List<int> triStarts, int[] tris, V3[] verts, Color4 color)
    {
        var map = new Dictionary<int, int>();
        using var vv = new vectorVector3();
        using var tv = new vectorTriangle();
        int Idx(int i)
        {
            if (map.TryGetValue(i, out int k)) return k;
            k = map.Count; map[i] = k;
            using var p = new Vector3(verts[i].X, verts[i].Y, verts[i].Z);
            vv.Add(p);
            return k;
        }
        foreach (int t in triStarts)
        {
            int a = Idx(tris[t]), b = Idx(tris[t + 1]), c = Idx(tris[t + 2]);
            using var tri = new Triangle((ushort)a, (ushort)b, (ushort)c);
            tv.Add(tri);
        }
        Finish(nif, name, vv, tv, color);
    }

    /// <summary>A thin triangular tube along a polyline, so a centerline shows up in NifSkope and Outfit Studio.</summary>
    private static void AddTube(NifFile nif, string name, V3[] line, Color4 color, float radius = 0.15f)
    {
        using var vv = new vectorVector3();
        using var tv = new vectorTriangle();
        for (int i = 0; i < line.Length; i++)
        {
            var dir = V3.Normalize(line[Math.Min(i + 1, line.Length - 1)] - line[Math.Max(i - 1, 0)]);
            if (float.IsNaN(dir.X)) dir = V3.UnitZ;
            var u = V3.Normalize(V3.Cross(dir, MathF.Abs(dir.Z) < 0.9f ? V3.UnitZ : V3.UnitX));
            var w = V3.Cross(dir, u);
            for (int k = 0; k < 3; k++)
            {
                float a = k * MathF.Tau / 3;
                var p = line[i] + radius * (MathF.Cos(a) * u + MathF.Sin(a) * w);
                using var q = new Vector3(p.X, p.Y, p.Z);
                vv.Add(q);
            }
            if (i == 0) continue;
            int b0 = 3 * (i - 1), b1 = 3 * i;
            for (int k = 0; k < 3; k++)
            {
                int k2 = (k + 1) % 3;
                using var t1 = new Triangle((ushort)(b0 + k), (ushort)(b1 + k), (ushort)(b1 + k2));
                using var t2 = new Triangle((ushort)(b0 + k), (ushort)(b1 + k2), (ushort)(b0 + k2));
                tv.Add(t1); tv.Add(t2);
            }
        }
        Finish(nif, name, vv, tv, color);
    }

    private static void AddBody(NifFile nif, CollisionSetup col)
    {
        var c = col.Colliders.Where(x => x.Level > 0 && x.File != null).OrderByDescending(x => x.Level).FirstOrDefault();
        if (c?.File == null) return;
        using var cn = Nif.Load(c.File);
        using var shapes = cn.GetShapes();
        var s = shapes[0];
        var g = col.GlobalVerts(cn, s, "NPC Spine2 [Spn2]");
        if (g == null) return;
        var tris = Triangles(s);
        AddMesh(nif, $"BODY collider level {c.Level} (reference)", Enumerable.Range(0, tris.Length / 3).Select(t => 3 * t).ToList(), tris, g,
            new Color4(0.85f, 0.85f, 0.8f, 1));
        foreach (var x in shapes) x.Dispose();
    }

    private static void Finish(NifFile nif, string name, vectorVector3 vv, vectorTriangle tv, Color4 color)
    {
        if (vv.Count == 0 || tv.Count == 0) return;
        using var uv = new vectorVector2();
        for (int i = 0; i < vv.Count; i++) { using var z = new Vector2(0, 0); uv.Add(z); }
        using var shape = nif.CreateShapeFromData(name, vv, tv, uv);
        using var colors = new vectorColor4();
        for (int i = 0; i < vv.Count; i++) colors.Add(color);
        nif.SetColorsForShape(shape, colors);
        using var shader = nif.GetShader(shape);
        shader?.SetVertexColors(true);
    }

    private static int[] Triangles(NiShape s)
    {
        using var tv = new vectorTriangle();
        if (!s.GetTriangles(tv)) return [];
        var r = new int[tv.Count * 3];
        for (int i = 0; i < tv.Count; i++)
            using (var t = tv[i]) { r[3 * i] = t.p1; r[3 * i + 1] = t.p2; r[3 * i + 2] = t.p3; }
        return r;
    }

    private static Color4 Hsv(float h, float s, float v)
    {
        float c = v * s, x = c * (1 - MathF.Abs(h * 6 % 2 - 1)), m = v - c;
        var (r, g, b) = (int)(h * 6) switch { 0 => (c, x, 0f), 1 => (x, c, 0f), 2 => (0f, c, x), 3 => (0f, x, c), 4 => (x, 0f, c), _ => (c, 0f, x) };
        return new Color4(r + m, g + m, b + m, 1);
    }

    private static string Hex(Color4 c) => $"#{(int)(c.r * 255):X2}{(int)(c.g * 255):X2}{(int)(c.b * 255):X2}";
    private static float R(float x) => MathF.Round(x, 2);
    private static float[] Arr(V3 v) => [R(v.X), R(v.Y), R(v.Z)];

    private static string Legend(string name, string path, List<Row> rows)
    {
        static string E(string s) => System.Net.WebUtility.HtmlEncode(s);
        var sb = new StringBuilder();
        sb.Append($$"""
            <!doctype html><meta charset="utf-8"><title>{{E(name)}} pieces</title>
            <style>body{font:14px system-ui;margin:24px;max-width:1200px}table{border-collapse:collapse}td,th{padding:3px 8px;border-bottom:1px solid #ddd;text-align:left}
            .sw{display:inline-block;width:28px;height:14px;border:1px solid #444;vertical-align:middle}code{background:#eee;padding:1px 4px}</style>
            <h1>{{E(name)}}: pieces and cards</h1>
            <p>Source: <code>{{E(path)}}</code></p>
            <p><b>{{E(name)}}.pieces.nif</b>: every card has its own colour (swatch below) and is its own shape, named
            <code>P&lt;piece&gt; C&lt;card&gt; kind type FLAGS</code>. Click a strand in NifSkope or Outfit Studio and read the shape name.
            Thin tubes named <code>LINE C&lt;card&gt;</code> are the proposed centerlines (wide cards have three).</p>
            <p><b>{{E(name)}}.problems.nif</b>: the same shapes coloured by problem:
            <span class="sw" style="background:#F21919"></span> folded strip, half A (top end that is the depth origin)
            <span class="sw" style="background:#194CFF"></span> folded strip, half B (the end today weighted like a tip)
            <span class="sw" style="background:#FF8C00"></span> front piece lying on the body (10%+ of its verts within 2 units)
            <span class="sw" style="background:#F2E519"></span> floating (does not reach the scalp)
            <span class="sw" style="background:#19D9D9"></span> wisp
            <span class="sw" style="background:#737373"></span> other. The off-white shape is the body collider for reference.</p>
            <p><b>{{E(name)}}.rig.nif</b> (milestone 2): the proposed rig. Strands coloured by classification:
            <span class="sw" style="background:#26CC4D"></span> curl (one root, follows the curve)
            <span class="sw" style="background:#F22626"></span>/<span class="sw" style="background:#2659FF"></span> fold halves A/B (cut at the lowest point)
            <span class="sw" style="background:#8CE6F2"></span> wisp (no bones, follows the line named in its shape)
            pastel = straight strand, one shade per bundle; dark grey = scalp cap.
            Magenta tubes <code>BONE ...</code> are the proposed bones (joint to joint), yellow blobs <code>JOINT ...</code> the joints,
            thin white tubes <code>LINE ...</code> the centerlines. <b>Check: every magenta bone should run inside its strand.</b></p>
            <p>Coherence = largest weight change across one mesh edge in the piece (0 = smooth, 1 = a hard tear) / number of edges changing by more than 0.5.</p>
            <table><tr><th>Colour</th><th>Shape name</th><th>Piece</th><th>Card</th><th>Class</th><th>Why</th><th>Rig</th><th>Coherence</th><th>Kind</th><th>Flags</th><th>Width</th><th>Length</th><th>Verts</th><th>Body &lt;2u</th><th>Body min</th></tr>

            """);
        foreach (var r in rows.OrderBy(r => r.Class is "CAP" or "STRAND" ? 1 : 0).ThenBy(r => r.Piece).ThenBy(r => r.Card))
            sb.Append($"<tr><td><span class=sw style=\"background:{r.Color}\"></span> {r.Color}</td><td>{E(r.Shape)}</td><td>{r.Piece}</td><td>{r.Card}</td>" +
                      $"<td>{r.Class}</td><td>{E(r.Reason)}</td><td>{E(r.Rig)}</td><td>{r.Coherence}</td><td>{r.Kind}</td><td>{E(r.Flags)}</td>" +
                      $"<td>{r.Width:0.0}</td><td>{r.Length:0.0}</td><td>{r.Verts}</td><td>{(r.BodyNear is { } bn ? $"{bn:P0}" : "")}</td><td>{r.BodyMin:0.0}</td></tr>\n");
        sb.Append("</table>");
        return sb.ToString();
    }
}
