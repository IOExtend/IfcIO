using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using IfcIO.Model;
using IfcIO.Schema;
using IfcIO.Validation.Ids;
using Xunit;

namespace IfcIO.Tests;

public class IdsValidatorTests
{
    private const string SampleIdsXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <ids xmlns="http://standards.buildingsmart.org/IDS">
          <info>
            <title>Architectural Compliance Audit</title>
            <version>1.0</version>
          </info>
          <specifications>
            <specification name="Wall Fire Rating Requirement">
              <applicability>
                <entity>
                  <name><simpleValue>IFCWALL</simpleValue></name>
                </entity>
              </applicability>
              <requirements>
                <property minOccurs="1">
                  <propertySet><simpleValue>Pset_WallCommon</simpleValue></propertySet>
                  <baseName><simpleValue>FireRating</simpleValue></baseName>
                </property>
              </requirements>
            </specification>
          </specifications>
        </ids>
        """;

    [Fact]
    public void Validate_CompliantModel_PassesWithZeroFailures()
    {
        var model = IfcModel.Create("Compliance Model", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0.0);

        var wall = new IfcElement { Id = 1, Name = "Fire Wall", IfcType = "IfcWall", GlobalId = "0a1b2c3d4e5f6g7h8i9j0k" };
        var pset = new IfcPropertySet { Name = "Pset_WallCommon" };
        pset.Add("FireRating", 60);
        wall.PropertySets.Add(pset);

        storey.Elements.Add(wall);

        var doc = XDocument.Parse(SampleIdsXml);
        var report = model.ValidateIds(doc);

        Assert.True(report.IsPassed);
        Assert.Equal(0, report.FailedSpecifications);
        Assert.Equal(1, report.PassedSpecifications);
        Assert.Empty(report.Failures);
    }

    [Fact]
    public void Validate_NonCompliantModel_DetectsMissingProperty()
    {
        var model = IfcModel.Create("Audit Target", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0.0);

        // Wall without Pset_WallCommon.FireRating
        var wall = new IfcElement { Id = 1, Name = "Non-Rated Partition", IfcType = "IfcWall", GlobalId = "1a2b3c4d5e6f7g8h9i0j1k" };
        var column = new IfcElement { Id = 2, Name = "Steel Column", IfcType = "IfcColumn", GlobalId = "2a2b3c4d5e6f7g8h9i0j2k" };

        storey.Elements.Add(wall);
        storey.Elements.Add(column);

        var doc = XDocument.Parse(SampleIdsXml);
        var report = model.ValidateIds(doc);

        Assert.False(report.IsPassed);
        Assert.Equal(1, report.FailedSpecifications);
        Assert.Single(report.Failures);

        var failure = report.Failures[0];
        Assert.Equal("Wall Fire Rating Requirement", failure.SpecificationName);
        Assert.Equal(1, failure.ElementId);
        Assert.Equal("Non-Rated Partition", failure.ElementName);
        Assert.Contains("FireRating", failure.Message);
    }

    [Fact]
    public void SaveBcf_ProducesValidBcfZipWithFailures()
    {
        var model = IfcModel.Create("Audit Target", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0.0);

        var wall = new IfcElement { Id = 101, Name = "Defective Wall", IfcType = "IfcWall", GlobalId = "3a3b3c3d3e3f3g3h3i3j3k" };
        storey.Elements.Add(wall);

        var doc = XDocument.Parse(SampleIdsXml);
        var report = model.ValidateIds(doc);

        string tempPath = Path.Combine(Path.GetTempPath(), $"ids_audit_{Guid.NewGuid():N}.bcfzip");
        try
        {
            report.SaveBcf(tempPath);

            Assert.True(File.Exists(tempPath));
            using var zip = ZipFile.OpenRead(tempPath);
            Assert.Contains(zip.Entries, e => e.FullName == "bcf.version");
            Assert.Contains(zip.Entries, e => e.FullName.EndsWith("/markup.bcf", StringComparison.Ordinal));
            Assert.Contains(zip.Entries, e => e.FullName.EndsWith("/viewpoint.bcfv", StringComparison.Ordinal));

            var markupEntry = zip.Entries.First(e => e.FullName.EndsWith("/markup.bcf", StringComparison.Ordinal));
            using var stream = markupEntry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string markupXml = reader.ReadToEnd();
            Assert.Contains("Defective Wall", markupXml);
            Assert.Contains("3a3b3c3d3e3f3g3h3i3j3k", markupXml);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static string Ids(string applicabilityAttributes, string requirements) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <ids xmlns="http://standards.buildingsmart.org/IDS">
          <info><title>Cardinality</title></info>
          <specifications>
            <specification name="Walls" ifcVersion="IFC4">
              <applicability {applicabilityAttributes}>
                <entity><name><simpleValue>IFCWALL</simpleValue></name></entity>
              </applicability>
              <requirements>
                {requirements}
              </requirements>
            </specification>
          </specifications>
        </ids>
        """;

