using System.Xml.Linq;

namespace SmpHairTool;

/// <summary>
/// Targeted fix for Inspect's "5 sag" finding: a short-hair hair whose chains have no spring back to their shape. The links of its
/// XML get the stiffness and the smaller swing that the converter gives short hair it converts today (KS's short hairs: 50, 0.1-0.2).
/// Only the chain links change (constraint defaults without linear freedom); bundle links, colliders and bones are left alone.
/// </summary>
internal static class SagFix
{
    /// <summary>Adds the spring to the XML in place. Returns false when there was nothing to change.</summary>
    public static bool Apply(string xmlPath)
    {
        var doc = XDocument.Load(xmlPath, LoadOptions.PreserveWhitespace);
        bool changed = false;
        foreach (var d in doc.Root?.Elements("generic-constraint-default") ?? [])
        {
            float Get(string e) => (float)d.Element(e)!.Attribute("x")!;
            if (Get("linearUpperLimit") != 0) continue; // a bundle link: left alone
            float swing = MathF.Min(Get("angularUpperLimit"), ProcXml.HoldSwing);
            float side = MathF.Min((float)d.Element("angularUpperLimit")!.Attribute("y")!, ProcXml.HoldSwing * 0.6f);
            float twist = MathF.Min((float)d.Element("angularUpperLimit")!.Attribute("z")!, ProcXml.HoldSwing);
            Set(d, "angularUpperLimit", swing, side, twist);
            Set(d, "angularLowerLimit", -swing, -side, -twist);
            Set(d, "angularStiffness", ProcXml.HoldStiffness, ProcXml.HoldStiffness, ProcXml.HoldStiffness);
            changed = true;
        }
        if (changed) doc.Save(xmlPath);
        return changed;
    }

    private static void Set(XElement d, string name, float x, float y, float z)
    {
        var e = d.Element(name)!;
        string F(float v) => v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        e.SetAttributeValue("x", F(x)); e.SetAttributeValue("y", F(y)); e.SetAttributeValue("z", F(z));
    }
}
