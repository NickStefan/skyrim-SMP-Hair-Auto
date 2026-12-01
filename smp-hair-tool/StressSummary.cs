using System.Text.Json.Serialization;

namespace SmpHairTool;

/// <summary>Stress test outcome for one rigged shape, as written to the convert report and reports\stress-&lt;hair&gt;.json.</summary>
internal sealed class StressSummary
{
    public string Nif { get; set; } = "";
    public string Shape { get; set; } = "";
    /// <summary>PASS, PARTIAL (some lines fell back to a simpler rig), FAIL (not written) or SKIPPED.</summary>
    public string Status { get; set; } = "";
    public int Rounds { get; set; }
    public int Chains { get; set; }
    public int Bones { get; set; }
    public float RigidSharePct { get; set; }
    /// <summary>Number of local fallbacks (tightened links + lines with reduced weight).</summary>
    public int Fallbacks { get; set; }
    /// <summary>Every fallback with the check, value and pose that triggered it, round by round.</summary>
    public List<string> History { get; set; } = [];
    public bool StoppedAtFloor { get; set; }
    public int ContactChains { get; set; }
    [JsonIgnore] public Liveliness? Floor { get; set; }
    [JsonIgnore] public Liveliness? Reference { get; set; }
    public object? LivelinessFloor => Floor;
    public object? KsMedianSameLength => Reference;
    /// <summary>Every proposed line: piece, card, fallback, and whether it has bones in the final rig.</summary>
    public List<object> Lines { get; set; } = [];
    [JsonIgnore] public StressReport? FirstRound { get; set; }
    [JsonIgnore] public StressReport? Final { get; set; }

    public object? FirstRoundReport => FirstRound == null ? null : Describe(FirstRound);
    public object? FinalReport => Final == null ? null : Describe(Final);

    public StressSummary Named(string nif) { Nif = nif; return this; }

    private static object Describe(StressReport r) => new
    {
        r.Status,
        MaxStretch = MathF.Round(r.MaxStretch, 3),
        r.MaxStretchPose,
        MinStretch = MathF.Round(r.MinStretch, 3),
        WispDetachment = MathF.Round(r.WispDetachment, 3),
        RestPenetrationPct = MathF.Round(r.RestPenetrationPct * 100, 2),
        PosedPenetrationPct = MathF.Round(r.PosedPenetrationPct * 100, 2),
        r.PosedPenetrationPose,
        TrappedRootsIdleArms = r.TrappedRootsIdle,
        IdleArmsInsideByPiece = r.IdleArmsInsideByPiece.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key.ToString(), kv => kv.Value),
        IdleArmsRootShare = r.IdleArmsRootShare.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key.ToString(), kv => kv.Value),
        Failures = r.Failures.Select(f => new { f.Line, f.Joint, f.Check, f.Pose, Value = MathF.Round(f.Value, 3) }),
        Liveliness = new { PhysicsShare = MathF.Round(r.PhysicsShare, 3), MeanPhysics = MathF.Round(r.MeanPhysics, 3), MeanTravel = MathF.Round(r.MeanTravel, 3), TipTravel = MathF.Round(r.TipTravel, 3), Length = MathF.Round(r.Length, 1) },
        r.Warnings,
        r.Poses,
    };
}

/// <summary>Liveliness of a rig, and the floor a hair may not drop below, from KS's hand-made SMP hairs of similar length.</summary>
internal sealed record Liveliness(string LengthClass, float TipTravel, float MeanPhysics)
{
    /// <summary>A hair's fallbacks stop before it moves less than this share of KS's median for its length.</summary>
    public const float FloorFraction = 0.6f;
    private const float KsShortTip = 1.729f, KsShortPhys = 0.236f, KsMediumTip = 3.462f, KsMediumPhys = 0.363f, KsLongTip = 5.639f, KsLongPhys = 0.397f;

    // Median over KS Hairdos - HDT SMP (same poses, same metrics), by length class: see reports\ks-liveliness.txt.
    private static readonly Dictionary<string, (float Tip, float Phys)> Ks = new()
    {
        ["short (<20)"] = (KsShortTip, KsShortPhys),
        ["medium (20-40)"] = (KsMediumTip, KsMediumPhys),
        ["long (40+)"] = (KsLongTip, KsLongPhys),
    };

    public static string Class(float length) => length < 20 ? "short (<20)" : length < 40 ? "medium (20-40)" : "long (40+)";
    public static Liveliness KsMedian(float length) { var c = Class(length); return new(c, Ks[c].Tip, Ks[c].Phys); }
    public static Liveliness Floor(float length) { var m = KsMedian(length); return new(m.LengthClass, m.TipTravel * FloorFraction, m.MeanPhysics * FloorFraction); }
    public static bool Below(StressReport r, Liveliness floor) => r.TipTravel < floor.TipTravel || r.MeanPhysics < floor.MeanPhysics;
}
