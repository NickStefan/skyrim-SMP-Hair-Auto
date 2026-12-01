using Vector3 = System.Numerics.Vector3;

namespace SmpHairTool;

internal enum PieceKind { ScalpCap, Rooted, Floating }

/// <summary>How a piece hangs: decides where its root is and whether it is cut in two.</summary>
internal enum PieceShape { Cap, Strand, Curl, Fold }

/// <summary>One end of a piece, with what it is near at bind pose.</summary>
internal sealed record PieceEnd(Vector3 Pos, float Attach, float? Body, bool Scalp);

/// <summary>A connected piece of a hair mesh (coincident vertices welded).</summary>
internal sealed class HairPiece
{
    public required int Id { get; init; }
    public required PieceKind Kind { get; init; }
    public required int[] Verts { get; init; }
    public float HangMin { get; init; }
    public float HangMax { get; init; }
    public PieceShape Shape { get; set; }
    /// <summary>Why <see cref="Shape"/> was chosen, with the measured values.</summary>
    public string Reason { get; set; } = "";
    /// <summary>Fold: both ends are attached (to the scalp or other hair), so it is cut at the lowest point into halves A and B.</summary>
    public bool Folded => Shape == PieceShape.Fold;
    /// <summary>Root end (A) and far end (B).</summary>
    public PieceEnd? EndA { get; set; }
    public PieceEnd? EndB { get; set; }
    /// <summary>Geodesic length between the ends divided by their straight distance.</summary>
    public float Tortuosity { get; set; }
    /// <summary>Dip of the lowest point below the higher ends, over half the piece's length (about 1 for a hanging U).</summary>
    public float ArmDrop { get; set; }
    /// <summary>Height of the lower end within the piece's vertical extent (1 = top). Both ends of a fold sit near the top.</summary>
    public float EndHeight { get; set; }
    /// <summary>Most separate cross-sections in any 1-unit band (more than 1: several strands joined at the top).</summary>
    public int MaxCrossSections { get; set; }
    public float? BodyMin { get; init; }
    /// <summary>Share of vertices within 2 units of the body collider at bind pose.</summary>
    public float? BodyNear { get; init; }
    public List<int> Cards { get; } = [];
}

/// <summary>One strand of a piece: a run of cross-sections that neither splits nor merges.</summary>
internal sealed class HairCard
{
    public required int Id { get; init; }
    public required int PieceId { get; init; }
    /// <summary>"" for an ordinary piece, "A" / "B" for the two halves of a folded piece.</summary>
    public string Half { get; init; } = "";
    public required int[] Verts { get; set; }
    public int? ParentCard { get; set; }
    public int FirstBand { get; set; }
    public int LastBand { get; set; }
    public float Width { get; set; }
    public float Length { get; set; }
    /// <summary>Arc length (from the piece's root) where this card starts.</summary>
    public float S0 { get; set; }
    public bool Wisp { get; set; }
    /// <summary>Card at least <see cref="Segmenter.WideCard"/> wide: traced as three lines.</summary>
    public bool Wide { get; set; }
    /// <summary>Centerline(s), root to tip, head space. One line, or three for a wide card.</summary>
    public List<Vector3[]> Lines { get; } = [];
    /// <summary>Card (or wisp) whose line passes nearest this card's root: where a floating card or wisp would attach.</summary>
    public int? ProposedAttach { get; set; }
    public float? AttachDistance { get; set; }
}

internal sealed class Segmentation
{
    public required List<HairPiece> Pieces { get; init; }
    public required List<HairCard> Cards { get; init; }
    public required int[] PieceOf { get; init; }
    public required int[] CardOf { get; init; }
    public required float[] Hang { get; init; }
    /// <summary>Arc length from the vertex's root, along its piece (per half for folds).</summary>
    public required float[] S { get; init; }
    public required int[] Rep { get; init; }
    public required List<int>[] Adj { get; init; }
    /// <summary>For vertices of folded pieces: distance along the strip to the cut (NaN elsewhere).</summary>
    public required float[] FoldCut { get; init; }
    /// <summary>Distance of each vertex to the body collider at bind pose (null without a body).</summary>
    public float[]? BodyDist { get; init; }
    /// <summary>Distance of each vertex to the head collider's surface at bind pose (null when unknown).</summary>
    public float[]? HeadDist { get; init; }
    /// <summary>Per vertex: inside the head collider (behind its surface, within <see cref="CollisionSetup.InsideDepth"/>); null when unknown.</summary>
    public bool[]? HeadInside { get; set; }
}

