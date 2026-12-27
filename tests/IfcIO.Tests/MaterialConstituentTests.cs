using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class MaterialConstituentTests
{
    private static IfcModel WindowModel(IfcSchema schema, out IfcMaterialConstituentSet set)
    {
        var model = IfcModel.Create("Windows", schema);
        set = new IfcMaterialConstituentSet { Name = "Window materials", Description = "Frame and glazing" };
        set.Constituents.Add(new IfcMaterialConstituent
        {
            Name = "Frame", Material = new IfcMaterial { Name = "Aluminium" }, Fraction = 0.3, Category = "Framing",
        });
        set.Constituents.Add(new IfcMaterialConstituent
        {
            Name = "Glazing", Material = new IfcMaterial { Name = "Glass" }, Fraction = 0.7, Category = "Glazing",
        });
        foreach (var name in new[] { "Window A", "Window B" })
            model.AddExtrudedRectangle(name, 1200, 100, 1500, ifcType: "IFCWINDOW").MaterialConstituentSet = set;
        return model;
    }

    [Fact]
    public void SaveAndOpen_Ifc4_KeepsAConstituentSet()
    {
        string saved = WindowModel(IfcSchema.Ifc4, out _).ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        Assert.Equal(3, Assert.Single(step.OfType("IFCMATERIALCONSTITUENTSET")).Arguments.Count);
        Assert.All(step.OfType("IFCMATERIALCONSTITUENT"), c => Assert.Equal(5, c.Arguments.Count));

        var reopened = IfcModel.Open(new StringReader(saved));
        var a = Assert.Single(reopened.AllElements, e => e.Name == "Window A").MaterialConstituentSet!;
        Assert.Same(a, Assert.Single(reopened.AllElements, e => e.Name == "Window B").MaterialConstituentSet);
        Assert.Equal(("Window materials", "Frame and glazing"), (a.Name, a.Description));
        Assert.Equal(
            [("Frame", "Aluminium", 0.3, "Framing"), ("Glazing", "Glass", 0.7, "Glazing")],
            a.Constituents.Select(c => (c.Name, c.Material.Name, c.Fraction, c.Category)).ToArray());
    }

    // IFC2X3 has no constituents: the materials are written as a list, and read back without names or fractions
    [Fact]
    public void SaveAndOpen_Ifc2x3_WritesTheMaterialsAsAList()
    {
        string saved = WindowModel(IfcSchema.Ifc2x3, out _).ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        Assert.Empty(step.OfType("IFCMATERIALCONSTITUENTSET"));
        Assert.Equal(2, Assert.Single(step.OfType("IFCMATERIALLIST")).GetRefList(0).Count);

        var reopened = IfcModel.Open(new StringReader(saved));
        var set = Assert.Single(reopened.AllElements, e => e.Name == "Window A").MaterialConstituentSet!;
        Assert.Equal(["Aluminium", "Glass"], set.Constituents.Select(c => c.Material.Name).ToArray());
        Assert.All(set.Constituents, c => Assert.Null(c.Fraction));
    }

    [Fact]
    public void Save_AConstituentSetTakesThePlaceOfASingleMaterial()
    {
        var model = WindowModel(IfcSchema.Ifc4, out _);
        model.AllElements.First().Material = new IfcMaterial { Name = "Ignored" };
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        Assert.Equal(2, step.OfType("IFCRELASSOCIATESMATERIAL").Count());
        Assert.DoesNotContain(step.OfType("IFCMATERIAL"), m => m.GetString(0) == "Ignored");
    }
}
