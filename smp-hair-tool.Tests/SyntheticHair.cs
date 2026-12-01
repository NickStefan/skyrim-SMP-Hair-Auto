using System.Numerics;

namespace SmpHairTool.Tests;

/// <summary>Builds small hair-like meshes in NPC Head space (z up, +y front, scalp seeds at z >= 4).</summary>
internal sealed class SyntheticHair
{
    public List<Vector3> Verts { get; } = [];
    public List<int> Tris { get; } = [];

    /// <summary>
    /// Adds a ribbon along a polyline: <paramref name="across"/> vertices across its width, a row every
    /// <paramref name="step"/> units of arc length. Returns the vertex range it added.
    /// </summary>
    public Range Ribbon(Vector3[] path, float width, Vector3 side, int across = 3, float step = 0.5f)
    {
        int first = Verts.Count;
        var pts = Resample(path, step);
        side = Vector3.Normalize(side);
        for (int i = 0; i < pts.Count; i++)
            for (int k = 0; k < across; k++)
                Verts.Add(pts[i] + side * (width * (k / (float)(across - 1) - 0.5f)));
        for (int i = 0; i + 1 < pts.Count; i++)
            for (int k = 0; k + 1 < across; k++)
            {
                int a = first + i * across + k, b = a + 1, c = a + across, d = c + 1;
                Tris.AddRange([a, c, b, b, c, d]);
            }
        return first..Verts.Count;
    }

    public (Vector3[] V, int[] T) Build() => (Verts.ToArray(), Tris.ToArray());

    private static List<Vector3> Resample(Vector3[] path, float step)
    {
        var res = new List<Vector3> { path[0] };
        float carry = 0;
        for (int i = 1; i < path.Length; i++)
        {
            var a = path[i - 1]; var b = path[i];
            float len = Vector3.Distance(a, b), t = step - carry;
            while (t <= len) { res.Add(Vector3.Lerp(a, b, t / len)); t += step; }
            carry = len - (t - step);
        }
        if (Vector3.Distance(res[^1], path[^1]) > 1e-3f) res.Add(path[^1]);
        return res;
    }

    /// <summary>Points on a straight segment.</summary>
    public static Vector3[] Line(Vector3 a, Vector3 b) => [a, b];

    /// <summary>A U: down from <paramref name="a"/> to <paramref name="bottom"/> height, then back up to <paramref name="b"/>.</summary>
    public static Vector3[] U(Vector3 a, Vector3 b, float bottom, int n = 24)
    {
        var pts = new Vector3[n + 1];
        for (int i = 0; i <= n; i++)
        {
            float t = i / (float)n;
            var p = Vector3.Lerp(a, b, t);
            p.Z = Lerp(a.Z, b.Z, t) - (Lerp(a.Z, b.Z, t) - bottom) * MathF.Sin(MathF.PI * t);
            pts[i] = p;
        }
        return pts;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