/// <summary>
/// Maps a hair mesh into pieces and cards, top to bottom (read-only analysis; the rig does not use it yet).
/// Pieces are connected components; inside a piece, 1-unit bands of distance from the piece's root are split into
/// cross-sections and tracked downwards, and a new card starts wherever a cross-section splits or merges.
/// </summary>
internal static class Segmenter
{
    public const float RootHeight = 4f;
    public const float Band = 1f;
    public const int MinCardBands = 3;
    public const float WispWidth = 1.5f;
    public const int WispVerts = 60;
    public const float WideCard = 6f;
    public const float FoldDrop = 3f;
    public const float AttachRadius = 4f;

    /// <summary>Hair this close to the head's surface lies on the skull: with <c>skullRoots</c>, strands start there (units).</summary>
    public const float OnSkull = 0.5f;

    /// <param name="skullRoots">
    /// Measure every strand from where it lies on the skull (needs <paramref name="headDist"/>) instead of from the scalp line at
    /// <see cref="RootHeight"/>: volume standing off the head above the line then belongs to its strand, not to the root.
    /// </param>
    public static Segmentation Run(Vector3[] hv, int[] tris, float[]? bodyDist, float[]? headDist = null, bool skullRoots = false)
    {
        int n = hv.Length;
        Func<int, bool>? onSkull = skullRoots && headDist != null ? i => headDist[i] < OnSkull : null;
        var hang = Rigger.HangDistance(hv, tris, RootHeight, onSkull, out var comp);
        var rep = Weld(hv);
        var adj = new List<int>[n];
        for (int i = 0; i < n; i++) adj[i] = [];
        for (int t = 0; t + 2 < tris.Length; t += 3)
        {
            Link(tris[t], tris[t + 1]); Link(tris[t + 1], tris[t + 2]); Link(tris[t + 2], tris[t]);
        }
        void Link(int a, int b) { a = rep[a]; b = rep[b]; if (a == b) return; adj[a].Add(b); adj[b].Add(a); }

        // Pieces in order of size (ties: first vertex), so IDs are stable between runs.
        var groups = Enumerable.Range(0, n).GroupBy(i => comp[i]).Select(g => g.ToArray())
            .OrderByDescending(g => g.Length).ToList();
        var pieces = new List<HairPiece>();
        var cards = new List<HairCard>();
        var pieceOf = new int[n];
        var cardOf = Enumerable.Repeat(-1, n).ToArray();
        var sMap = new Dictionary<int, Func<int, float>>();

        var S = new float[n];
        var foldCut = Enumerable.Repeat(float.NaN, n).ToArray();
        for (int k = 0; k < groups.Count; k++) foreach (int i in groups[k]) pieceOf[i] = k;
        var anchors = new PointGrid(hv, Enumerable.Range(0, n).Where(i => groups[pieceOf[i]].Length >= 30).ToArray(), 2f);

        foreach (var m in groups)
        {
            int pid = pieces.Count;
            float h0 = m.Min(i => hang[i]), h1 = m.Max(i => hang[i]);
            var kind = h1 < 1.5f ? PieceKind.ScalpCap : m.Any(i => onSkull?.Invoke(i) ?? hv[i].Z >= RootHeight) || m.Any(i => hv[i].Z >= RootHeight) ? PieceKind.Rooted : PieceKind.Floating;
            var piece = new HairPiece
            {
                Id = pid, Kind = kind, Verts = m, HangMin = h0, HangMax = h1,
                BodyMin = bodyDist == null ? null : m.Min(i => bodyDist[i]),
                BodyNear = bodyDist == null ? null : m.Count(i => bodyDist[i] < 2f) / (float)m.Length,
            };
            pieces.Add(piece);

            if (kind == PieceKind.ScalpCap)
            {
                piece.Shape = PieceShape.Cap; piece.Reason = $"within {h1:0.0} of the scalp";
                var cap = new HairCard { Id = cards.Count, PieceId = pid, Verts = m, Width = Extent(m.Select(i => hv[i]).ToArray()), Length = h1 - h0 };
                cards.Add(cap); piece.Cards.Add(cap.Id);
                foreach (int i in m) { cardOf[i] = cap.Id; S[i] = hang[i] - h0; }
                continue;
            }

            var halves = Classify(piece, hv, hang, rep, adj, pieceOf, anchors, bodyDist, foldCut);
            foreach (var (half, verts, sOf) in halves)
            {
                foreach (int i in verts) S[i] = sOf(i);
                TrackCards(piece, half, verts, sOf, hv, rep, adj, cards, cardOf, sMap);
            }
        }

        foreach (var c in cards.Where(c => pieces[c.PieceId].Kind != PieceKind.ScalpCap)) Describe(c, hv, sMap[c.Id]);
        ProposeAttachments(cards, pieces, hv);
        return new Segmentation { Pieces = pieces, Cards = cards, PieceOf = pieceOf, CardOf = cardOf, Hang = hang, S = S, Rep = rep, Adj = adj, FoldCut = foldCut, BodyDist = bodyDist, HeadDist = headDist };
    }