    private static string PropertyFacet(string attributes, string baseName, string? value = null) =>
        $"<property {attributes}><propertySet><simpleValue>Foo_Bar</simpleValue></propertySet>" +
        $"<baseName><simpleValue>{baseName}</simpleValue></baseName>" +
        (value is null ? "" : $"<value><simpleValue>{value}</simpleValue></value>") + "</property>";

    private static IfcModel WallModel(Action<IfcElement>? configure = null, bool withWall = true)
    {
        var model = IfcModel.Create("Cardinality", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0.0);
        if (withWall)
        {
            var wall = new IfcElement { Id = 1, Name = "Wall", IfcType = "IfcWall", GlobalId = "0123456789abcdefghijkl" };
            var pset = new IfcPropertySet { Name = "Foo_Bar" };
            pset.Add("Foo", "Bar");
            pset.Add("Length", 1000.0);
            wall.PropertySets.Add(pset);
            configure?.Invoke(wall);
            storey.Elements.Add(wall);
        }

        storey.Elements.Add(new IfcElement { Id = 2, Name = "Slab", IfcType = "IfcSlab" });
        return model;
    }

    private static IfcIdsValidationReport Run(IfcModel model, string ids) => model.ValidateIds(XDocument.Parse(ids));

    [Theory]
    [InlineData("IFCIDENTIFIER", "'2000001'", "2000000", false)]
    [InlineData("IFCINTEGER", "2000001", "2000000", false)]
    [InlineData("IFCINTEGER", "+2000001", "02000001", true)]
    // The model is in millimetres, and IDS values are in metres
    [InlineData("IFCLENGTHMEASURE", "2000001.", "2000", true)]
    [InlineData("IFCLENGTHMEASURE", "2000001.", "2000000", false)]
    public void ImportedProperty_UsesComparisonForItsIfcType(string type, string nominal, string expected, bool passes)
    {
        var model = IfcModel.Create("Cardinality", IfcSchema.Ifc4);
        var wall = model.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        wall.GetOrCreatePropertySet("Foo_Bar").Add("Value", "placeholder");
        string step = model.ToStepString().Replace("IFCTEXT('placeholder')", $"{type}({nominal})", StringComparison.Ordinal);
        Assert.DoesNotContain("placeholder", step, StringComparison.Ordinal);
        var imported = IfcModel.Open(new StringReader(step));
        Assert.Equal("IFCWALL", Assert.Single(imported.AllElements).IfcType);
        var report = Run(imported, Ids("minOccurs=\"1\" maxOccurs=\"unbounded\"",
            PropertyFacet($"cardinality=\"required\" dataType=\"{type}\"", "Value", expected)));
        Assert.Equal(passes, report.Failures.Count == 0);
    }

    [Theory]
    [InlineData("cardinality=\"required\"", "Foo", null, true)]
    [InlineData("cardinality=\"required\"", "Missing", null, false)]
    [InlineData("cardinality=\"required\"", "Foo", "Baz", false)]
    [InlineData("", "Foo", null, true)]
    [InlineData("", "Missing", null, false)]
    [InlineData("cardinality=\"optional\"", "Foo", null, true)]
    [InlineData("cardinality=\"optional\"", "Missing", null, true)]
    [InlineData("cardinality=\"optional\"", "Missing", "Bar", true)]
    [InlineData("cardinality=\"optional\"", "Foo", "Bar", true)]
    [InlineData("cardinality=\"optional\"", "Foo", "Baz", false)]
    [InlineData("cardinality=\"prohibited\"", "Foo", null, false)]
    [InlineData("cardinality=\"prohibited\"", "Missing", null, true)]
    [InlineData("cardinality=\"prohibited\"", "Foo", "Bar", false)]
    [InlineData("cardinality=\"prohibited\"", "Foo", "Baz", true)]
    public void Validate_PropertyCardinality_FollowsIds10(string attributes, string baseName, string? value, bool passes)
    {
        var report = Run(WallModel(), Ids("maxOccurs=\"unbounded\"", PropertyFacet(attributes, baseName, value)));

        Assert.Equal(passes, report.IsPassed);
        Assert.Equal(passes ? 0 : 1, report.Failures.Count);
        Assert.All(report.Failures, f => Assert.Equal("Property", f.FacetType));
    }

    [Theory]
    [InlineData("minOccurs=\"1\"", "Missing", false)]
    [InlineData("minOccurs=\"0\"", "Missing", true)]
    [InlineData("minOccurs=\"0\"", "Foo", true)]
    [InlineData("minOccurs=\"0\" maxOccurs=\"0\"", "Foo", false)]
    public void Validate_PreIds10FacetOccurs_StillRead(string attributes, string baseName, bool passes)
    {
        var report = Run(WallModel(), Ids("maxOccurs=\"unbounded\"", PropertyFacet(attributes, baseName)));

        Assert.Equal(passes, report.IsPassed);
    }

