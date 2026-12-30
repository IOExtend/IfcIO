using System.Xml.Linq;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public sealed class MaterialTypeInheritanceTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Open_TypeSingleMaterialIsInheritedExceptWithOccurrenceOverride(IfcSchema schema)
    {
        string source = TypeAssignedSource(schema,
            (element, material) => element.Material = material,
            (element, material) => element.Material = material);

        AssertDirectMaterialRoundTrip(source);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Open_TypeLayerSetIsInheritedExceptWithOccurrenceOverride(IfcSchema schema)
    {
        string source = TypeAssignedSource(schema,
            (element, material) => element.MaterialLayerSet = new IfcMaterialLayerSetUsage(
                new IfcMaterialLayerSet("Inherited layers", [new(material, 100)])),
            (element, material) => element.MaterialLayerSet = new IfcMaterialLayerSetUsage(
                new IfcMaterialLayerSet("Override layers", [new(material, 50)]), -5));

        var opened = IfcModel.Open(new StringReader(source));
        string saved = opened.ToStepString();
        AssertMaterialAssociationClass(saved, "Inherited", "IFCMATERIALLAYERSET");
        AssertMaterialAssociationClass(saved, "Override", "IFCMATERIALLAYERSETUSAGE");
        foreach (var candidate in new[] { opened, IfcModel.Open(new StringReader(saved)) })
        {
            var elements = candidate.AllElements.ToDictionary(element => element.Name);
            var inherited = Assert.IsType<IfcMaterialLayerSetUsage>(elements["Inherited"].MaterialLayerSet);
            Assert.Equal((0.0, "Inherited layers", "Foo"), (inherited.OffsetFromReferenceLine,
                inherited.ForLayerSet.LayerSetName, Assert.Single(inherited.ForLayerSet.Layers).Material.Name));
            var overridden = Assert.IsType<IfcMaterialLayerSetUsage>(elements["Override"].MaterialLayerSet);
            Assert.Equal((-5.0, "Override layers", "Bar"), (overridden.OffsetFromReferenceLine,
                overridden.ForLayerSet.LayerSetName, Assert.Single(overridden.ForLayerSet.Layers).Material.Name));
            AssertIdsMaterials(candidate);
            AssertMaterialAssociationClass(candidate.ToStepString(), "Inherited", "IFCMATERIALLAYERSET");
        }
        opened.AllElements.Single(element => element.Name == "Inherited").MaterialLayerSet!.OffsetFromReferenceLine = -12;
        AssertMaterialAssociationClass(opened.ToStepString(), "Inherited", "IFCMATERIALLAYERSETUSAGE");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Open_TypeConstituentsAreInheritedExceptWithOccurrenceOverride(IfcSchema schema)
    {
        string source = TypeAssignedSource(schema,
            (element, material) => element.MaterialConstituentSet = new IfcMaterialConstituentSet
            {
                Constituents = { new IfcMaterialConstituent { Material = material } },
            },
            (element, material) => element.MaterialConstituentSet = new IfcMaterialConstituentSet
            {
                Constituents = { new IfcMaterialConstituent { Material = material } },
            });

        var opened = IfcModel.Open(new StringReader(source));
        foreach (var candidate in new[] { opened, IfcModel.Open(new StringReader(opened.ToStepString())) })
        {
            var elements = candidate.AllElements.ToDictionary(element => element.Name);
            Assert.Equal("Foo", Assert.Single(elements["Inherited"].MaterialConstituentSet!.Constituents).Material.Name);
            Assert.Equal("Bar", Assert.Single(elements["Override"].MaterialConstituentSet!.Constituents).Material.Name);
            Assert.Null(elements["Inherited"].Material);
            Assert.Null(elements["Override"].Material);
            AssertIdsMaterials(candidate);
        }
    }

    [Fact]
    public void Open_TypeProfileSetIsInheritedExceptWithOccurrenceOverride()
    {
        string source = TypeAssignedSource(IfcSchema.Ifc4,
            (element, material) => element.MaterialProfileSet = new IfcMaterialProfileSetUsage(
                new IfcMaterialProfileSet("Inherited profiles", [new(element.Solid!.Profile, material, "Inherited profile")])),
            (element, material) => element.MaterialProfileSet = new IfcMaterialProfileSetUsage(
                new IfcMaterialProfileSet("Override profiles", [new(element.Solid!.Profile, material, "Override profile")]), 3));

        var opened = IfcModel.Open(new StringReader(source));
        string saved = opened.ToStepString();
        AssertMaterialAssociationClass(saved, "Inherited", "IFCMATERIALPROFILESET");
        AssertMaterialAssociationClass(saved, "Override", "IFCMATERIALPROFILESETUSAGE");
        foreach (var candidate in new[] { opened, IfcModel.Open(new StringReader(saved)) })
        {
            var elements = candidate.AllElements.ToDictionary(element => element.Name);
            var inherited = Assert.IsType<IfcMaterialProfileSetUsage>(elements["Inherited"].MaterialProfileSet);
            Assert.Equal((5, "Inherited profiles", "Inherited profile", "Foo"), (inherited.CardinalPoint,
                inherited.ForProfileSet.Name, Assert.Single(inherited.ForProfileSet.MaterialProfiles).Name,
                Assert.Single(inherited.ForProfileSet.MaterialProfiles).Material?.Name));
            var overridden = Assert.IsType<IfcMaterialProfileSetUsage>(elements["Override"].MaterialProfileSet);
            Assert.Equal((3, "Override profiles", "Override profile", "Bar"), (overridden.CardinalPoint,
                overridden.ForProfileSet.Name, Assert.Single(overridden.ForProfileSet.MaterialProfiles).Name,
                Assert.Single(overridden.ForProfileSet.MaterialProfiles).Material?.Name));
            AssertIdsMaterials(candidate);
            AssertMaterialAssociationClass(candidate.ToStepString(), "Inherited", "IFCMATERIALPROFILESET");
        }
        opened.AllElements.Single(element => element.Name == "Inherited").MaterialProfileSet!.CardinalPoint = 8;
        AssertMaterialAssociationClass(opened.ToStepString(), "Inherited", "IFCMATERIALPROFILESETUSAGE");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Ids_ResolvesTypeInheritedSingleMaterialAndPrefersOccurrenceOverride(IfcSchema schema)
    {
        string source = TypeAssignedSource(schema,
            (element, material) => element.Material = material,
            (element, material) => element.Material = material);
        var opened = IfcModel.Open(new StringReader(source));
        foreach (var candidate in new[] { opened, IfcModel.Open(new StringReader(opened.ToStepString())) })
        {
            Assert.Equal(1, candidate.ValidateIds(MaterialIds(Facet("Foo"), "")).TotalApplicableElements);
            Assert.Equal(1, candidate.ValidateIds(MaterialIds(Facet("Bar"), "")).TotalApplicableElements);
            var required = candidate.ValidateIds(MaterialIds("", Facet("Foo")));
            Assert.Equal("Override", Assert.Single(required.Failures).ElementName);
            var prohibited = candidate.ValidateIds(MaterialIds("", $"<material cardinality='prohibited'>{Literal("Foo")}</material>"));
            Assert.Equal("Inherited", Assert.Single(prohibited.Failures).ElementName);
        }
    }

    private static void AssertDirectMaterialRoundTrip(string source)
    {
        var opened = IfcModel.Open(new StringReader(source));
        foreach (var candidate in new[] { opened, IfcModel.Open(new StringReader(opened.ToStepString())) })
        {
            var elements = candidate.AllElements.ToDictionary(element => element.Name);
            Assert.Equal("Foo", elements["Inherited"].Material?.Name);
            Assert.Null(elements["Inherited"].MaterialLayerSet);
            Assert.Null(elements["Inherited"].MaterialProfileSet);
            Assert.Null(elements["Inherited"].MaterialConstituentSet);
            Assert.Equal("Bar", elements["Override"].Material?.Name);
            Assert.Null(elements["Override"].MaterialConstituentSet);
            AssertIdsMaterials(candidate);
        }
    }

    private static void AssertIdsMaterials(IfcModel model)
    {
        Assert.Equal(1, model.ValidateIds(MaterialIds(Facet("Foo"), "")).TotalApplicableElements);
        Assert.Equal(1, model.ValidateIds(MaterialIds(Facet("Bar"), "")).TotalApplicableElements);
    }

    private static void AssertMaterialAssociationClass(string source, string name, string expected)
    {
        var step = StepReader.Read(new StringReader(source));
        var product = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"), entity => entity.GetString(2) == name);
        int targetId = product.Id;
        if (name == "Inherited" && expected is "IFCMATERIALLAYERSET" or "IFCMATERIALPROFILESET")
        {
            Assert.DoesNotContain(step.OfType("IFCRELASSOCIATESMATERIAL"), entity => entity.GetRefList(4).Contains(product.Id));
            targetId = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"), entity => entity.GetRefList(4).Contains(product.Id)).GetRef(5)!.Value;
        }
        var relation = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), entity => entity.GetRefList(4).Contains(targetId));
        Assert.Equal(expected, step.Find(relation.GetRef(5))!.Type);
    }

    // Builds an occurrence assignment, then moves the inherited object's relation onto its type.
    private static string TypeAssignedSource(IfcSchema schema,
        Action<IfcElement, IfcMaterial> assignInherited, Action<IfcElement, IfcMaterial> assignOverride)
    {
        var model = IfcModel.Create("Type materials", schema);
        var type = model.GetOrCreateType("Assembly type", "IFCBUILDINGELEMENTPROXYTYPE");
        var inherited = model.AddExtrudedRectangle("Inherited", 200, 300, 1000, ifcType: "IFCBUILDINGELEMENTPROXY");
        var overridden = model.AddExtrudedRectangle("Override", 200, 300, 1000, ifcType: "IFCBUILDINGELEMENTPROXY");
        inherited.TypeProduct = type;
        overridden.TypeProduct = type;
        assignInherited(inherited, new IfcMaterial { Name = "Foo" });
        assignOverride(overridden, new IfcMaterial { Name = "Bar" });

        string source = model.ToStepString();
        var step = StepReader.Read(new StringReader(source));
        var typeEntity = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXYTYPE"));
        var inheritedEntity = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"), entity => entity.GetString(2) == "Inherited");
        var relation = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"),
            entity => entity.GetRefList(4).Contains(inheritedEntity.Id));
        var arguments = relation.Arguments.ToArray();
        arguments[4] = $"(#{typeEntity.Id})";
        if (step.Find(relation.GetRef(5)) is { Type: "IFCMATERIALLAYERSETUSAGE" or "IFCMATERIALPROFILESETUSAGE" } usage)
        {
            arguments[5] = usage.Arguments[0]; // Types carry the definition, not an occurrence's alignment.
            source = source.Replace(EntityLine(usage), "", StringComparison.Ordinal);
        }
        return source.Replace(EntityLine(relation),
            $"#{relation.Id}=IFCRELASSOCIATESMATERIAL({string.Join(",", arguments)});", StringComparison.Ordinal);
    }

    private static string Facet(string value) => $"<material>{Literal(value)}</material>";

    private static string Literal(string value) => $"<value><simpleValue>{value}</simpleValue></value>";

    private static XDocument MaterialIds(string applicability, string requirements) => XDocument.Parse($"""
        <ids xmlns="http://standards.buildingsmart.org/IDS"><specifications><specification name="Material">
          <applicability minOccurs="0" maxOccurs="unbounded">
            <entity><name><simpleValue>IFCBUILDINGELEMENTPROXY</simpleValue></name></entity>
            {applicability}
          </applicability>
          <requirements>{requirements}</requirements>
        </specification></specifications></ids>
        """);

    private static string EntityLine(StepEntity entity) => $"#{entity.Id}={entity.Type}({string.Join(",", entity.Arguments)});";
}