    public const float FoldAttach = 1.0f;
    public const float CurlTortuosity = 1.4f;
    public const float FoldEndHeight = 0.75f;
    public const float EndRegion = 1.0f;

    /// <summary>
    /// Finds the piece's two ends and decides how it hangs:
    /// <list type="bullet">
    /// <item>Fold: both ends attached (within <see cref="FoldAttach"/> of the scalp or other hair) and the lowest point lies
    /// between them, more than <see cref="FoldDrop"/> below both. Cut at the lowest point; each half is rooted at its own end.</item>
    /// <item>Curl: one root, and the path is curved (U-shaped with a free end, or tortuosity of at least <see cref="CurlTortuosity"/>).
    /// Arc length runs along the curve from the root; no cut.</item>
    /// <item>Strand: one root, roughly straight.</item>
    /// </list>
    /// Root: the scalp for rooted pieces, otherwise the higher end (the better-attached one when both are within 2 units of height).
    /// </summary>
    private static (string Half, int[] Verts, Func<int, float> S)[] Classify(HairPiece piece, Vector3[] hv, float[] hang, int[] rep,
        List<int>[] adj, int[] pieceOf, PointGrid anchors, float[]? bodyDist, float[] foldCut)
    {
        var m = piece.Verts;
        var reps = m.Select(i => rep[i]).Distinct().ToArray();
        float h0 = piece.HangMin;

        Dictionary<int, float> dA, dB;
        if (piece.Kind == PieceKind.Rooted)
        {
            dA = reps.ToDictionary(r => r, r => hang[r] - h0);
            int tip = reps.MaxBy(r => dA[r]);
            dB = Dijkstra([tip], hv, adj);
        }
        else
        {
            var d0 = Dijkstra([reps[0]], hv, adj);
            int e1 = reps.MaxBy(r => d0.GetValueOrDefault(r));
            var d1 = Dijkstra([e1], hv, adj);
            int e2 = reps.MaxBy(r => d1.GetValueOrDefault(r));
            (dA, dB) = (d1, Dijkstra([e2], hv, adj));
        }
        float L = reps.Max(r => dA.GetValueOrDefault(r));
        PieceEnd End(Dictionary<int, float> d, bool scalp)
        {
            var region = reps.Where(r => d.GetValueOrDefault(r, float.MaxValue) <= EndRegion).ToArray();
            if (region.Length == 0) region = [reps.MinBy(r => d.GetValueOrDefault(r, float.MaxValue))];
            var pos = region.Aggregate(Vector3.Zero, (a, r) => a + hv[r]) / region.Length;
            float attach = scalp ? 0 : region.Min(r => anchors.Nearest(hv[r], j => pieceOf[j] != piece.Id));
            float? body = bodyDist == null ? null : region.Min(r => bodyDist[r]);
            return new PieceEnd(pos, attach, body, scalp);
        }
        var endA = End(dA, piece.Kind == PieceKind.Rooted);
        var endB = End(dB, false);
        // Hair hangs from its upper end: a floating piece is rooted at its higher end. Only when both ends are at about
        // the same height does the better-attached end win.
        if (piece.Kind == PieceKind.Floating &&
            (MathF.Abs(endB.Pos.Z - endA.Pos.Z) >= 2f ? endB.Pos.Z > endA.Pos.Z : endB.Attach < endA.Attach))
        {
            (dA, dB) = (dB, dA); (endA, endB) = (endB, endA);
        }
        piece.EndA = endA; piece.EndB = endB;
        float straight = Vector3.Distance(endA.Pos, endB.Pos);
        piece.Tortuosity = straight < 1e-3f ? 99 : L / straight;

        // Lowest point away from both ends.
        var mid = reps.Where(r => dA.GetValueOrDefault(r) > 0.2f * L && dB.GetValueOrDefault(r) > 0.2f * L).ToArray();
        int lo = mid.Length > 0 ? mid.MinBy(r => hv[r].Z) : -1;
        bool uShape = lo >= 0 && L > 6f && hv[lo].Z < MathF.Min(endA.Pos.Z, endB.Pos.Z) - FoldDrop;
        bool bothAttached = endA.Attach <= FoldAttach && endB.Attach <= FoldAttach;
        float drop = lo >= 0 ? MathF.Min(endA.Pos.Z, endB.Pos.Z) - hv[lo].Z : 0;
        // How much of each arm hangs straight down: about 1 for a strip hanging in a U from two attachments,
        // well under 1 for a curl whose tip turns back up.
        float armDrop = L > 0 ? drop / (L / 2) : 0;
        piece.ArmDrop = armDrop;
        // Both ends near the top of the piece: it hangs from two attachments. A curl's free tip ends part-way down.
        float zTop = reps.Max(r => hv[r].Z), zBottom = reps.Min(r => hv[r].Z);
        float endHeight = zTop - zBottom < 1e-3f ? 1 : (MathF.Min(endA.Pos.Z, endB.Pos.Z) - zBottom) / (zTop - zBottom);
        piece.EndHeight = endHeight;

        var dAf = dA; var dBf = dB;
        Func<int, float> sA = i => dAf.GetValueOrDefault(rep[i]);
        if (uShape && bothAttached && endHeight >= FoldEndHeight)
        {
            piece.Shape = PieceShape.Fold;
            piece.Reason = $"fold: U-shaped (lowest point {drop:0.0} below both ends; lower end at {endHeight:P0} of the piece's height >= {FoldEndHeight:P0}) and both ends attached " +
                           $"(A {endA.Attach:0.00}, B {endB.Attach:0.00} <= {FoldAttach}); cut at the lowest point, each half rooted at its own end";
            float cut = dA[lo] - dB[lo];
            foreach (int i in m) foldCut[i] = MathF.Abs(dAf.GetValueOrDefault(rep[i]) - dBf.GetValueOrDefault(rep[i]) - cut) / 2;
            var a = m.Where(i => dAf.GetValueOrDefault(rep[i]) - dBf.GetValueOrDefault(rep[i]) <= cut).ToArray();
            var b = m.Where(i => dAf.GetValueOrDefault(rep[i]) - dBf.GetValueOrDefault(rep[i]) > cut).ToArray();
            return [("A", a, sA), ("B", b, i => dBf.GetValueOrDefault(rep[i]))];
        }
        if (uShape)
        {
            piece.Shape = PieceShape.Curl;
            piece.Reason = bothAttached
                ? $"curl: U-shaped but the far end stops part-way up (at {endHeight:P0} of the piece's height < {FoldEndHeight:P0}: a tip turning back up, not a second attachment); one root, arc length along the curve"
                : $"curl: U-shaped (dip {drop:0.0}) but the far end is free (attach {endB.Attach:0.00} > {FoldAttach}); one root, arc length along the curve";
        }
        else if (piece.Tortuosity >= CurlTortuosity)
        {
            piece.Shape = PieceShape.Curl;
            piece.Reason = $"curl: path {L:0.0} / ends {straight:0.0} = {piece.Tortuosity:0.00} >= {CurlTortuosity}; one root, arc length along the curve";
        }
        else
        {
            piece.Shape = PieceShape.Strand;
            piece.Reason = $"strand: one root, nearly straight (tortuosity {piece.Tortuosity:0.00})";
        }
        piece.Reason += piece.Kind == PieceKind.Rooted ? "; root: scalp" : $"; root: end attached at {endA.Attach:0.00}";
        return [("", m, sA)];
    }

