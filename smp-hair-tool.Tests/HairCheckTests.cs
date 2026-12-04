using SmpHairTool;
using Xunit;

/// <summary>
/// Inspect converted hairs, on real output from the build before the Bailey/Alexia/Amara fixes (test-fixtures\inspect-old next to
/// the solution; local data converted from KS Hairdos, never in the repository or the package): the known bad hairs are
/// flagged, the known good ones are not. Without the folder (a fresh clone) these tests are reported as skipped.
/// </summary>
public class HairCheckTests
{
    /// <summary>The fixture folder, or null when it is not on this machine.</summary>
    internal static string? FixtureOrNull()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string f = Path.Combine(d.FullName, "test-fixtures", "inspect-old");
            if (Directory.Exists(f)) return f;
        }
        return null;
    }

    private static readonly Lazy<List<HairCheckResult>> Results = new(() =>
        HairCheck.Run(FixtureOrNull() ?? throw new DirectoryNotFoundException("test-fixtures\\inspect-old not found"), 4));

    private static HairCheckResult Of(string name) =>
        Results.Value.Single(r => Path.GetFileName(r.Nif).Equals(name + ".nif", StringComparison.OrdinalIgnoreCase));

    [FixtureTheory]
    [InlineData("Bailey", "1 inside head")]
    [InlineData("Alexia", "3 below neck")]
    [InlineData("AmaraDreads", "4 far piece")]
    public void KnownBadHair_IsAProblem(string hair, string check)
    {
        var r = Of(hair);
        Assert.Equal("Problem", r.Severity);
        Assert.Contains(r.Findings, f => f.Check == check && f.Severity == "Problem");
    }

    [FixtureTheory]
    [InlineData("Apple")]
    [InlineData("Atlantic")]
    [InlineData("Angels")]
    [InlineData("Abracadabra")]
    public void KnownGoodHair_HasNoProblem(string hair)
    {
        var r = Of(hair);
        Assert.Null(r.Error);
        // The fixtures predate the chain-root and one-XML rules (see the test below): those two checks are left out here.
        Assert.DoesNotContain(r.Findings, f => f.Severity == "Problem" && f.Check != "6 dynamic root" && f.Check != "7 two xmls");
    }

    [FixtureFact]
    public void OldBuild_IsFlaggedForDynamicChainRoots()
    {
        Assert.Contains(Results.Value, r => r.Findings.Any(f => f.Check == "6 dynamic root" && f.Severity == "Problem"));
    }

    [FixtureFact]
    public void HairlineWithItsOwnXml_IsFlagged()
    {
        // A copy of a fixture hair as its own "Hl" hairline, with an XML of its own that declares the same bones.
        string tmp = Path.Combine(Path.GetTempPath(), "hairchecktest-" + Guid.NewGuid().ToString("N"));
        string dir = Path.Combine(tmp, "meshes", "KS Hairdo's");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "XML"));
            string src = Path.Combine(FixtureOrNull()!, "meshes", "KS Hairdo's");
            foreach (var n in new[] { "Apple", "AppleHl" })
            {
                File.Copy(Path.Combine(src, "Apple.nif"), Path.Combine(dir, n + ".nif"));
                File.Copy(Path.Combine(src, "XML", "Apple.xml"), Path.Combine(dir, "XML", n + ".xml"));
            }
            var r = HairCheck.Run(tmp, 1).Single();
            Assert.Equal("Apple.nif", Path.GetFileName(r.Nif));
            Assert.Contains(r.Findings, f => f.Check == "7 two xmls" && f.Severity == "Problem");
        }
        finally { try { Directory.Delete(tmp, true); } catch (IOException) { } }
    }

    [FixtureFact]
    public void ResultsAreWorstFirst()
    {
        var ranks = Results.Value.Select(r => HairCheck.Rank(r.Severity)).ToList();
        Assert.Equal(ranks.OrderBy(x => x).ToList(), ranks);
        Assert.Equal(7, Results.Value.Count);
    }
}

/// <summary>Reported as skipped (not passed) where the local fixture folder is missing.</summary>
public sealed class FixtureFactAttribute : FactAttribute
{
    public FixtureFactAttribute() { if (HairCheckTests.FixtureOrNull() == null) Skip = "test-fixtures\\inspect-old (local converted KS meshes) not present"; }
}

public sealed class FixtureTheoryAttribute : TheoryAttribute
{
    public FixtureTheoryAttribute() { if (HairCheckTests.FixtureOrNull() == null) Skip = "test-fixtures\\inspect-old (local converted KS meshes) not present"; }
}
