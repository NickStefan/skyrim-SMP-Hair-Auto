using System.Numerics;
using System.Xml.Linq;
using SmpHairTool;
using Xunit;

/// <summary>The first bone of every chain is kinematic (declared before bone-default) and has no constraint of its own,
/// except a chain that hangs from Spine2. Found in game: a dynamic rope root tied to the head flies off after a reset.</summary>
public class ChainRootTests
{
    private static HairChain Chain(string name, string? attach) => new()
    {
        Bones = [name + " 1", name + " 2", name + " 3"],
        Joints = [new(0, 0, 0), new(0, 0, -3), new(0, 0, -6)],
        JointT = [0, 3, 6], Segment = 3, CenterDeg = 0, AttachBone = attach,
    };

    [Fact]
    public void EveryChainRootIsKinematic_ExceptOneHungFromSpine2()
    {
        var chains = new List<HairChain>
        {
            Chain("Back", null),
            Chain("Rope A", "NPC Head [Head]"),
            Chain("Rope B", "Back 2"),
            Chain("Rope S", RegionRigger.Spine2),
        };
        var doc = ProcXml.Build(chains, ["hair"], [], [], "test");
        var root = doc.Root!;
        var names = root.Elements().Where(e => e.Name == "bone" || e.Name == "bone-default").ToList();
        int def = names.FindIndex(e => e.Name == "bone-default");
        var kin = names.Take(def).Select(e => (string)e.Attribute("name")!).ToHashSet();
        Assert.Contains("Back 1", kin);
        Assert.Contains("Rope A 1", kin);
        Assert.Contains("Rope B 1", kin);
        Assert.DoesNotContain("Rope S 1", kin);
        var bodiesA = root.Descendants("generic-constraint").Select(c => (string)c.Attribute("bodyA")!).ToHashSet();
        Assert.DoesNotContain("Rope A 1", bodiesA);
        Assert.DoesNotContain("Rope B 1", bodiesA);
        Assert.Contains("Rope S 1", bodiesA);
        Assert.Contains("Rope A 2", bodiesA);
    }
}