    /// <summary>Geodesic distances over the welded graph from the given welded vertices.</summary>
    public static Dictionary<int, float> Dijkstra(IEnumerable<int> sources, Vector3[] v, List<int>[] adj)
    {
        var dist = new Dictionary<int, float>();
        var pq = new PriorityQueue<int, float>();
        foreach (int s0 in sources) { dist[s0] = 0; pq.Enqueue(s0, 0); }
        while (pq.TryDequeue(out int a, out float d))
        {
            if (d > dist[a]) continue;
            foreach (int b in adj[a])
            {
                float nd = d + Vector3.Distance(v[a], v[b]);
                if (nd < dist.GetValueOrDefault(b, float.MaxValue)) { dist[b] = nd; pq.Enqueue(b, nd); }
            }
        }
        return dist;
    }

    private static void TrackCards(HairPiece piece, string half, int[] verts, Func<int, float> sOf, Vector3[] hv, int[] rep,
        List<int>[] adj, List<HairCard> cards, int[] cardOf, Dictionary<int, Func<int, float>> sMap)
    {
        if (verts.Length == 0) return;
        var band = new Dictionary<int, int>(); // rep -> band
        foreach (int i in verts) band[rep[i]] = (int)MathF.Floor(sOf(i) / Band);
        int maxBand = band.Values.Max();

        // Cross-sections: connected parts of each band.
        var section = new Dictionary<int, int>(); // rep -> section id
        var sectionBand = new List<int>();
        var sectionSize = new List<int>();
        foreach (var r in band.Keys.OrderBy(r => band[r]).ThenBy(r => r))
        {
            if (section.ContainsKey(r)) continue;
            int sid = sectionBand.Count, b = band[r], size = 0;
            sectionBand.Add(b);
            var st = new Stack<int>(); st.Push(r); section[r] = sid;
            while (st.Count > 0)
            {
                int a = st.Pop(); size++;
                foreach (int x in adj[a]) if (band.TryGetValue(x, out int bx) && bx == b && !section.ContainsKey(x)) { section[x] = sid; st.Push(x); }
            }
            sectionSize.Add(size);
        }
        var perBand = Enumerable.Range(0, maxBand + 1).Select(b => Enumerable.Range(0, sectionBand.Count).Where(s => sectionBand[s] == b).ToList()).ToArray();
        piece.MaxCrossSections = Math.Max(piece.MaxCrossSections, perBand.Max(l => l.Count(s => sectionSize[s] >= 3)));

        // Links to the nearest higher band reached by an edge (long edges can skip bands on low-poly strips).
        var parents = Enumerable.Range(0, sectionBand.Count).Select(_ => new HashSet<int>()).ToArray();
        var children = Enumerable.Range(0, sectionBand.Count).Select(_ => new HashSet<int>()).ToArray();
        var up = Enumerable.Range(0, sectionBand.Count).Select(_ => new HashSet<int>()).ToArray();
        foreach (var (r, s) in section)
            foreach (int x in adj[r])
                if (section.TryGetValue(x, out int sx) && sectionBand[sx] < sectionBand[s]) up[s].Add(sx);
        for (int s = 0; s < up.Length; s++)
        {
            if (up[s].Count == 0) continue;
            int top = up[s].Max(x => sectionBand[x]);
            foreach (int sx in up[s].Where(x => sectionBand[x] == top)) { parents[s].Add(sx); children[sx].Add(s); }
        }

        // Sweep down: a section continues its parent's card unless the parent splits or several parents merge.
        var cardOfSection = new int[sectionBand.Count];
        var local = new List<(int Parent, int First, int Last, List<int> Sections)>();
        foreach (var list in perBand)
            foreach (int s in list)
            {
                // The biggest child continues its parent's card, and so do small side slivers (under 30% of it);
                // a real split starts a new card whose parent is the card it split from.
                int c;
                int P = parents[s].Count == 0 ? -1 : parents[s].OrderByDescending(p => sectionSize[p]).First();
                int biggest = P < 0 ? -1 : children[P].MaxBy(x => sectionSize[x]);
                if (P >= 0 && (s == biggest || sectionSize[s] < 0.3f * sectionSize[biggest])) c = cardOfSection[P];
                else
                {
                    local.Add((P < 0 ? -1 : cardOfSection[P], sectionBand[s], sectionBand[s], []));
                    c = local.Count - 1;
                }
                cardOfSection[s] = c;
                var e = local[c];
                local[c] = (e.Parent, e.First, sectionBand[s], e.Sections);
                local[c].Sections.Add(s);
            }

        // Short runs (splits that rejoin, slivers) fold into their parent, or their biggest child at the top.
        var target = Enumerable.Range(0, local.Count).ToArray();
        int Find(int c) { while (target[c] != c) c = target[c]; return c; }
        for (int c = 0; c < local.Count; c++)
        {
            int bands = local[c].Last - local[c].First + 1;
            int size = local[c].Sections.Sum(s => sectionSize[s]);
            if (bands >= MinCardBands && size >= 6) continue;
            if (local[c].Parent >= 0) target[c] = Find(local[c].Parent);
            else
            {
                int child = Enumerable.Range(0, local.Count).Where(k => k != c && local[k].Parent == c)
                    .OrderByDescending(k => local[k].Sections.Sum(s => sectionSize[s])).DefaultIfEmpty(-1).First();
                if (child >= 0) { target[c] = child; local[child] = (-1, local[c].First, local[child].Last, local[child].Sections); }
            }
        }

        // Remaining slivers (too short or too small) join the neighbouring card they share most edges with.
        var sectionsOf = new Dictionary<int, List<int>>();
        for (int c = 0; c < local.Count; c++) { int f = Find(c); if (!sectionsOf.TryGetValue(f, out var l)) sectionsOf[f] = l = []; l.AddRange(local[c].Sections); }
        var sectionRoot = new int[sectionBand.Count];
        for (int pass = 0; pass < 4; pass++)
        {
            foreach (var (f, ss) in sectionsOf) foreach (int x in ss) sectionRoot[x] = f;
            bool changed = false;
            foreach (var (f, ss) in sectionsOf.ToList())
            {
                if (Find(f) != f) continue;
                int bands = ss.Max(x => sectionBand[x]) - ss.Min(x => sectionBand[x]) + 1;
                if (sectionsOf.Count(kv => Find(kv.Key) == kv.Key) <= 1 || (bands >= MinCardBands && ss.Sum(x => sectionSize[x]) >= 6)) continue;
                var set = ss.ToHashSet();
                var votes = new Dictionary<int, int>();
                foreach (var (r, sx) in section)
                    if (set.Contains(sx))
                        foreach (int y in adj[r])
                            if (section.TryGetValue(y, out int sy) && !set.Contains(sy)) { int o = Find(sectionRoot[sy]); if (o != f) votes[o] = votes.GetValueOrDefault(o) + 1; }
                if (votes.Count == 0) continue;
                int to = votes.MaxBy(kv => kv.Value).Key;
                target[f] = to; sectionsOf[to].AddRange(ss); sectionsOf.Remove(f); changed = true;
            }
            if (!changed) break;
        }

        var idOf = new Dictionary<int, int>();
        foreach (int c in Enumerable.Range(0, local.Count).Select(Find).Distinct().OrderBy(c => local[c].First).ThenBy(c => c))
        {
            var card = new HairCard { Id = cards.Count, PieceId = piece.Id, Half = half, Verts = [], FirstBand = local[c].First, LastBand = local[c].Last };
            idOf[c] = card.Id; cards.Add(card); piece.Cards.Add(card.Id);
        }
        foreach (int c in idOf.Keys)
        {
            int par = local[c].Parent;
            while (par >= 0 && Find(par) == c) par = local[par].Parent;
            if (par >= 0) cards[idOf[c]].ParentCard = idOf[Find(par)];
        }
        var members = idOf.Values.ToDictionary(id => id, _ => new List<int>());
        foreach (int i in verts)
        {
            int id = idOf[Find(cardOfSection[section[rep[i]]])];
            members[id].Add(i); cardOf[i] = id;
        }
        foreach (var (id, list) in members)
        {
            cards[id].Verts = list.ToArray();
            cards[id].FirstBand = list.Min(i => (int)MathF.Floor(sOf(i) / Band));
            cards[id].LastBand = list.Max(i => (int)MathF.Floor(sOf(i) / Band));
        }
        foreach (var c in idOf.Values) sMap[c] = sOf;
    }