    [Theory]
    [InlineData("required", false, false)]
    [InlineData("required", true, true)]
    [InlineData("optional", false, true)]
    [InlineData("optional", true, true)]
    [InlineData("prohibited", false, true)]
    [InlineData("prohibited", true, false)]
    public void Validate_MaterialCardinality_FollowsIds10(string cardinality, bool hasMaterial, bool passes)
    {
        var model = WallModel(w => { if (hasMaterial) w.Material = new IfcMaterial { Name = "Concrete" }; });
        var report = Run(model, Ids("maxOccurs=\"unbounded\"", $"<material cardinality=\"{cardinality}\"/>"));

        Assert.Equal(passes, report.IsPassed);
    }

    [Theory]
    [InlineData("optional", "Concrete", false)]
    [InlineData("optional", "Steel", true)]
    [InlineData("prohibited", "Steel", false)]
    [InlineData("prohibited", "Concrete", true)]
    public void Validate_MaterialValueCardinality_FollowsIds10(string cardinality, string material, bool passes)
    {
        var model = WallModel(w => w.Material = new IfcMaterial { Name = material });
        var facet = $"<material cardinality=\"{cardinality}\"><value><simpleValue>Steel</simpleValue></value></material>";

        Assert.Equal(passes, Run(model, Ids("maxOccurs=\"unbounded\"", facet)).IsPassed);
    }

    [Theory]
    [InlineData("required", "Tag", null, false)]
    [InlineData("optional", "Tag", null, true)]
    [InlineData("optional", "Name", "Other", false)]
    [InlineData("optional", "Name", "Wall", true)]
    [InlineData("prohibited", "Name", null, false)]
    [InlineData("prohibited", "Name", "Other", true)]
    [InlineData("prohibited", "Tag", null, true)]
    public void Validate_AttributeCardinality_FollowsIds10(string cardinality, string name, string? value, bool passes)
    {
        string facet = $"<attribute cardinality=\"{cardinality}\"><name><simpleValue>{name}</simpleValue></name>" +
            (value is null ? "" : $"<value><simpleValue>{value}</simpleValue></value>") + "</attribute>";

        Assert.Equal(passes, Run(WallModel(), Ids("maxOccurs=\"unbounded\"", facet)).IsPassed);
    }

    [Theory]
    [InlineData("maxOccurs=\"unbounded\"", true, true)]
    [InlineData("maxOccurs=\"unbounded\"", false, false)]
    [InlineData("", false, false)]
    [InlineData("minOccurs=\"0\" maxOccurs=\"unbounded\"", false, true)]
    [InlineData("minOccurs=\"0\" maxOccurs=\"0\"", true, false)]
    [InlineData("minOccurs=\"0\" maxOccurs=\"0\"", false, true)]
    public void Validate_SpecificationOccurrence_FollowsApplicabilityOccurs(string applicability, bool withWall, bool passes)
    {
        var report = Run(WallModel(withWall: withWall), Ids(applicability, PropertyFacet("", "Foo")));

        Assert.Equal(passes, report.IsPassed);
        Assert.Equal(passes ? 1 : 0, report.PassedSpecifications);
        Assert.Equal(passes ? 0 : 1, report.FailedSpecifications);
        Assert.All(report.Failures, f => Assert.Equal("Applicability", f.FacetType));
    }

    [Fact]
    public void Validate_ProhibitedSpecification_IgnoresRequirements()
    {
        // The wall lacks the required property, but a prohibited specification reports only the match itself.
        var report = Run(WallModel(), Ids("minOccurs=\"0\" maxOccurs=\"0\"", PropertyFacet("", "Missing")));

        var failure = Assert.Single(report.Failures);
        Assert.Equal(1, failure.ElementId);
        Assert.Equal("Applicability", failure.FacetType);
    }

    [Theory]
    [InlineData("1000", true)]
    [InlineData("1000.000999", true)]
    [InlineData("999.999001", true)]
    [InlineData("1000.0011", false)]
    [InlineData("999.9989", false)]
    public void Validate_NumericValue_UsesIdsTolerance(string expected, bool passes)
    {
        // Tolerance for 1000 is 1000 * 1e-6 + 1e-6 = 0.001001 on either side.
        var report = Run(WallModel(), Ids("maxOccurs=\"unbounded\"", PropertyFacet("", "Length", expected)));

        Assert.Equal(passes, report.IsPassed);
    }

    [Theory]
    [InlineData("0.0000015", true)]
    [InlineData("0.0000025", false)]
    public void Validate_NumericValueNearZero_UsesFixedToleranceComponent(string actual, bool passes)
    {
        var model = WallModel(w => w.PropertySets[0].Add("Small", double.Parse(actual, System.Globalization.CultureInfo.InvariantCulture)));
        var report = Run(model, Ids("maxOccurs=\"unbounded\"", PropertyFacet("", "Small", "0.000001")));

        Assert.Equal(passes, report.IsPassed);
    }
}