    private static void Describe(HairCard c, Vector3[] hv, Func<int, float> sOf)
    {
        var bands = c.Verts.GroupBy(i => (int)MathF.Floor(sOf(i) / Band)).OrderBy(g => g.Key).Select(g => g.ToArray()).ToList();
        var widths = bands.Select(b => Extent(b.Select(i => hv[i]).ToArray())).OrderBy(w => w).ToList();
        c.Width = widths.Count == 0 ? 0 : widths[widths.Count / 2];
        c.S0 = c.Verts.Min(sOf);
        c.Length = c.Verts.Max(sOf) - c.S0;
        c.Wisp = c.Width < WispWidth || c.Verts.Length < WispVerts;
        c.Wide = c.Width >= WideCard;

        var center = Smooth(bands.Select(b => b.Aggregate(Vector3.Zero, (a, i) => a + hv[i]) / b.Length).ToArray());
        if (!c.Wide) { c.Lines.Add(center); return; }
        var thirds = new List<Vector3>[] { [], [], [] };
        Vector3? prevAxis = null;
        foreach (var b in bands)
        {
            var pts = b.Select(i => hv[i]).ToArray();
            var (p, q) = FarthestPair(pts);
            if (prevAxis is { } pa && Vector3.Dot(q - p, pa) < 0) (p, q) = (q, p);
            var axis = q - p;
            prevAxis = axis;
            float len2 = axis.LengthSquared();
            if (len2 < 1e-6f) { foreach (var t in thirds) t.Add(pts.Aggregate(Vector3.Zero, (a, x) => a + x) / pts.Length); continue; }
            var groups = pts.GroupBy(x => Math.Clamp((int)(Vector3.Dot(x - p, axis) / len2 * 3), 0, 2)).ToDictionary(g => g.Key, g => g.ToArray());
            for (int k = 0; k < 3; k++)
                if (groups.TryGetValue(k, out var g)) thirds[k].Add(g.Aggregate(Vector3.Zero, (a, x) => a + x) / g.Length);
        }
        foreach (var t in thirds) if (t.Count >= 2) c.Lines.Add(Smooth(t.ToArray()));
        if (c.Lines.Count == 0) c.Lines.Add(center);
    }

    /// <summary>For floating cards and wisps: the nearest line of a non-wisp card in another piece, or another card in the same piece.</summary>
    private static void ProposeAttachments(List<HairCard> cards, List<HairPiece> pieces, Vector3[] hv)
    {
        var anchors = cards.Where(c => !c.Wisp && c.Lines.Count > 0).ToList();
        foreach (var c in cards)
        {
            if (c.Lines.Count == 0) continue;
            bool floating = pieces[c.PieceId].Kind == PieceKind.Floating && c.ParentCard == null;
            if (!c.Wisp && !floating) continue;
            var root = c.Lines[0][0];
            var best = anchors.Where(a => a.Id != c.Id && a.PieceId != c.PieceId)
                .Select(a => (a.Id, D: a.Lines.SelectMany(l => l).Min(p => Vector3.Distance(p, root))))
                .DefaultIfEmpty((Id: -1, D: float.MaxValue)).MinBy(x => x.D);
            if (best.Item1 >= 0) { c.ProposedAttach = best.Item1; c.AttachDistance = best.D; }
        }
    }

    public static int[] Weld(Vector3[] v)
    {
        var rep = new int[v.Length];
        var weld = new Dictionary<(int, int, int), int>();
        for (int i = 0; i < v.Length; i++)
        {
            var key = ((int)MathF.Round(v[i].X * 50), (int)MathF.Round(v[i].Y * 50), (int)MathF.Round(v[i].Z * 50));
            if (!weld.TryGetValue(key, out int r)) weld[key] = r = i;
            rep[i] = r;
        }
        return rep;
    }

    private static float Extent(Vector3[] pts)
    {
        if (pts.Length < 2) return 0;
        var (p, q) = FarthestPair(pts);
        return Vector3.Distance(p, q);
    }

    /// <summary>Approximate farthest pair: two sweeps from an arbitrary point.</summary>
    private static (Vector3, Vector3) FarthestPair(Vector3[] pts)
    {
        var a = pts.MaxBy(x => Vector3.DistanceSquared(x, pts[0]));
        var b = pts.MaxBy(x => Vector3.DistanceSquared(x, a));
        return (a, b);
    }

    private static Vector3[] Smooth(Vector3[] p)
    {
        if (p.Length < 3) return p;
        var r = new Vector3[p.Length];
        r[0] = p[0]; r[^1] = p[^1];
        for (int i = 1; i < p.Length - 1; i++) r[i] = (p[i - 1] + p[i] + p[i + 1]) / 3;
        return r;
    }
}

/// <summary>Uniform grid for nearest-point queries with a filter.</summary>
internal sealed class PointGrid
{
    private readonly Vector3[] _v;
    private readonly float _cell;
    private readonly Dictionary<(int, int, int), List<int>> _cells = new();

    public PointGrid(Vector3[] v, IEnumerable<int> ids, float cell)
    {
        _v = v; _cell = cell;
        foreach (int i in ids)
        {
            var k = Key(v[i]);
            if (!_cells.TryGetValue(k, out var l)) _cells[k] = l = [];
            l.Add(i);
        }
    }

    private (int, int, int) Key(Vector3 p) => ((int)MathF.Floor(p.X / _cell), (int)MathF.Floor(p.Y / _cell), (int)MathF.Floor(p.Z / _cell));

    /// <summary>Index of the nearest point within <paramref name="maxRings"/> cells, or -1.</summary>
    public int NearestIndex(Vector3 p, int maxRings = 4)
    {
        var (x, y, z) = Key(p);
        float best = float.MaxValue; int bi = -1;
        for (int r = 0; r <= maxRings; r++)
        {
            for (int i = -r; i <= r; i++)
                for (int j = -r; j <= r; j++)
                    for (int k = -r; k <= r; k++)
                    {
                        if (Math.Max(Math.Abs(i), Math.Max(Math.Abs(j), Math.Abs(k))) != r) continue;
                        if (!_cells.TryGetValue((x + i, y + j, z + k), out var l)) continue;
                        foreach (int q in l) { float d = Vector3.DistanceSquared(p, _v[q]); if (d < best) { best = d; bi = q; } }
                    }
            if (bi >= 0 && MathF.Sqrt(best) <= r * _cell) break;
        }
        return bi;
    }

    /// <summary>Distance to the nearest accepted point, searching up to <paramref name="maxRings"/> cells out; float.MaxValue if none.</summary>
    public float Nearest(Vector3 p, Func<int, bool> accept, int maxRings = 4)
    {
        var (x, y, z) = Key(p);
        float best = float.MaxValue;
        for (int r = 0; r <= maxRings; r++)
        {
            for (int i = -r; i <= r; i++)
                for (int j = -r; j <= r; j++)
                    for (int k = -r; k <= r; k++)
                    {
                        if (Math.Max(Math.Abs(i), Math.Max(Math.Abs(j), Math.Abs(k))) != r) continue;
                        if (!_cells.TryGetValue((x + i, y + j, z + k), out var l)) continue;
                        foreach (int q in l) if (accept(q)) { float d = Vector3.Distance(p, _v[q]); if (d < best) best = d; }
                    }
            if (best <= r * _cell) break;
        }
        return best;
    }
}
