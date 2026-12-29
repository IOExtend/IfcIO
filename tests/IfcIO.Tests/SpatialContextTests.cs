using IfcIO.Api;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

// The project, site and building keep their GlobalIds and descriptive attributes through a re-save
public class SpatialContextTests
{
    private const string ProjectGuid = "3CKhw6acr908JmYtTlvBli";
    private const string SiteGuid = "2WmhL5X2XBRud2j5bRmtNw";
    private const string BuildingGuid = "3R31_nSnHCzBR9dNRSAS0j";

    private static StepFile Read(string step)
    {
        using var reader = new StringReader(step);
        return StepReader.Read(reader);
    }

    private static string[] Args(StepEntity entity, params int[] indices) => indices.Select(i => entity.Arguments[i]).ToArray();

    private static IfcModel Open(string step)
    {
        using var reader = new StringReader(step);
        return IfcModel.Open(reader);
    }

    private static IfcModel Described(IfcSchema schema, bool metres = false)
    {
        var model = IfcModel.Create("Proj", schema);
        if (metres) model.LengthUnit = IfcLengthUnit.Metre;
        model.AddExtrudedRectangle("Wall", metres ? 1 : 300, metres ? 2 : 4000, metres ? 3 : 2700, ifcType: "IFCWALL");
        model.ProjectGlobalId = ProjectGuid;
        model.ProjectDescription = "Project description";
        model.ProjectLongName = "Project long name";
        model.ProjectPhase = "Design";
        model.SiteName = "Main Site";
        model.SiteGlobalId = SiteGuid;
        model.SiteDescription = "Plot 7";
        model.SiteLongName = "Main site, north plot";
        model.SiteRefLatitude = [44, 48, 20, 0];
        model.SiteRefLongitude = [-20, -27, -30];
        model.SiteRefElevation = 117000;
        model.SiteLandTitleNumber = "LT-42";
        model.BuildingName = "Block A";
        model.BuildingGlobalId = BuildingGuid;
        model.BuildingDescription = "Office block";
        model.BuildingLongName = "Block A, offices";
        model.BuildingElevationOfRefHeight = 117500;
        model.BuildingElevationOfTerrain = 116800;
        return model;
    }

    private static void AssertWritten(string step, IfcSchema schema)
    {
        var file = Read(step);
        var project = Assert.Single(file.OfType("IFCPROJECT"));
        Assert.Equal(["'" + ProjectGuid + "'", "'Proj'", "'Project description'", "$", "'Project long name'", "'Design'"],
            Args(project, 0, 2, 3, 4, 5, 6));
        var site = Assert.Single(file.OfType("IFCSITE"));
        Assert.Equal(14, site.Arguments.Count);
        Assert.Equal(["'" + SiteGuid + "'", "'Main Site'", "'Plot 7'", "'Main site, north plot'", ".ELEMENT.", "(44,48,20,0)", "(-20,-27,-30)", "117000.", "'LT-42'"],
            Args(site, 0, 2, 3, 7, 8, 9, 10, 11, 12));
        var building = Assert.Single(file.OfType("IFCBUILDING"));
        Assert.Equal(12, building.Arguments.Count);
        Assert.Equal(["'" + BuildingGuid + "'", "'Block A'", "'Office block'", "'Block A, offices'", "117500.", "116800."],
            Args(building, 0, 2, 3, 7, 9, 10));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_WritesAndOpenReadsTheProjectSiteAndBuilding(IfcSchema schema)
    {
        string step = Described(schema).ToStepString();
        AssertWritten(step, schema);

        var reopened = Open(step);
        Assert.Equal(ProjectGuid, reopened.ProjectGlobalId);
        Assert.Equal("Design", reopened.ProjectPhase);
        Assert.Equal("Main Site", reopened.SiteName);
        Assert.Equal([44, 48, 20, 0], reopened.SiteRefLatitude);
        Assert.Equal([-20, -27, -30], reopened.SiteRefLongitude);
        Assert.Equal(117000, reopened.SiteRefElevation);
        Assert.Equal("Office block", reopened.BuildingDescription);
        Assert.Equal(116800, reopened.BuildingElevationOfTerrain);
        AssertWritten(reopened.ToStepString(), schema);
    }

    [Fact]
    public void Open_ConvertsElevationsAsStoreyElevations()
    {
        // A centimetre file is read in metres
        string step = Described(IfcSchema.Ifc4).ToStepString()
            .Replace("IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.)", "IFCSIUNIT(*,.LENGTHUNIT.,.CENTI.,.METRE.)", StringComparison.Ordinal);
        Assert.Contains(".CENTI.", step, StringComparison.Ordinal);
        var model = Open(step);
        Assert.Equal(IfcLengthUnit.Metre, model.LengthUnit);
        Assert.Equal(1170, model.SiteRefElevation!.Value, 9);
        Assert.Equal(1175, model.BuildingElevationOfRefHeight!.Value, 9);
    }

    [Fact]
    public void Save_LeavesOutWhatTheSchemaDoesNotAllow()
    {
        var model = Described(IfcSchema.Ifc4);
        model.SiteGlobalId = ProjectGuid;
        model.BuildingGlobalId = "not a guid";
        model.SiteRefLatitude = [44, 60, 0];
        model.SiteRefLongitude = [20, -27, 30];
        model.SiteRefElevation = double.NaN;

        var file = Read(model.ToStepString());
        var project = Assert.Single(file.OfType("IFCPROJECT"));
        var site = Assert.Single(file.OfType("IFCSITE"));
        var building = Assert.Single(file.OfType("IFCBUILDING"));
        string?[] guids = [project.GetString(0), site.GetString(0), building.GetString(0)];
        Assert.All(guids, guid => Assert.NotNull(IfcGuid.Parse(guid!)));
        Assert.Equal(3, guids.Distinct().Count());
        Assert.Equal(ProjectGuid, project.GetString(0));
        Assert.Equal(["$", "$", "$"], Args(site, 9, 10, 11));
    }

    [Fact]
    public void Open_IgnoresACompoundAngleThatTheSchemaDoesNotAllow()
    {
        string step = Described(IfcSchema.Ifc4).ToStepString()
            .Replace("(44,48,20,0)", "(44,-48,20,0)", StringComparison.Ordinal)
            .Replace("(-20,-27,-30)", "(-20,-27,-30,-1000000)", StringComparison.Ordinal);
        var model = Open(step);
        Assert.Null(model.SiteRefLatitude);
        Assert.Null(model.SiteRefLongitude);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Open_IgnoresPrintSeparatorsAroundSpatialAttributes(IfcSchema schema)
    {
        string plain = Described(schema).ToStepString();
        string decorated = plain.Replace($"'{SiteGuid}'", $"\\N\\ '{SiteGuid}'", StringComparison.Ordinal)
            .Replace("'Main Site'", "'Main Site' \\F\\", StringComparison.Ordinal)
            .Replace("(44,48,20,0)", "\\N\\ (44,48 \\F\\,20,0)", StringComparison.Ordinal)
            .Replace("117000.", "117000. \\F\\", StringComparison.Ordinal)
            .Replace("'Block A'", "\\F\\ 'Block A'", StringComparison.Ordinal)
            .Replace("'Proj'", "'Proj' \\N\\", StringComparison.Ordinal);
        AssertWritten(Open(plain).ToStepString(), schema);
        AssertWritten(Open(decorated).ToStepString(), schema);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, -360, 0, 0, true)]
    [InlineData(IfcSchema.Ifc2x3, 360, 0, 0, false)]
    [InlineData(IfcSchema.Ifc2x3, -361, 0, 0, false)]
    [InlineData(IfcSchema.Ifc2x3, -20, -60, -60, true)]
    [InlineData(IfcSchema.Ifc2x3, -20, -61, 0, false)]
    [InlineData(IfcSchema.Ifc2x3, 20, 60, 0, false)]
    [InlineData(IfcSchema.Ifc2x3, 20, 0, 60, false)]
    [InlineData(IfcSchema.Ifc4, 361, 0, 0, true)]
    [InlineData(IfcSchema.Ifc4, -361, 0, 0, true)]
    [InlineData(IfcSchema.Ifc4, -20, -60, 0, false)]
    [InlineData(IfcSchema.Ifc4, 20, 60, 0, false)]
    [InlineData(IfcSchema.Ifc4, -20, 0, -60, false)]
    [InlineData(IfcSchema.Ifc4, 20, 0, 60, false)]
    [InlineData(IfcSchema.Ifc4, -20, -59, -59, true)]
    public void SpatialAngles_FollowTheSchemaOnReadAndWrite(IfcSchema schema, int degrees, int minutes, int seconds, bool valid)
    {
        string angle = FormattableString.Invariant($"({degrees},{minutes},{seconds})");
        var model = Described(schema);
        string raw = model.ToStepString().Replace("(44,48,20,0)", angle, StringComparison.Ordinal);
        Assert.Equal(valid ? new[] { degrees, minutes, seconds } : null, Open(raw).SiteRefLatitude?.ToArray());

        model.SiteRefLatitude = [degrees, minutes, seconds];
        Assert.Equal(valid ? angle : "$", Assert.Single(Read(model.ToStepString()).OfType("IFCSITE")).Arguments[9]);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, IfcSchema.Ifc4)]
    [InlineData(IfcSchema.Ifc4, IfcSchema.Ifc2x3)]
    public void Save_ReversesImportedLongitudeOnlyWhenSchemaChanges(IfcSchema source, IfcSchema target)
    {
        var authored = Described(source);
        authored.SiteRefLongitude = [20, 27, 30, 100];
        var opened = Open(authored.ToStepString());
        Assert.Equal([20, 27, 30, 100], Open(opened.ToStepString()).SiteRefLongitude);

        var mixed = IfcPatch.Merge([opened, IfcModel.Create("Other", target)]);
        Assert.Equal(IfcSchema.Ifc4, mixed.Schema);
        var mergedLongitude = Open(mixed.ToStepString()).SiteRefLongitude;
        if (source == IfcSchema.Ifc2x3)
            Assert.Equal([-20, -27, -30, -100], mergedLongitude);
        else
            Assert.Equal([20, 27, 30, 100], mergedLongitude);

        opened.Schema = target;
        var converted = Open(opened.ToStepString());
        Assert.Equal(target, converted.Schema);
        Assert.Equal([-20, -27, -30, -100], converted.SiteRefLongitude);
        Assert.Equal([-20, -27, -30, -100], Open(converted.ToStepString()).SiteRefLongitude);

        // Replacing the value after changing schema authors the replacement in the new convention.
        opened.SiteRefLongitude = [0, 0, 0, 100];
        Assert.Equal([0, 0, 0, 100], Open(opened.ToStepString()).SiteRefLongitude);
    }

    [Theory]
    [InlineData(-60, 0, -21, 0, 0)]
    [InlineData(-60, -60, -21, -1, 0)]
    [InlineData(0, -60, -20, -1, 0)]
    public void Save_NormalizesLegacyLatitudeEndpointsOnlyWhenSchemaChanges(
        int minutes, int seconds, int newDegrees, int newMinutes, int newSeconds)
    {
        var authored = Described(IfcSchema.Ifc2x3);
        authored.SiteRefLatitude = [-20, minutes, seconds];
        var opened = Open(authored.ToStepString());
        Assert.Equal([-20, minutes, seconds], Open(opened.ToStepString()).SiteRefLatitude);
        opened.Schema = IfcSchema.Ifc4;
        Assert.Equal([newDegrees, newMinutes, newSeconds], Open(opened.ToStepString()).SiteRefLatitude);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_PreservesRoundTripPrecisionOfSpatialElevations(IfcSchema schema)
    {
        string raw = Described(schema, metres: true).ToStepString()
            .Replace("117000.", "117.123456789", StringComparison.Ordinal)
            .Replace("117500.", "0.0000004", StringComparison.Ordinal)
            .Replace("116800.", "-0.0000004", StringComparison.Ordinal);
        var reopened = Open(Open(raw).ToStepString());
        Assert.Equal(117.123456789, reopened.SiteRefElevation);
        Assert.Equal(0.0000004, reopened.BuildingElevationOfRefHeight);
        Assert.Equal(-0.0000004, reopened.BuildingElevationOfTerrain);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsGeographicReferenceAtTheSiteOrigin(IfcSchema schema)
    {
        string step = Described(schema, metres: true).ToStepString();
        var file = Read(step);
        var site = Assert.Single(file.OfType("IFCSITE"));
        var placement = file.Find(site.GetRef(5))!;
        var axis = file.Find(placement.GetRef(1))!;
        step = ReplaceEntity(step, placement, "$,#900002");
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#900001=IFCCARTESIANPOINT((32.,48.,6.));\n#900002=IFCAXIS2PLACEMENT3D(#900001,#{axis.GetRef(1)},#{axis.GetRef(2)});\n");

        var opened = Open(step);
        var originalMesh = Assert.Single(opened.AllElements).GetEffectiveMesh()!;
        foreach (var model in new[] { opened, IfcPatch.Extract(opened, _ => true), IfcPatch.Merge([opened, IfcModel.Create("Other", schema)]) })
        {
            string saved = model.ToStepString();
            file = Read(saved);
            site = Assert.Single(file.OfType("IFCSITE"));
            Assert.Equal(["(44,48,20,0)", "(-20,-27,-30)", "117000."], Args(site, 9, 10, 11));
            var wall = Assert.Single(file.OfType("IFCWALL"));
            var siteOrigin = PlacementOrigin(file, site.GetRef(5));
            var reopenedMesh = Assert.Single(Open(saved).AllElements).GetEffectiveMesh()!;
            Assert.Equal((32d, 48d, 6d), siteOrigin);
            Assert.Equal(originalMesh.Vertices.ToArray(), reopenedMesh.Vertices.ToArray());
            Assert.Equal((-0.5, -1d, 0d), (reopenedMesh.Vertices.Min(v => v.X) - siteOrigin.X,
                reopenedMesh.Vertices.Min(v => v.Y) - siteOrigin.Y, reopenedMesh.Vertices.Min(v => v.Z) - siteOrigin.Z));
            Assert.Equal((0d, 0d, 0d), PlacementOrigin(file, wall.GetRef(5)));
        }

        IfcModel WithSiteAxes(string axes, string direction) => Open(step.Replace(
            $"#900002=IFCAXIS2PLACEMENT3D(#900001,#{axis.GetRef(1)},#{axis.GetRef(2)});",
            $"#900003=IFCDIRECTION({direction});\n#900002=IFCAXIS2PLACEMENT3D(#900001,{axes});", StringComparison.Ordinal));

        // The reference belongs to the origin of the site, which a turn about Z keeps.
        foreach (string direction in new[] { "(0.,1.,0.)", "(1.,0.,1.)" })
        {
            var turned = WithSiteAxes("$,#900003", direction);
            var expected = Assert.Single(turned.AllElements).GetEffectiveMesh()!.Vertices.ToArray();
            string saved = turned.ToStepString();
            file = Read(saved);
            site = Assert.Single(file.OfType("IFCSITE"));
            Assert.Equal(["(44,48,20,0)", "(-20,-27,-30)", "117000."], Args(site, 9, 10, 11));
            Assert.Equal((32d, 48d, 6d), PlacementOrigin(file, site.GetRef(5)));
            var written = Assert.Single(Open(saved).AllElements).GetEffectiveMesh()!.Vertices.ToArray();
            Assert.Equal(expected.Min(v => v.X), written.Min(v => v.X), 9);
            Assert.Equal(expected.Max(v => v.Y), written.Max(v => v.Y), 9);
            Assert.Equal(expected.Min(v => v.Z), written.Min(v => v.Z), 9);
            Assert.DoesNotContain(turned.SaveWarnings, warning => warning.Contains("IfcSite", StringComparison.Ordinal));
        }

        // The height of a tilted site is not vertical in the written frame.
        var tilted = WithSiteAxes("#900003,$", "(0.,1.,0.)");
        site = Assert.Single(Read(tilted.ToStepString()).OfType("IFCSITE"));
        Assert.Equal(["$", "$", "$"], Args(site, 9, 10, 11));
        Assert.Contains(tilted.SaveWarnings, warning => warning.Contains("site placement", StringComparison.Ordinal));
    }

    // The first site is kept unless the first building belongs to another one
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "sibling", "Second")]
    [InlineData(IfcSchema.Ifc4, "sibling", "Second")]
    [InlineData(IfcSchema.Ifc4, "sibling with an inner site", "Second")]
    [InlineData(IfcSchema.Ifc4, "inside the first", "Main Site")]
    [InlineData(IfcSchema.Ifc4, "none", "Main Site")]
    public void Open_TakesTheSiteThatHoldsTheBuilding(IfcSchema schema, string second, string expected)
    {
        string step = Described(schema).ToStepString();
        var file = Read(step);
        int project = Assert.Single(file.OfType("IFCPROJECT")).Id;
        int first = Assert.Single(file.OfType("IFCSITE")).Id;
        var relation = Assert.Single(file.OfType("IFCRELAGGREGATES"), rel => rel.GetRef(4) == first);
        string Site(int id, string name) => $"#{id}=IFCSITE('{IfcGuid.NewGuid()}',$,'{name}',$,$,$,$,$,.ELEMENT.,(1,2,3),$,$,$,$);\n";
        string Aggregate(int id, int whole, int part) => $"#{id}=IFCRELAGGREGATES('{IfcGuid.NewGuid()}',$,$,$,#{whole},(#{part}));\n";
        var (secondParent, buildingParent) = second switch
        {
            "sibling" => (project, 900001),
            "sibling with an inner site" => (project, 900002),
            "inside the first" => (first, 900001),
            _ => (project, project),
        };
        step = ReplaceEntity(step, relation, string.Join(',', relation.Arguments.Take(4).Append($"#{buildingParent}").Append(relation.Arguments[5])));
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), Site(900001, "Second") + Site(900002, "Third") +
            Aggregate(900003, secondParent, 900001) + Aggregate(900004, 900001, 900002));
        Assert.Equal(buildingParent, Assert.Single(Read(step).OfType("IFCRELAGGREGATES"), rel => rel.Id == relation.Id).GetRef(4));

        var model = Open(step);
        Assert.Equal(expected, model.SiteName);
        Assert.Equal(expected == "Second" ? [1, 2, 3] : [44, 48, 20, 0], model.SiteRefLatitude);
        Assert.Equal(BuildingGuid, model.BuildingGlobalId);
        Assert.Equal(second == "none" ? "IFCPROJECT" : "IFCSITE", WholeOf(Read(model.ToStepString()), BuildingGuid).Type);
    }

    // The object that the one with this GlobalId decomposes
    private static StepEntity WholeOf(StepFile file, string guid)
    {
        int part = Assert.Single(file.Entities.Values, entity => entity.GetString(0) == guid).Id;
        var relation = Assert.Single(file.OfType("IFCRELAGGREGATES"), rel => rel.GetRefList(5).Contains(part));
        return file.Find(relation.GetRef(4))!;
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    public void SaveExtractAndMerge_DoNotPutABuildingIntoASiteThatDoesNotHoldIt(IfcSchema schema, bool inProject)
    {
        string step = Described(schema).ToStepString();
        var file = Read(step);
        int project = Assert.Single(file.OfType("IFCPROJECT")).Id;
        int site = Assert.Single(file.OfType("IFCSITE")).Id;
        var relation = Assert.Single(file.OfType("IFCRELAGGREGATES"), rel => rel.GetRef(4) == site);
        step = inProject
            ? ReplaceEntity(step, relation, string.Join(',', relation.Arguments.Take(4).Append($"#{project}").Append(relation.Arguments[5])))
            : step.Replace($"#{relation.Id}={relation.Type}({relation.RawArgs});", "", StringComparison.Ordinal);
        var source = Open(step);
        var copies = new[] { source, IfcPatch.Extract(source, _ => true), IfcPatch.Merge([source, IfcModel.Create("Other", schema)]) };

        foreach (string saved in copies.Select(copy => copy.ToStepString()))
        {
            foreach (var written in new[] { Read(saved), Read(Open(saved).ToStepString()) })
            {
                Assert.Equal("IFCPROJECT", WholeOf(written, SiteGuid).Type);
                Assert.Equal("IFCPROJECT", WholeOf(written, BuildingGuid).Type);
                var building = Assert.Single(written.OfType("IFCBUILDING"));
                Assert.Equal((0, 0, 0), PlacementOrigin(written, building.GetRef(5)));
                Assert.Null(written.Find(building.GetRef(5))!.GetRef(0));
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SaveExtractAndMerge_KeepTheBuildingUnderTheProjectWithoutAddingASite(IfcSchema schema)
    {
        string step = Described(schema).ToStepString();
        var file = Read(step);
        var site = Assert.Single(file.OfType("IFCSITE"));
        var building = Assert.Single(file.OfType("IFCBUILDING"));
        var siteRelation = Assert.Single(file.OfType("IFCRELAGGREGATES"), rel => rel.GetRefList(5).Contains(site.Id));
        var buildingRelation = Assert.Single(file.OfType("IFCRELAGGREGATES"), rel => rel.GetRefList(5).Contains(building.Id));
        var buildingPlacement = file.Find(building.GetRef(5))!;
        step = ReplaceEntity(step, siteRelation, string.Join(',', siteRelation.Arguments.Take(5).Append($"(#{building.Id})")));
        step = ReplaceEntity(step, buildingPlacement, $"$,{buildingPlacement.Arguments[1]}");
        foreach (var removed in new[] { site, buildingRelation, file.Find(site.GetRef(5))! })
            step = step.Replace($"#{removed.Id}={removed.Type}({removed.RawArgs});", "", StringComparison.Ordinal);
        var source = Open(step);
        var vertices = Assert.Single(source.AllElements).GetEffectiveMesh()!.Vertices.ToArray();

        foreach (var copy in new[] { source, IfcPatch.Extract(source, _ => true), IfcPatch.Merge([source, IfcModel.Create("Other", schema)]) })
        {
            var model = copy;
            for (int pass = 0; pass < 2; pass++)
            {
                string saved = model.ToStepString();
                var written = Read(saved);
                Assert.Equal("IFCPROJECT", WholeOf(written, BuildingGuid).Type);
                Assert.Empty(written.OfType("IFCSITE"));
                int? placement = Assert.Single(written.OfType("IFCBUILDING")).GetRef(5);
                Assert.Null(written.Find(placement)!.GetRef(0));
                Assert.Equal((0d, 0d, 0d), PlacementOrigin(written, placement));
                model = Open(saved);
                Assert.Equal(vertices, Assert.Single(model.AllElements).GetEffectiveMesh()!.Vertices.ToArray());
            }
        }

        source.SiteName = "Added site";
        var withSite = Read(source.ToStepString());
        var addedSite = Assert.Single(withSite.OfType("IFCSITE"));
        Assert.Equal("Added site", addedSite.GetString(2));
        Assert.Equal("IFCPROJECT", WholeOf(withSite, addedSite.GetString(0)!).Type);
        Assert.Equal("IFCPROJECT", WholeOf(withSite, BuildingGuid).Type);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SaveExtractAndMerge_KeepTheSiteGlobalIdOnASiteWithABody(IfcSchema schema)
    {
        string step = Described(schema).ToStepString();
        var file = Read(step);
        var site = Assert.Single(file.OfType("IFCSITE"));
        var arguments = site.Arguments.ToArray();
        arguments[6] = Assert.Single(file.OfType("IFCWALL")).Arguments[6];
        var source = Open(ReplaceEntity(step, site, string.Join(',', arguments)));
        Assert.Equal(SiteGuid, Assert.Single(source.AllElements, element => element.IfcType == "IFCSITE").GlobalId);

        var terrainIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var copy in new[] { source, IfcPatch.Extract(source, _ => true), IfcPatch.Merge([source, IfcModel.Create("Other", schema)]) })
        {
            string saved = copy.ToStepString();
            Assert.Contains(copy.SaveWarnings, warning => warning.Contains(SiteGuid, StringComparison.Ordinal));
            var written = Read(saved);
            Assert.Equal("IFCSITE", Assert.Single(written.Entities.Values, entity => entity.GetString(0) == SiteGuid).Type);
            terrainIds.Add(Assert.Single(written.OfType("IFCBUILDINGELEMENTPROXY")).GetString(0)!);
            AssertUniqueRootIds(written);

            var reopened = Open(saved);
            Assert.Equal(SiteGuid, reopened.SiteGlobalId);
            var terrain = Assert.Single(reopened.AllElements, element => element.IfcType == "IFCBUILDINGELEMENTPROXY");
            Assert.Equal(8, terrain.Mesh!.Vertices.Count);
            var again = Read(reopened.ToStepString());
            Assert.Equal(terrain.GlobalId, Assert.Single(again.OfType("IFCBUILDINGELEMENTPROXY")).GetString(0));
            Assert.Equal(SiteGuid, Assert.Single(again.OfType("IFCSITE")).GetString(0));
        }

        // A reference to the terrain holds between a save, an extract and a merge
        Assert.Single(terrainIds);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "type", "IFCWALLTYPE")]
    [InlineData(IfcSchema.Ifc2x3, "project", "IFCPROJECT")]
    [InlineData(IfcSchema.Ifc2x3, "wall", "IFCWALL")]
    [InlineData(IfcSchema.Ifc4, "type", "IFCWALLTYPE")]
    [InlineData(IfcSchema.Ifc4, "project", "IFCPROJECT")]
    [InlineData(IfcSchema.Ifc4, "wall", "IFCWALL")]
    public void Save_GivesASiteWithABodyNoRepeatedGlobalId(IfcSchema schema, string holder, string owner)
    {
        var model = Open(WithTerrain(Described(schema).ToStepString()));
        var wall = Assert.Single(model.AllElements, element => element.IfcType == "IFCWALL");
        if (holder == "project") model.ProjectGlobalId = SiteGuid;
        else if (holder == "wall") wall.GlobalId = SiteGuid;
        else wall.TypeProduct = new IfcTypeProduct { Name = "Wall type", IfcType = "IFCWALLTYPE", GlobalId = SiteGuid };

        string? terrainGuid = null;
        for (int i = 0; i < 2; i++)
        {
            string saved = model.ToStepString();
            var written = Read(saved);
            AssertUniqueRootIds(written);
            Assert.Equal(owner, Assert.Single(written.Entities.Values, entity => entity.GetString(0) == SiteGuid).Type);
            var proxy = Assert.Single(written.OfType("IFCBUILDINGELEMENTPROXY"));
            Assert.NotEqual(SiteGuid, proxy.GetString(0));
            terrainGuid ??= proxy.GetString(0);
            Assert.Equal(terrainGuid, proxy.GetString(0));
            AssertContainer(written, proxy, Assert.Single(written.OfType("IFCSITE")));
            model = Open(saved);
        }
    }

    private static void AssertContainer(StepFile file, StepEntity element, StepEntity container)
    {
        var relation = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(element.Id));
        Assert.Equal(container.Id, relation.GetRef(5));
        Assert.Equal(container.GetRef(5), file.Find(element.GetRef(5))!.GetRef(0));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void AssignContainer_MovesTheImportedOccurrenceWithoutChangingAnotherModel(IfcSchema schema, bool modelApi)
    {
        string step = TranslatedSite(schema);
        var file = Read(step);
        var site = Assert.Single(file.OfType("IFCSITE"));
        var relation = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        step = ReplaceEntity(step, relation, string.Join(',', relation.Arguments.Take(5).Append($"#{site.Id}")));
        foreach (string location in new[] { "fallback", "upper", "removed", "raw", "foreign", "foreign raw" })
        {
            var source = Open(step);
            var element = Assert.Single(source.AllElements);
            var fallback = Assert.Single(source.Storeys);
            bool foreign = location.StartsWith("foreign", StringComparison.Ordinal);
            var model = foreign ? IfcModel.Create("Other", schema) : source;
            var target = location == "fallback" ? fallback : location.EndsWith("raw", StringComparison.Ordinal)
                ? new IfcBuildingStorey { Name = "Upper", Elevation = 3 } : model.AddStorey("Upper", 3);
            if (location.EndsWith("raw", StringComparison.Ordinal)) model.Storeys.Add(target);
            if (location == "removed") Assert.True(fallback.Elements.Remove(element));

            if (modelApi) model.AddElement(element, target);
            else IfcApi.Spatial.AssignContainer(target, element);

            Assert.Same(element, Assert.Single(model.AllElements));
            Assert.Contains(element, target.Elements);
            if (foreign)
            {
                Assert.Same(element, Assert.Single(fallback.Elements));
                var unchanged = Read(source.ToStepString());
                AssertContainer(unchanged, Assert.Single(unchanged.OfType("IFCWALL")), Assert.Single(unchanged.OfType("IFCSITE")));
            }
            for (int i = 0; i < 2; i++)
            {
                string saved = model.ToStepString();
                var written = Read(saved);
                AssertUniqueRootIds(written);
                var wall = Assert.Single(written.OfType("IFCWALL"));
                Assert.Equal(element.GlobalId, wall.GetString(0));
                var storey = Assert.Single(written.OfType("IFCBUILDINGSTOREY"), entity => entity.GetString(2) == target.Name);
                AssertContainer(written, wall, storey);
                model = Open(saved);
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void AssignContainer_MovesPartsOfAnAssemblyWithoutAnInitialContainer(IfcSchema schema, bool modelApi)
    {
        var authored = Described(schema, metres: true);
        authored.AddExtrudedRectangle("Part", 1, 2, 2, ifcType: "IFCWALL");
        authored.AddExtrudedRectangle("Subpart", 1, 2, 2, ifcType: "IFCWALL");
        var step = authored.ToStepString();
        var input = Read(step);
        var host = Assert.Single(input.OfType("IFCWALL"), wall => wall.GetString(2) == "Wall");
        var part = Assert.Single(input.OfType("IFCWALL"), wall => wall.GetString(2) == "Part");
        var subpart = Assert.Single(input.OfType("IFCWALL"), wall => wall.GetString(2) == "Subpart");
        var original = Assert.Single(input.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        string owner = original.Arguments[1];
        step = step.Replace($"#{original.Id}={original.Type}({original.RawArgs});", "", StringComparison.Ordinal);
        string decomposition = schema == IfcSchema.Ifc4 && modelApi ? "IFCRELNESTS" : "IFCRELAGGREGATES";
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900001={decomposition}('{IfcGuid.NewGuid()}',{owner},$,$,#{host.Id},(#{part.Id}));
            #900002={decomposition}('{IfcGuid.NewGuid()}',{owner},$,$,#{part.Id},(#{subpart.Id}));

            """);

        var source = Open(step);
        var other = IfcModel.Create("Other", schema);
        other.LengthUnit = source.LengthUnit;
        var millimetres = IfcModel.Create("Millimetres", schema);
        foreach (var copy in new[] { source, IfcPatch.Extract(source, _ => true), IfcPatch.Merge([source, other]), IfcPatch.Merge([millimetres, source]) })
        {
            var model = copy;
            Assert.Equal(3, Assert.Single(model.Storeys).Elements.Count);
            var upper = model.AddStorey("Upper", model.LengthUnit == IfcLengthUnit.Metre ? 3 : 3000);
            var wall = Assert.Single(model.AllElements, element => element.GlobalId == host.GetString(0));
            if (modelApi) model.AddElement(wall, upper);
            else IfcApi.Spatial.AssignContainer(upper, wall);

            for (int i = 0; i < 2; i++)
            {
                string saved = model.ToStepString();
                var written = Read(saved);
                AssertUniqueRootIds(written);
                var storey = Assert.Single(written.OfType("IFCBUILDINGSTOREY"), entity => entity.GetString(2) == upper.Name);
                foreach (var occurrence in new[] { host, part, subpart })
                    AssertContainer(written, Assert.Single(written.OfType("IFCWALL"), entity => entity.GetString(0) == occurrence.GetString(0)), storey);
                model = Open(saved);
                var vertices = Assert.Single(model.AllElements, element => element.GlobalId == host.GetString(0)).GetEffectiveMesh()!.Vertices;
                Assert.Equal(model.LengthUnit == IfcLengthUnit.Metre ? 1 : 1000, vertices.Max(v => v.X) - vertices.Min(v => v.X), 9);
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false, "IFCBUILDINGSTOREY")]
    [InlineData(IfcSchema.Ifc4, false, "IFCBUILDINGSTOREY")]
    [InlineData(IfcSchema.Ifc2x3, true, "IFCBUILDINGSTOREY")]
    [InlineData(IfcSchema.Ifc4, true, "IFCBUILDINGSTOREY")]
    [InlineData(IfcSchema.Ifc2x3, true, "IFCSITE")]
    [InlineData(IfcSchema.Ifc4, true, "IFCSITE")]
    [InlineData(IfcSchema.Ifc2x3, true, "IFCBUILDING")]
    [InlineData(IfcSchema.Ifc4, true, "IFCBUILDING")]
    [InlineData(IfcSchema.Ifc2x3, false, "IFCSITE")]
    [InlineData(IfcSchema.Ifc4, false, "IFCSITE")]
    [InlineData(IfcSchema.Ifc2x3, false, "IFCBUILDING")]
    [InlineData(IfcSchema.Ifc4, false, "IFCBUILDING")]
    public void Save_FillingUsesHostContainerOnlyWithoutExplicitContainment(IfcSchema schema, bool explicitContainer, string hostContainer)
    {
        var authored = IfcModel.Create("Fillings", schema);
        authored.SiteOrigin = new IfcVector3(32000, 48000, 6000);
        var ground = authored.AddStorey("Ground", 0);
        var upper = authored.AddStorey("Upper", 3000);
        var door = new IfcElement { Id = 88, Name = "Door", IfcType = "IFCDOOR", Solid =
            new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(100, 900), depth: 2100) };
        authored.AddElement(door, ground);
        var wall = authored.AddExtrudedRectangle("Wall", 200, 4000, 2700, storey: upper, ifcType: "IFCWALL");
        authored.AddOpening(wall, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(200, 1000), 2200), filling: door);
        string step = authored.ToStepString();
        var input = Read(step);
        var originalDoor = Assert.Single(input.OfType("IFCDOOR"));
        var originalHost = Assert.Single(input.OfType("IFCWALL"));
        if (hostContainer != "IFCBUILDINGSTOREY")
        {
            var container = Assert.Single(input.OfType(hostContainer));
            var relation = Assert.Single(input.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(originalHost.Id));
            step = ReplaceEntity(step, relation, string.Join(',', relation.Arguments.Take(5).Append($"#{container.Id}")));
        }
        if (!explicitContainer)
        {
            var relation = Assert.Single(input.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(originalDoor.Id));
            step = step.Replace($"#{relation.Id}={relation.Type}({relation.RawArgs});", "", StringComparison.Ordinal);
        }

        for (int i = 0; i < 2; i++)
        {
            step = Open(step).ToStepString();
            var written = Read(step);
            var host = Assert.Single(written.OfType("IFCWALL"));
            var opening = Assert.Single(written.OfType("IFCOPENINGELEMENT"));
            var filling = Assert.Single(written.OfType("IFCDOOR"));
            Assert.Equal(originalDoor.GetString(0), filling.GetString(0));
            var fills = Assert.Single(written.OfType("IFCRELFILLSELEMENT"));
            Assert.Equal(opening.Id, fills.GetRef(4));
            Assert.Equal(filling.Id, fills.GetRef(5));
            Assert.Equal(opening.GetRef(5), written.Find(filling.GetRef(5))!.GetRef(0));
            Assert.Equal(host.GetRef(5), written.Find(opening.GetRef(5))!.GetRef(0));
            var container = Assert.Single(written.OfType(hostContainer), entity => hostContainer != "IFCBUILDINGSTOREY" || entity.GetString(2) == "Upper");
            AssertContainer(written, host, container);
            Assert.Equal((0d, 0d, 0d), PlacementOrigin(written, filling.GetRef(5)));
            var containment = Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(filling.Id));
            if (explicitContainer)
                Assert.Equal("Ground", written.Find(containment.GetRef(5))!.GetString(2));
            else
                Assert.Equal(container.Id, containment.GetRef(5));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false, true)]
    [InlineData(IfcSchema.Ifc2x3, true, true)]
    [InlineData(IfcSchema.Ifc4, false, true)]
    [InlineData(IfcSchema.Ifc4, true, true)]
    [InlineData(IfcSchema.Ifc2x3, false, false)]
    [InlineData(IfcSchema.Ifc2x3, true, false)]
    [InlineData(IfcSchema.Ifc4, false, false)]
    [InlineData(IfcSchema.Ifc4, true, false)]
    public void Save_ImportedFillingWithoutDirectContainmentFollowsItsCurrentHost(IfcSchema schema, bool explicitContainer, bool initiallyAttached)
    {
        var authored = IfcModel.Create("Moving fillings", schema);
        var ground = authored.AddStorey("Ground", 0);
        var upper = authored.AddStorey("Upper", 3000);
        var door = authored.AddExtrudedRectangle("Door", 100, 900, 2100, storey: ground, ifcType: "IFCDOOR");
        var original = authored.AddExtrudedRectangle("Original", 200, 4000, 2700, storey: upper, ifcType: "IFCWALL");
        var next = authored.AddExtrudedRectangle("Next", 200, 4000, 2700, storey: upper, ifcType: "IFCWALL");
        authored.AddOpening(original, "Original opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(200, 1000), 2200), filling: door);
        authored.AddOpening(next, "Next opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(200, 1000), 2200));
        string step = authored.ToStepString();
        var input = Read(step);
        var originalDoor = Assert.Single(input.OfType("IFCDOOR"));
        var host = Assert.Single(input.OfType("IFCWALL"), entity => entity.GetString(2) == "Original");
        var other = Assert.Single(input.OfType("IFCWALL"), entity => entity.GetString(2) == "Next");
        var site = Assert.Single(input.OfType("IFCSITE"));
        var relation = Assert.Single(input.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(host.Id));
        step = ReplaceEntity(step, relation, string.Join(',', relation.Arguments.Take(4).Append($"(#{other.Id})").Append(relation.GetRaw(5)!)));
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#900001=IFCRELCONTAINEDINSPATIALSTRUCTURE('{IfcGuid.NewGuid()}',{relation.GetRaw(1)},$,$,(#{host.Id}),#{site.Id});\n");
        if (!explicitContainer)
        {
            var direct = Assert.Single(input.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(originalDoor.Id));
            step = step.Replace($"#{direct.Id}={direct.Type}({direct.RawArgs});", "", StringComparison.Ordinal);
        }
        if (!initiallyAttached)
        {
            var link = Assert.Single(input.OfType("IFCRELFILLSELEMENT"));
            step = step.Replace($"#{link.Id}={link.Type}({link.RawArgs});", "", StringComparison.Ordinal);
            var groundStorey = Assert.Single(input.OfType("IFCBUILDINGSTOREY"), s => s.GetString(2) == "Ground");
            step = ReplaceEntity(step, input.Find(originalDoor.GetRef(5))!, $"#{groundStorey.GetRef(5)},{input.Find(originalDoor.GetRef(5))!.GetRaw(1)}");
        }

        var model = Open(step);
        var previousHost = model.AllElements.Single(e => e.Name == "Original");
        var newHost = model.AllElements.Single(e => e.Name == "Next");
        var oldOpening = Assert.Single(previousHost.Openings);
        var newOpening = Assert.Single(newHost.Openings);
        var filling = model.AllElements.Single(e => e.Name == "Door");
        Assert.Same(initiallyAttached ? filling : null, oldOpening.Filling);
        oldOpening.Filling = null;
        newOpening.Filling = filling;
        AssertWritten(model.ToStepString(), "Next opening", explicitContainer ? "Ground" : "Upper");
        newOpening.Filling = null;
        // A detached filling is saved where the model lists it
        string listed = explicitContainer ? "Ground" : model.Storeys[0].Name;
        AssertWritten(model.ToStepString(), null, listed);
        oldOpening.Filling = filling;
        model.AddElement(previousHost, model.Storeys.Single(s => s.Name == "Upper"));
        AssertWritten(model.ToStepString(), "Original opening", explicitContainer ? "Ground" : "Upper");

        // Extracted without its host, the filling loses the opening, so the copy keeps the container it had there.
        string copied = explicitContainer ? "Ground" : "Upper";
        var copy = model.Extract(e => e == filling).Extract(_ => true);
        var copiedFilling = Assert.Single(copy.AllElements);
        AssertWritten(copy.ToStepString(), null, copied);
        var copyHost = copy.AddExtrudedRectangle("Copy host", 200, 4000, 2700, storey: copy.AddStorey("Copy upper", 6000), ifcType: "IFCWALL");
        var copyOpening = copy.AddOpening(copyHost, "Copy opening",
            solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(200, 1000), 2200), filling: copiedFilling);
        AssertWritten(copy.ToStepString(), "Copy opening", explicitContainer ? "Ground" : "Copy upper");
        copyOpening.Filling = null;
        AssertWritten(copy.ToStepString(), null, copied);

        void AssertWritten(string saved, string? openingName, string containerName)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                var written = Read(saved);
                var product = Assert.Single(written.OfType("IFCDOOR"));
                Assert.Equal(originalDoor.GetString(0), product.GetString(0));
                var containment = Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(product.Id));
                var container = written.Find(containment.GetRef(5))!;
                var parentPlacement = written.Find(product.GetRef(5))!.GetRef(0);
                if (openingName is null)
                {
                    Assert.Empty(written.OfType("IFCRELFILLSELEMENT"));
                    Assert.Equal(container.GetRef(5), parentPlacement);
                }
                else
                {
                    var fills = Assert.Single(written.OfType("IFCRELFILLSELEMENT"));
                    var opening = written.Find(fills.GetRef(4))!;
                    Assert.Equal(openingName, opening.GetString(2));
                    Assert.Equal(product.Id, fills.GetRef(5));
                    Assert.Equal(opening.GetRef(5), parentPlacement);
                }
                Assert.Equal(containerName, container.GetString(2));
                saved = Open(saved).ToStepString();
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE")]
    [InlineData(IfcSchema.Ifc2x3, "IFCBUILDING")]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING")]
    public void Save_OpeningOnlyFillingInheritsTheWrittenHostContainer(IfcSchema schema, string containerType)
    {
        var source = Described(schema);
        source.BuildingOutsideSite = true;
        string step = source.ToStepString();
        var file = Read(step);
        var containment = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        var container = Assert.Single(file.OfType(containerType));
        var model = Open(ReplaceEntity(step, containment, string.Join(',', containment.Arguments.Take(5).Append($"#{container.Id}"))));
        var wall = Assert.Single(model.AllElements);
        string doorGuid = IfcGuid.NewGuid();
        var door = new IfcElement { Id = 8000, GlobalId = doorGuid, Name = "Door", IfcType = "IFCDOOR", Solid =
            new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(100, 900), depth: 2100) };
        model.AddOpening(wall, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(200, 1000), 2200), filling: door);
        Assert.DoesNotContain(door, model.AllElements);

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var written = Read(saved);
            var writtenContainer = Assert.Single(written.OfType(containerType));
            Assert.Equal("IFCPROJECT", WholeOf(written, BuildingGuid).Type);
            var host = Assert.Single(written.OfType("IFCWALL"));
            var filling = Assert.Single(written.OfType("IFCDOOR"));
            var opening = Assert.Single(written.OfType("IFCOPENINGELEMENT"));
            Assert.Equal(doorGuid, filling.GetString(0));
            AssertContainer(written, host, writtenContainer);
            var fillingContainment = Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(filling.Id));
            Assert.Equal(writtenContainer.Id, fillingContainment.GetRef(5));
            var fills = Assert.Single(written.OfType("IFCRELFILLSELEMENT"));
            Assert.Equal(opening.Id, fills.GetRef(4));
            Assert.Equal(filling.Id, fills.GetRef(5));
            Assert.Equal(opening.GetRef(5), written.Find(filling.GetRef(5))!.GetRef(0));
            Assert.Equal(host.GetRef(5), written.Find(opening.GetRef(5))!.GetRef(0));
            model = Open(saved);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_ConvertsWallWidthToTheRetainedProjectsUnit(IfcSchema schema)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        second.AddExtrudedRectangle("Wall", 200, 4000, 2700, ifcType: "IFCWALL");
        var merged = IfcPatch.Merge([first, Open(second.ToStepString())]);
        foreach (var model in new[] { merged, Open(merged.ToStepString()) })
        {
            Assert.Equal(IfcLengthUnit.Metre, model.LengthUnit);
            var mesh = Assert.Single(model.AllElements).GetEffectiveMesh()!;
            Assert.Equal(0.2, mesh.Vertices.Max(v => v.X) - mesh.Vertices.Min(v => v.X), 9);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCRELAGGREGATES", "inherit")]
    [InlineData(IfcSchema.Ifc4, "IFCRELAGGREGATES", "inherit")]
    [InlineData(IfcSchema.Ifc4, "IFCRELNESTS", "inherit")]
    [InlineData(IfcSchema.Ifc2x3, "IFCRELAGGREGATES", "storey override")]
    [InlineData(IfcSchema.Ifc4, "IFCRELNESTS", "storey override")]
    [InlineData(IfcSchema.Ifc2x3, "IFCRELAGGREGATES", "building override")]
    [InlineData(IfcSchema.Ifc4, "IFCRELNESTS", "building override")]
    [InlineData(IfcSchema.Ifc2x3, "IFCRELAGGREGATES", "room override")]
    [InlineData(IfcSchema.Ifc4, "IFCRELNESTS", "room override")]
    [InlineData(IfcSchema.Ifc2x3, "IFCRELAGGREGATES", "move host")]
    [InlineData(IfcSchema.Ifc4, "IFCRELNESTS", "move host")]
    [InlineData(IfcSchema.Ifc2x3, "IFCRELAGGREGATES", "move part")]
    [InlineData(IfcSchema.Ifc4, "IFCRELNESTS", "move part")]
    [InlineData(IfcSchema.Ifc2x3, "IFCRELAGGREGATES", "move copied host")]
    [InlineData(IfcSchema.Ifc4, "IFCRELNESTS", "move copied host")]
    public void Save_FlattenedPartsKeepTheirEffectiveContainer(IfcSchema schema, string decomposition, string scenario)
    {
        var authored = Described(schema, metres: true);
        var upper = authored.AddStorey("Upper", 3);
        authored.AddExtrudedRectangle("Part", 1, 2, 2, ifcType: "IFCWALL");
        authored.AddExtrudedRectangle("Subpart", 1, 2, 2, ifcType: "IFCWALL");
        authored.AddSpace("Room", storey: upper);
        string step = authored.ToStepString();
        var file = Read(step);
        var walls = file.OfType("IFCWALL").ToArray();
        var part = Assert.Single(walls, wall => wall.GetString(2) == "Part");
        var subpart = Assert.Single(walls, wall => wall.GetString(2) == "Subpart");
        var host = Assert.Single(walls, wall => wall.Id != part.Id && wall.Id != subpart.Id);
        var site = Assert.Single(file.OfType("IFCSITE"));
        var upperEntity = Assert.Single(file.OfType("IFCBUILDINGSTOREY"), storey => storey.GetString(2) == "Upper");
        var original = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        string owner = original.Arguments[1];
        var overrideContainer = scenario switch
        {
            "storey override" => upperEntity,
            "building override" => Assert.Single(file.OfType("IFCBUILDING")),
            "room override" => Assert.Single(file.OfType("IFCSPACE")),
            _ => null,
        };
        int hostContainer = scenario == "building override" ? upperEntity.Id : site.Id;
        step = ReplaceEntity(step, original, $"{original.Arguments[0]},{owner},$,$,(#{host.Id}),#{hostContainer}");
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900001={decomposition}('{IfcGuid.NewGuid()}',{owner},$,$,#{host.Id},(#{part.Id}));
            #900002={decomposition}('{IfcGuid.NewGuid()}',{owner},$,$,#{part.Id},(#{subpart.Id}));
            {(overrideContainer is null ? "" : $"#900003=IFCRELCONTAINEDINSPATIALSTRUCTURE('{IfcGuid.NewGuid()}',{owner},$,$,(#{part.Id}),#{overrideContainer.Id});")}

            """);
        var source = Open(step);
        var targetStorey = Assert.Single(source.Storeys, storey => storey.Name == "Upper");
        if (scenario == "move host")
            IfcApi.Spatial.AssignContainer(targetStorey, Assert.Single(source.AllElements, element => element.GlobalId == host.GetString(0)));
        if (scenario == "move part")
            source.AddElement(Assert.Single(source.AllElements, element => element.GlobalId == part.GetString(0)), targetStorey);

        foreach (var copy in new[] { source, IfcPatch.Extract(source, _ => true), IfcPatch.Merge([source, IfcModel.Create("Other", schema)]) })
        {
            var model = copy;
            if (scenario == "move copied host")
            {
                var destination = model.Storeys.Find(storey => storey.Name == "Upper") ?? model.AddStorey("Upper", 3);
                IfcApi.Spatial.AssignContainer(destination, Assert.Single(model.AllElements, element => element.GlobalId == host.GetString(0)));
            }
            for (int i = 0; i < 2; i++)
            {
                string saved = model.ToStepString();
                var written = Read(saved);
                var savedSite = Assert.Single(written.OfType("IFCSITE"));
                var savedUpper = scenario == "inherit" ? null :
                    Assert.Single(written.OfType("IFCBUILDINGSTOREY"), entity => entity.GetString(2) == "Upper");
                var expectedHost = scenario is "move host" or "move copied host" or "building override" ? savedUpper! : savedSite;
                var expectedPart = scenario switch
                {
                    "inherit" => savedSite,
                    "building override" => Assert.Single(written.OfType("IFCBUILDING")),
                    _ => savedUpper!,
                };
                AssertContainer(written, Assert.Single(written.OfType("IFCWALL"), wall => wall.GetString(0) == host.GetString(0)), expectedHost);
                foreach (var child in new[] { part, subpart })
                    AssertContainer(written, Assert.Single(written.OfType("IFCWALL"), wall => wall.GetString(0) == child.GetString(0)), expectedPart);
                model = Open(saved);
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_UnassignedPartsFollowAReattachedFilling(IfcSchema schema)
    {
        var authored = IfcModel.Create("Filling assembly", schema);
        var ground = authored.AddStorey("Ground", 0);
        var upper = authored.AddStorey("Upper", 3000);
        var door = authored.AddExtrudedRectangle("Door", 100, 900, 2100, storey: ground, ifcType: "IFCDOOR");
        foreach (string name in new[] { "Part", "Subpart", "Explicit part" })
            authored.AddExtrudedRectangle(name, 50, 100, 2100, storey: ground, ifcType: "IFCBUILDINGELEMENTPART");
        var previous = authored.AddExtrudedRectangle("Previous host", 200, 4000, 2700, storey: ground, ifcType: "IFCWALL");
        var next = authored.AddExtrudedRectangle("Next host", 200, 4000, 2700, storey: upper, ifcType: "IFCWALL");
        authored.AddOpening(previous, "Previous opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(200, 1000), 2200), filling: door);
        authored.AddOpening(next, "Next opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(200, 1000), 2200));
        string step = authored.ToStepString();
        var input = Read(step);
        var originalDoor = Assert.Single(input.OfType("IFCDOOR"));
        var host = Assert.Single(input.OfType("IFCWALL"), entity => entity.GetString(2) == previous.Name);
        var site = Assert.Single(input.OfType("IFCSITE"));
        var building = Assert.Single(input.OfType("IFCBUILDING"));
        var parts = input.OfType("IFCBUILDINGELEMENTPART").ToDictionary(entity => entity.GetString(2)!);
        var original = Assert.Single(input.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(host.Id));
        string owner = original.Arguments[1];
        step = ReplaceEntity(step, original, $"{original.Arguments[0]},{owner},$,$,(#{host.Id}),#{site.Id}");
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900001=IFCRELAGGREGATES('{IfcGuid.NewGuid()}',{owner},$,$,#{originalDoor.Id},(#{parts["Part"].Id},#{parts["Explicit part"].Id}));
            #900002=IFCRELAGGREGATES('{IfcGuid.NewGuid()}',{owner},$,$,#{parts["Part"].Id},(#{parts["Subpart"].Id}));
            #900003=IFCRELCONTAINEDINSPATIALSTRUCTURE('{IfcGuid.NewGuid()}',{owner},$,$,(#{parts["Explicit part"].Id}),#{building.Id});

            """);
        var model = Open(step);
        var oldOpening = Assert.Single(model.AllElements.Single(e => e.Name == previous.Name).Openings);
        var newOpening = Assert.Single(model.AllElements.Single(e => e.Name == next.Name).Openings);
        newOpening.Filling = Assert.IsType<IfcElement>(oldOpening.Filling);
        oldOpening.Filling = null;

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var written = Read(saved);
            var savedUpper = Assert.Single(written.OfType("IFCBUILDINGSTOREY"), e => e.GetString(2) == upper.Name);
            var savedBuilding = Assert.Single(written.OfType("IFCBUILDING"));
            var filling = Assert.Single(written.OfType("IFCDOOR"));
            Assert.Equal(originalDoor.GetString(0), filling.GetString(0));
            var fills = Assert.Single(written.OfType("IFCRELFILLSELEMENT"));
            var opening = Assert.Single(written.OfType("IFCOPENINGELEMENT"), entity => entity.GetString(2) == newOpening.Name);
            var savedHost = Assert.Single(written.OfType("IFCWALL"), entity => entity.GetString(2) == next.Name);
            Assert.Equal(opening.Id, fills.GetRef(4));
            Assert.Equal(filling.Id, fills.GetRef(5));
            Assert.Equal(opening.GetRef(5), written.Find(filling.GetRef(5))!.GetRef(0));
            Assert.Equal(savedHost.GetRef(5), written.Find(opening.GetRef(5))!.GetRef(0));
            var containment = Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(filling.Id));
            Assert.Equal(savedUpper.Id, containment.GetRef(5));
            foreach (var (name, part) in parts)
                AssertContainer(written, Assert.Single(written.OfType("IFCBUILDINGELEMENTPART"), e => e.GetString(0) == part.GetString(0)),
                    name == "Explicit part" ? savedBuilding : savedUpper);
            model = Open(saved);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, -3)]
    [InlineData(IfcSchema.Ifc2x3, 3)]
    [InlineData(IfcSchema.Ifc4, -3)]
    [InlineData(IfcSchema.Ifc4, 3)]
    public void Merge_KeepsTheRetainedSitesContentsInTheWrittenFallbackStorey(IfcSchema schema, int elevation)
    {
        var source = Open(WithTerrain(TranslatedSite(schema)));
        var other = IfcModel.Create("Other", schema);
        other.LengthUnit = source.LengthUnit;
        other.AddStorey("Other level", elevation);
        var merged = IfcPatch.Merge([source, other]);
        string expected = elevation < 0 ? "Other level" : source.Storeys[0].Name;
        Assert.Equal(expected, Assert.Single(merged.Storeys, storey => storey.Elements.Any(element => element.IfcType == "IFCSITE")).Name);

        string saved = merged.ToStepString();
        var file = Read(saved);
        var terrain = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY"));
        var site = Assert.Single(file.OfType("IFCSITE"));
        Assert.Equal(SiteGuid, site.GetString(0));
        AssertContainer(file, terrain, site);
        Assert.Equal(expected, Assert.Single(Open(saved).Storeys, storey =>
            storey.Elements.Any(element => element.GlobalId == terrain.GetString(0))).Name);
    }

    // The retained site has no place in a model merged after a site-free one, but its building does
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_ContainsOnlyBuildingMembersDirectlyWhenTheFirstInputHasNoSite(IfcSchema schema)
    {
        var empty = IfcModel.Create("Site-free", schema);
        empty.LengthUnit = IfcLengthUnit.Metre;
        empty.SiteOmitted = true;
        empty.BuildingOutsideSite = true;
        empty.AddStorey("Basement", -3);
        var siteFree = Open(empty.ToStepString());
        Assert.False(siteFree.WritesSite);

        var authored = IfcModel.Create("Members", schema);
        authored.LengthUnit = IfcLengthUnit.Metre;
        authored.SiteOrigin = new IfcVector3(32, 48, 6);
        var siteWall = authored.AddExtrudedRectangle("Site wall", 1, 4, 3, ifcType: "IFCWALL");
        authored.AddExtrudedRectangle("Part", 1, 1, 1, ifcType: "IFCBUILDINGELEMENTPROXY");
        var door = authored.AddExtrudedRectangle("Door", 1, 1, 2, ifcType: "IFCDOOR");
        authored.AddExtrudedRectangle("Building wall", 1, 2, 3, ifcType: "IFCWALL");
        authored.AddOpening(siteWall, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 1), 2), filling: door);
        string step = authored.ToStepString();
        var input = Read(step);
        var walls = input.OfType("IFCWALL").ToDictionary(entity => entity.GetString(2)!);
        int part = Assert.Single(input.OfType("IFCBUILDINGELEMENTPROXY")).Id;
        var relation = Assert.Single(input.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        string owner = relation.Arguments[1];
        step = ReplaceEntity(step, relation,
            $"{relation.Arguments[0]},{owner},$,$,(#{walls["Site wall"].Id}),#{Assert.Single(input.OfType("IFCSITE")).Id}");
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900001=IFCRELCONTAINEDINSPATIALSTRUCTURE('{IfcGuid.NewGuid()}',{owner},$,$,(#{walls["Building wall"].Id}),#{Assert.Single(input.OfType("IFCBUILDING")).Id});
            #900002=IFCRELAGGREGATES('{IfcGuid.NewGuid()}',{owner},$,$,#{walls["Site wall"].Id},(#{part}));

            """);
        var members = Open(step);
        var expected = members.AllElements.ToDictionary(element => element.GlobalId!, element => element.GetEffectiveMesh()!.Vertices.ToArray());
        // Read from the file, the site and building members are listed in its first storey
        string listed = members.Storeys[0].Name;

        var merged = IfcPatch.Merge([siteFree, members]);
        // The merged model has a storey below that one: a restored member would be listed there, but the site's cannot be
        Assert.NotEqual(listed, merged.Storeys[0].Name);
        foreach (var copy in new[] { merged, IfcPatch.Extract(merged, _ => true) })
        {
            var model = copy;
            for (int pass = 0; pass < 2; pass++)
            {
                string saved = model.ToStepString();
                var written = Read(saved);
                Assert.Empty(written.OfType("IFCSITE"));
                AssertUniqueRootIds(written);
                var building = Assert.Single(written.OfType("IFCBUILDING"));
                var storey = Assert.Single(written.OfType("IFCBUILDINGSTOREY"), entity => entity.GetString(2) == listed);
                StepEntity Product(string type, string name) =>
                    Assert.Single(written.OfType(type), entity => entity.GetString(2) == name);
                AssertContainer(written, Product("IFCWALL", "Building wall"), building);
                AssertContainer(written, Product("IFCWALL", "Site wall"), storey);
                AssertContainer(written, Product("IFCBUILDINGELEMENTPROXY", "Part"), storey);
                var filling = Product("IFCDOOR", "Door");
                Assert.Equal(storey.Id, Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"),
                    rel => rel.GetRefList(4).Contains(filling.Id)).GetRef(5));
                if (pass == 0)
                    foreach (string name in new[] { "Site wall", "Part" })
                        Assert.Contains(model.SaveWarnings, warning => warning.Contains($"'{name}'", StringComparison.Ordinal) &&
                            warning.Contains("writes no site", StringComparison.Ordinal));
                model = Open(saved);
                foreach (var element in model.AllElements)
                    Assert.Equal(expected[element.GlobalId!], element.GetEffectiveMesh()!.Vertices.ToArray());
            }
        }
    }

    // Parts of a filling that only its opening holds are contained where the filling is, with its host, also when
    // that filling fills an opening of another such filling
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_PartsOfAnOpeningOnlyFillingFollowItsHost(IfcSchema schema, bool nested)
    {
        var authored = Described(schema, metres: true);
        authored.AddExtrudedRectangle("Door", 1, 1, 2, ifcType: "IFCDOOR");
        if (nested) authored.AddExtrudedRectangle("Glazing", 1, 1, 1, ifcType: "IFCWINDOW");
        authored.AddExtrudedRectangle("Part", 1, 1, 1, ifcType: "IFCBUILDINGELEMENTPROXY");
        string step = authored.ToStepString();
        var input = Read(step);
        var wall = Assert.Single(input.OfType("IFCWALL"));
        var whole = Assert.Single(input.OfType(nested ? "IFCWINDOW" : "IFCDOOR"));
        var part = Assert.Single(input.OfType("IFCBUILDINGELEMENTPROXY"));
        var relation = Assert.Single(input.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        string owner = relation.Arguments[1];
        step = ReplaceEntity(step, relation,
            $"{relation.Arguments[0]},{owner},$,$,(#{wall.Id}),#{Assert.Single(input.OfType("IFCSITE")).Id}");
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#900001=IFCRELAGGREGATES('{IfcGuid.NewGuid()}',{owner},$,$,#{whole.Id},(#{part.Id}));\n");

        var model = Open(step);
        var host = Assert.Single(model.AllElements, element => element.IfcType == "IFCWALL");
        var door = Assert.Single(model.AllElements, element => element.IfcType == "IFCDOOR");
        var glazing = model.AllElements.SingleOrDefault(element => element.IfcType == "IFCWINDOW");
        Assert.True(model.Storeys[0].Elements.Remove(door));
        model.AddOpening(host, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 1), 2), filling: door);
        if (glazing is not null)
        {
            Assert.True(model.Storeys[0].Elements.Remove(glazing));
            model.AddOpening(door, "Inner opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 1), 1),
                filling: glazing);
        }
        Check(model.ToStepString(), "IFCSITE");
        Check(IfcPatch.Extract(model, _ => true).ToStepString(), "IFCSITE");

        IfcApi.Spatial.AssignContainer(model.AddStorey("Upper", 3), host);
        Check(model.ToStepString(), "IFCBUILDINGSTOREY");
        Check(IfcPatch.Extract(model, _ => true).ToStepString(), "IFCBUILDINGSTOREY");

        void Check(string saved, string containerType)
        {
            var written = Read(saved);
            var container = Assert.Single(written.OfType(containerType),
                entity => containerType != "IFCBUILDINGSTOREY" || entity.GetString(2) == "Upper");
            AssertContainer(written, Assert.Single(written.OfType("IFCBUILDINGELEMENTPROXY")), container);
            // A filling is placed from its opening, so only its containment follows the host
            var fillings = written.OfType("IFCDOOR").Concat(written.OfType("IFCWINDOW")).ToList();
            Assert.Equal(nested ? 2 : 1, fillings.Count);
            foreach (var id in fillings.Select(filling => filling.Id))
                Assert.Equal(container.Id, Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"),
                    rel => rel.GetRefList(4).Contains(id)).GetRef(5));
        }
    }

    // The body of the retained site is read as an element, and the site's own products follow it
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCRELAGGREGATES")]
    [InlineData(IfcSchema.Ifc4, "IFCRELNESTS")]
    public void Save_PartsOfTheSitesBodyFollowIt(IfcSchema schema, string decomposition)
    {
        var authored = Described(schema, metres: true);
        authored.SiteOrigin = new IfcVector3(32, 48, 6);
        authored.AddExtrudedRectangle("Part", 1, 1, 1, ifcType: "IFCWALL");
        string step = authored.ToStepString();
        var input = Read(step);
        var walls = input.OfType("IFCWALL").ToDictionary(entity => entity.GetString(2)!);
        var site = Assert.Single(input.OfType("IFCSITE"));
        var relation = Assert.Single(input.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        string owner = relation.Arguments[1];
        step = ReplaceEntity(step, relation, string.Join(',', relation.Arguments.Take(4).Append($"(#{walls["Wall"].Id})")
            .Append(relation.GetRaw(5)!)));
        // The site's shape shares the wall's body item through a representation of its own
        var body = input.Find(Assert.Single(input.Find(walls["Wall"].GetRef(6))!.GetRefList(2)))!;
        var arguments = site.Arguments.ToArray();
        arguments[6] = "#900030";
        step = ReplaceEntity(step, site, string.Join(',', arguments));
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900030=IFCPRODUCTDEFINITIONSHAPE($,$,(#900031));
            #900031={body.Type}({body.RawArgs});
            #900032={decomposition}('{IfcGuid.NewGuid()}',{owner},$,$,#{site.Id},(#{walls["Part"].Id}));

            """);

        var source = Open(step);
        var expected = Assert.Single(source.AllElements, element => element.Name == "Part").GetEffectiveMesh()!.Vertices.ToArray();
        foreach (var copy in new[] { source, IfcPatch.Extract(source, _ => true), IfcPatch.Merge([source, IfcModel.Create("Other", schema)]) })
        {
            var model = copy;
            for (int pass = 0; pass < 2; pass++)
            {
                string saved = model.ToStepString();
                var written = Read(saved);
                AssertContainer(written, Assert.Single(written.OfType("IFCWALL"), entity => entity.GetString(2) == "Part"),
                    Assert.Single(written.OfType("IFCSITE")));
                model = Open(saved);
                Assert.Equal(expected, Assert.Single(model.AllElements, element => element.Name == "Part").GetEffectiveMesh()!.Vertices.ToArray());
            }
        }

        var moved = Open(step);
        IfcApi.Spatial.AssignContainer(moved.AddStorey("Upper", 3), Assert.Single(moved.AllElements, element => element.IfcType == "IFCSITE"));
        var result = Read(moved.ToStepString());
        AssertContainer(result, Assert.Single(result.OfType("IFCWALL"), entity => entity.GetString(2) == "Part"),
            Assert.Single(result.OfType("IFCBUILDINGSTOREY"), entity => entity.GetString(2) == "Upper"));
    }

    private static (double X, double Y, double Z) PlacementOrigin(StepFile file, int? id)
    {
        if (id is null) return default;
        var placement = file.Find(id)!;
        var axis = file.Find(placement.GetRef(1))!;
        var point = file.Find(axis.GetRef(0))!;
        var values = StepEntity.ParseArguments(point.Arguments[0][1..^1]);
        var parent = PlacementOrigin(file, placement.GetRef(0));
        return (parent.X + double.Parse(values[0], System.Globalization.CultureInfo.InvariantCulture),
                parent.Y + double.Parse(values[1], System.Globalization.CultureInfo.InvariantCulture),
                parent.Z + double.Parse(values[2], System.Globalization.CultureInfo.InvariantCulture));
    }

    private static string ReplaceEntity(string step, StepEntity entity, string arguments) =>
        step.Replace($"#{entity.Id}={entity.Type}({entity.RawArgs});", $"#{entity.Id}={entity.Type}({arguments});", StringComparison.Ordinal);

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ScaleModel_ConvertsTheSitePlacementAndSpatialElevationsWithTheWall(IfcSchema schema)
    {
        var source = Described(schema);
        source.SiteOrigin = new IfcVector3(32000, 48000, 6000);
        source.AddExtrudedRectangle("Site Wall", 1000, 2000, 3000, new IfcVector3(32500, 48000, 6000), ifcType: "IFCWALL");
        var model = Open(source.ToStepString());
        Assert.Equal(IfcLengthUnit.Millimetre, model.LengthUnit);
        IfcPatch.ScaleModel(model, 0.001);
        model.LengthUnit = IfcLengthUnit.Metre;

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var file = Read(saved);
            var site = Assert.Single(file.OfType("IFCSITE"));
            var origin = PlacementOrigin(file, site.GetRef(5));
            Assert.Equal((32d, 48d, 6d), origin);
            Assert.Equal("(44,48,20,0)", site.Arguments[9]);
            model = Open(saved);
            Assert.Equal(IfcLengthUnit.Metre, model.LengthUnit);
            Assert.Equal(117, model.SiteRefElevation);
            Assert.Equal(117.5, model.BuildingElevationOfRefHeight!.Value, 10);
            Assert.Equal(116.8, model.BuildingElevationOfTerrain!.Value, 10);
            var wall = Assert.Single(model.AllElements, e => e.Name == "Site Wall").GetEffectiveMesh()!;
            Assert.Equal(32, wall.Vertices.Min(v => v.X));
            Assert.Equal(0, wall.Vertices.Min(v => v.X) - origin.X);
            Assert.Equal(33, wall.Vertices.Max(v => v.X));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ScaleModel_ConvertsPlacedPortsWithTheirHostsAndKeepsOmittedPlacements(IfcSchema schema)
    {
        var source = IfcModel.Create("Port datum", schema);
        source.LengthUnit = IfcLengthUnit.Millimetre;
        source.SiteOrigin = new IfcVector3(32000, 48000, 6000);
        var duct = source.AddExtrudedRectangle("Duct", 1000, 2000, 3000, position: source.SiteOrigin.Value,
            ifcType: schema == IfcSchema.Ifc4 ? "IFCDUCTSEGMENT" : "IFCFLOWSEGMENT");
        var placed = IfcModel.AddDistributionPort(duct, "Placed", IfcFlowDirection.Sink, new(32000, 48000, 7000));
        placed.Direction = IfcVector3.UnitY;
        var omitted = IfcModel.AddDistributionPort(duct, "Omitted", IfcFlowDirection.Source, IfcVector3.Zero);
        omitted.HasPlacement = false;
        var model = Open(source.ToStepString());
        // The same object can appear more than once in the mutable port list.
        var port = Assert.Single(model.AllPorts, p => p.Name == "Placed");
        var host = Assert.Single(model.AllElements);
        host.Ports.Add(port);
        IfcPatch.ScaleModel(model, 0.001);
        host.Ports.RemoveAt(host.Ports.Count - 1);
        model.LengthUnit = IfcLengthUnit.Metre;

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var file = Read(saved);
            Assert.Equal((32d, 48d, 6d), PlacementOrigin(file, Assert.Single(file.OfType("IFCSITE")).GetRef(5)));
            var writtenPort = Assert.Single(file.OfType("IFCDISTRIBUTIONPORT"), p => p.GetString(2) == "Placed");
            var writtenDuct = Assert.Single(file.OfType(duct.IfcType));
            Assert.Equal(writtenDuct.GetRef(5), file.Find(writtenPort.GetRef(5))!.GetRef(0));
            Assert.Equal((32d, 48d, 7d), PlacementOrigin(file, writtenPort.GetRef(5)));
            Assert.Null(Assert.Single(file.OfType("IFCDISTRIBUTIONPORT"), p => p.GetString(2) == "Omitted").GetRef(5));
            model = Open(saved);
            Assert.Equal(IfcLengthUnit.Metre, model.LengthUnit);
            var reopened = Assert.Single(model.AllPorts, p => p.Name == "Placed");
            Assert.Equal(new IfcVector3(32, 48, 7), reopened.Position);
            Assert.Equal(IfcVector3.UnitY, reopened.Direction);
            var body = Assert.Single(model.AllElements).GetEffectiveMesh()!;
            Assert.Equal(31.5, body.Vertices.Min(v => v.X));
            Assert.Equal(9, body.Vertices.Max(v => v.Z));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, -1d)]
    [InlineData(IfcSchema.Ifc4, -1d)]
    [InlineData(IfcSchema.Ifc2x3, 2d)]
    [InlineData(IfcSchema.Ifc4, 2d)]
    public void ScaleModel_KeepsTheSourcePortPointingOutOfTheDuct(IfcSchema schema, double factor)
    {
        var source = IfcModel.Create("Port frame", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        var duct = source.AddExtrudedRectangle("Duct", 1, 2, 3, IfcVector3.Zero,
            ifcType: schema == IfcSchema.Ifc4 ? "IFCDUCTSEGMENT" : "IFCFLOWSEGMENT");
        duct.Ports.Add(new IfcDistributionPort("Outlet", IfcFlowDirection.Source, new(0, 0, 3), IfcVector3.UnitZ)
        {
            HostElement = duct,
            ReferenceDirection = IfcVector3.UnitY,
        });
        var model = Open(source.ToStepString());
        IfcPatch.ScaleModel(model, factor);

        var reopened = Open(model.ToStepString());
        var port = Assert.Single(reopened.AllPorts);
        var mesh = Assert.Single(reopened.AllElements).GetEffectiveMesh()!;
        Assert.Equal(new IfcVector3(0, 0, 3 * factor), port.Position);
        Assert.Equal(Math.Min(0, port.Position.Z), mesh.Vertices.Min(v => v.Z));
        Assert.Equal(Math.Max(0, port.Position.Z), mesh.Vertices.Max(v => v.Z));
        Assert.Equal(Math.Sign(factor) * IfcVector3.UnitZ, port.Direction);
        Assert.Equal(Math.Sign(factor) * IfcVector3.UnitY, port.ReferenceDirection);
        Assert.Equal(IfcFlowDirection.Source, port.FlowDirection);
    }

    [Theory]
    [InlineData(double.MaxValue, 2d)]
    [InlineData(double.Epsilon, 0.5d)]
    public void ScaleModel_LeavesPortsAndGeometryUnchangedWhenAPortCannotBeScaled(double x, double factor)
    {
        var model = Described(IfcSchema.Ifc4);
        model.SiteOrigin = new IfcVector3(100, 200, 300);
        var host = Assert.Single(model.AllElements);
        var solid = host.Solid;
        var valid = IfcModel.AddDistributionPort(host, "Valid", IfcFlowDirection.Source, new(1, 2, 3));
        var invalid = IfcModel.AddDistributionPort(host, "Out of range", IfcFlowDirection.Sink, new(x, 0, 0));

        var error = Assert.Throws<InvalidDataException>(() => IfcPatch.ScaleModel(model, factor));
        Assert.Contains("port 'Out of range'", error.Message);
        Assert.Equal(new IfcVector3(100, 200, 300), model.SiteOrigin);
        Assert.Equal(117000, model.SiteRefElevation);
        Assert.Same(solid, host.Solid);
        Assert.Equal(new IfcVector3(1, 2, 3), valid.Position);
        Assert.Equal(new IfcVector3(x, 0, 0), invalid.Position);
    }

    [Theory]
    [InlineData("site origin", 2d)]
    [InlineData("site reference elevation", 0.5d)]
    [InlineData("building reference height", 2d)]
    [InlineData("building terrain elevation", 2d)]
    public void ScaleModel_LeavesSpatialContextAndGeometryUnchangedWhenALengthCannotBeScaled(string field, double factor)
    {
        var model = Described(IfcSchema.Ifc4);
        if (field == "site origin") model.SiteOrigin = new IfcVector3(double.MaxValue, 0, 0);
        if (field == "site reference elevation") model.SiteRefElevation = double.Epsilon;
        if (field == "building reference height") model.BuildingElevationOfRefHeight = double.MaxValue;
        if (field == "building terrain elevation") model.BuildingElevationOfTerrain = double.MaxValue;
        var lengths = (model.SiteOrigin, model.SiteRefElevation, model.BuildingElevationOfRefHeight, model.BuildingElevationOfTerrain);
        var wall = Assert.Single(model.AllElements);
        var solid = wall.Solid;
        Assert.Contains(field, Assert.Throws<InvalidDataException>(() => IfcPatch.ScaleModel(model, factor)).Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(lengths, (model.SiteOrigin, model.SiteRefElevation, model.BuildingElevationOfRefHeight, model.BuildingElevationOfTerrain));
        Assert.Same(solid, wall.Solid);
    }

    private static string TranslatedSite(IfcSchema schema)
    {
        var model = Described(schema, metres: true);
        model.SiteRefElevation = 117;
        model.BuildingElevationOfRefHeight = 119;
        string step = model.ToStepString();
        var file = Read(step);
        var site = Assert.Single(file.OfType("IFCSITE"));
        var building = Assert.Single(file.OfType("IFCBUILDING"));
        step = ReplaceEntity(step, file.Find(site.GetRef(5))!, "$,#900002");
        step = ReplaceEntity(step, file.Find(building.GetRef(5))!, $"#{site.GetRef(5)},#900004");
        return step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), """
            #900001=IFCCARTESIANPOINT((32.,48.,6.));
            #900002=IFCAXIS2PLACEMENT3D(#900001,#900007,#900005);
            #900003=IFCCARTESIANPOINT((0.,0.,2.));
            #900004=IFCAXIS2PLACEMENT3D(#900003,$,$);
            #900005=IFCDIRECTION((1.,0.,0.));
            #900006=IFCDIRECTION((1.,0.));
            #900007=IFCDIRECTION((0.,0.,1.));

            """);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ResetCoordinates_MovesSiteOriginWithTheBody(IfcSchema schema)
    {
        string input = TranslatedSite(schema).Replace("((32.,48.,6.))", "((20000.,48.,6.))", StringComparison.Ordinal);
        var model = Open(input);
        var wall = Assert.Single(model.AllElements);
        // Isolate the mesh path from any change in the retained sweep writer.
        wall.Solid = null;
        wall.Mesh = IfcTransform.Translation(new IfcVector3(0.125, -0.25, 0)).ApplyTo(wall.Mesh!);
        AssertReference(model.ToStepString(), IfcVector3.Zero);

        Assert.True(model.ResetCoordinates(out var offset));
        Assert.Equal(new IfcVector3(-20000.125, -47.75, 0), offset);
        string saved = model.ToStepString();
        AssertReference(saved, offset);
        var reopened = Open(saved);
        Assert.False(reopened.ResetCoordinates(out _));
        AssertReference(reopened.ToStepString(), offset);

        static void AssertReference(string step, IfcVector3 offset)
        {
            var file = Read(step);
            var site = Assert.Single(file.OfType("IFCSITE"));
            var origin = PlacementOrigin(file, site.GetRef(5));
            Assert.Equal((20000 + offset.X, 48 + offset.Y, 6d), origin);
            Assert.Equal(["(44,48,20,0)", "(-20,-27,-30)", "117."], Args(site, 9, 10, 11));
            var mesh = Assert.Single(Open(step).AllElements).GetEffectiveMesh()!;
            Assert.Equal(-0.375, mesh.Vertices.Min(v => v.X) - origin.X, 9);
            Assert.Equal(-1.25, mesh.Vertices.Min(v => v.Y) - origin.Y, 9);
            Assert.Equal(2d, mesh.Vertices.Min(v => v.Z) - origin.Z, 9);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void ResetCoordinates_KeepsPortAndDuctOffsetsFromTheSite(IfcSchema schema, bool withPlacement)
    {
        var authored = IfcModel.Create("Port datum", schema);
        authored.LengthUnit = IfcLengthUnit.Metre;
        var siteOrigin = new IfcVector3(32000, 48000, 6);
        authored.SiteOrigin = siteOrigin;
        authored.SiteRefElevation = 117;
        var duct = authored.AddExtrudedRectangle("Duct", 1, 2, 3, position: siteOrigin,
            ifcType: schema == IfcSchema.Ifc4 ? "IFCDUCTSEGMENT" : "IFCFLOWSEGMENT");
        var port = IfcModel.AddDistributionPort(duct, "Inlet", IfcFlowDirection.Sink, siteOrigin + IfcVector3.UnitZ);
        port.HasPlacement = withPlacement;
        var model = Open(authored.ToStepString());
        AssertOffset(model, siteOrigin);
        Assert.True(model.ResetCoordinates(out var offset));
        Assert.Equal(new IfcVector3(-32000, -48000, 0), offset);

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var file = Read(saved);
            var site = Assert.Single(file.OfType("IFCSITE"));
            var (x, y, z) = PlacementOrigin(file, site.GetRef(5));
            Assert.Equal("117.", site.GetRaw(11));
            Assert.Equal(withPlacement, Assert.Single(file.OfType("IFCDISTRIBUTIONPORT")).GetRef(5).HasValue);
            model = Open(saved);
            AssertOffset(model, new IfcVector3(x, y, z));
        }

        void AssertOffset(IfcModel opened, IfcVector3 origin)
        {
            var vertices = Assert.Single(opened.AllElements).GetEffectiveMesh()!.Vertices;
            var min = new IfcVector3(vertices.Min(v => v.X), vertices.Min(v => v.Y), vertices.Min(v => v.Z));
            Assert.Equal(new IfcVector3(-0.5, -1, 0), min - origin);
            var reopened = Assert.Single(opened.AllPorts);
            Assert.Equal(withPlacement, reopened.HasPlacement);
            if (withPlacement) Assert.Equal(IfcVector3.UnitZ, reopened.Position - origin);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 20000d, 0.00004, true)]
    [InlineData(IfcSchema.Ifc2x3, 2e12, 0.00004, false)]
    [InlineData(IfcSchema.Ifc4, 20000d, 0.00004, true)]
    [InlineData(IfcSchema.Ifc4, 2e12, 0.00004, false)]
    [InlineData(IfcSchema.Ifc4, 2e12, 0.0003, false)]
    [InlineData(IfcSchema.Ifc4, 2e12, 0.125, true)]
    public void ResetCoordinates_PreservesPortSeparationFromTheSite(IfcSchema schema, double bodyX, double separation, bool canReset)
    {
        var authored = IfcModel.Create("Port datum", schema);
        authored.LengthUnit = IfcLengthUnit.Metre;
        authored.SiteRefLatitude = [44, 48, 20];
        var duct = authored.AddExtrudedRectangle("Duct", 1, 2, 3, position: new(bodyX, 0, 0),
            ifcType: schema == IfcSchema.Ifc4 ? "IFCDUCTSEGMENT" : "IFCFLOWSEGMENT");
        IfcModel.AddDistributionPort(duct, "Inlet", IfcFlowDirection.Sink, new(separation, 0, 1));

        var model = Open(authored.ToStepString());
        var element = Assert.Single(model.AllElements);
        var before = element.GetEffectiveMesh()!.Vertices.ToArray();
        Assert.Equal(IfcVector3.Zero, model.SiteOrigin);
        Assert.Equal(separation, Assert.Single(model.AllPorts).Position.X);
        Assert.Equal(canReset, model.ResetCoordinates(out var offset));
        Assert.Equal(canReset ? new IfcVector3(-bodyX, 0, 0) : IfcVector3.Zero, offset);
        Assert.Equal(before.Select(v => v + offset), element.GetEffectiveMesh()!.Vertices);
        Assert.Equal(new IfcVector3(separation, 0, 1) + offset, Assert.Single(model.AllPorts).Position);
        Assert.Equal(offset, model.SiteOrigin);

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var file = Read(saved);
            var site = Assert.Single(file.OfType("IFCSITE"));
            var port = Assert.Single(file.OfType("IFCDISTRIBUTIONPORT"));
            Assert.Equal("(44,48,20)", site.GetRaw(9));
            var siteOrigin = PlacementOrigin(file, site.GetRef(5));
            var portOrigin = PlacementOrigin(file, port.GetRef(5));
            Assert.Equal(offset.X, siteOrigin.X);
            Assert.InRange(portOrigin.X - siteOrigin.X, separation - 1e-11, separation + 1e-11);
            model = Open(saved);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 20000d, true)]
    [InlineData(IfcSchema.Ifc2x3, 2e12, false)]
    [InlineData(IfcSchema.Ifc4, 20000d, true)]
    [InlineData(IfcSchema.Ifc4, 2e12, false)]
    public void ResetCoordinates_PreservesPanelSeparationFromTheSite(IfcSchema schema, double farX, bool canReset)
    {
        const double separation = 0.00004;
        var authored = IfcModel.Create("Panel datum", schema);
        authored.LengthUnit = IfcLengthUnit.Metre;
        authored.SiteRefLatitude = [44, 48, 20];
        AddPanel("Near", 1, separation);
        AddPanel("Far", 2, farX);

        var model = Open(authored.ToStepString());
        var near = model.AllElements.Single(e => e.Name == "Near");
        var far = model.AllElements.Single(e => e.Name == "Far");
        var nearBefore = near.Mesh!;
        var farBefore = far.Mesh!;
        Assert.Equal(IfcVector3.Zero, model.SiteOrigin);
        Assert.All(nearBefore.Vertices, v => Assert.Equal(separation, v.X));
        Assert.Equal(canReset, model.ResetCoordinates(out var offset));
        if (canReset)
            Assert.Equal(new IfcVector3(-(farX + separation) * 0.5, -0.5, 0), offset);
        else
        {
            Assert.Equal(IfcVector3.Zero, offset);
            Assert.Same(nearBefore, near.Mesh);
            Assert.Same(farBefore, far.Mesh);
        }
        Assert.Equal(offset, model.SiteOrigin);

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var file = Read(saved);
            var site = Assert.Single(file.OfType("IFCSITE"));
            double siteX = PlacementOrigin(file, site.GetRef(5)).X;
            Assert.Equal(offset.X, siteX);
            Assert.Equal("(44,48,20)", site.GetRaw(9));
            model = Open(saved);
            var panel = model.AllElements.Single(e => e.Name == "Near").Mesh!;
            Assert.Equal(4, panel.Vertices.Count);
            Assert.Equal(2, panel.TriangleCount);
            Assert.All(panel.Vertices, v => Assert.InRange(v.X - siteX, separation - 1e-11, separation + 1e-11));
        }

        void AddPanel(string name, int id, double x) => authored.AddElement(new IfcElement
        {
            Id = id, Name = name,
            Mesh = IfcMesh.Create(id, name, [new(x, 0, 0), new(x, 1, 0), new(x, 1, 1), new(x, 0, 1)], [0, 1, 2, 0, 2, 3]),
        });
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0.00004)]
    [InlineData(IfcSchema.Ifc4, 0.00004)]
    [InlineData(IfcSchema.Ifc4, 0.0)]
    public void ResetCoordinates_DoesNotUseASiteDatumInASiteFreeProject(IfcSchema schema, double nearX)
    {
        const double farX = 2e12;
        var authored = IfcModel.Create("Panels without a site", schema);
        authored.LengthUnit = IfcLengthUnit.Metre;
        authored.SiteOmitted = true;
        authored.BuildingOutsideSite = true;
        AddPanel("Near", nearX);
        AddPanel("Far", farX);
        var model = Open(authored.ToStepString());
        Assert.True(model.ResetCoordinates(out var offset));
        Assert.Equal(new IfcVector3(-(farX + nearX) * 0.5, -1, 0), offset);

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var file = Read(saved);
            Assert.Empty(file.OfType("IFCSITE"));
            var building = Assert.Single(file.OfType("IFCBUILDING"));
            Assert.Equal("IFCPROJECT", WholeOf(file, building.GetString(0)!).Type);
            model = Open(saved);
            Assert.Equal(2, model.AllElements.Count());
            foreach (var element in model.AllElements)
            {
                var mesh = element.GetEffectiveMesh()!;
                Assert.Equal(1, mesh.TriangleCount);
                var a = mesh.Vertices[mesh.Indices[0]];
                var b = mesh.Vertices[mesh.Indices[1]];
                var c = mesh.Vertices[mesh.Indices[2]];
                Assert.Equal(3d, IfcVector3.Cross(b - a, c - a).Length * 0.5);
                Assert.All(mesh.Vertices, vertex => Assert.Equal((element.Name == "Near" ? nearX : farX) + offset.X, vertex.X));
            }
        }

        void AddPanel(string name, double x) => authored.AddMesh(name, [new(x, 0, 0), new(x, 2, 0), new(x, 0, 3)], [0, 1, 2],
            ifcType: "IFCBUILDINGELEMENTPROXY");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "default")]
    [InlineData(IfcSchema.Ifc4, "default")]
    [InlineData(IfcSchema.Ifc2x3, "imported")]
    [InlineData(IfcSchema.Ifc4, "imported")]
    [InlineData(IfcSchema.Ifc2x3, "named")]
    [InlineData(IfcSchema.Ifc4, "named")]
    [InlineData(IfcSchema.Ifc4, "extracted default")]
    [InlineData(IfcSchema.Ifc4, "extracted imported")]
    [InlineData(IfcSchema.Ifc4, "merged default")]
    [InlineData(IfcSchema.Ifc4, "merged imported")]
    public void ResetCoordinates_DistinguishesRetainedAndSynthesizedSites(IfcSchema schema, string provenance)
    {
        const double nearX = 0.00004, farX = 2e12;
        var model = IfcModel.Create("Panels", schema);
        model.LengthUnit = IfcLengthUnit.Metre;
        AddPanel("Near", nearX);
        AddPanel("Far", farX);

        if (provenance == "named") model.SiteName = "Survey site";
        if (provenance.EndsWith("imported", StringComparison.Ordinal))
        {
            // A source site need not carry geographic angles, elevations or an authored name.
            model = Open(model.ToStepString());
            model.SiteGlobalId = null;
        }
        if (provenance.StartsWith("extracted", StringComparison.Ordinal)) model = IfcPatch.Extract(model, _ => true);
        if (provenance.StartsWith("merged", StringComparison.Ordinal)) model = IfcPatch.Merge([model]);

        var nearBefore = model.AllElements.Single(e => e.Name == "Near").GetEffectiveMesh()!;
        bool canReset = provenance.EndsWith("default", StringComparison.Ordinal);
        Assert.Equal(canReset, model.ResetCoordinates(out var offset));
        Assert.Equal(canReset ? new IfcVector3(-farX * 0.5, -0.5, 0) : IfcVector3.Zero, offset);
        if (!canReset) Assert.Same(nearBefore, model.AllElements.Single(e => e.Name == "Near").GetEffectiveMesh());

        string saved = model.ToStepString();
        var file = Read(saved);
        var site = Assert.Single(file.OfType("IFCSITE"));
        Assert.Equal((0d, 0d, 0d), PlacementOrigin(file, site.GetRef(5)));
        var panel = Open(saved).AllElements.Single(e => e.Name == "Near").GetEffectiveMesh()!;
        Assert.All(panel.Vertices, v => Assert.Equal(nearX + offset.X, v.X));
        Assert.Equal(2, panel.TriangleCount);
        double area = 0;
        for (int i = 0; i < panel.Indices.Count; i += 3)
        {
            var a = panel.Vertices[panel.Indices[i]];
            var b = panel.Vertices[panel.Indices[i + 1]];
            var c = panel.Vertices[panel.Indices[i + 2]];
            area += IfcVector3.Cross(b - a, c - a).Length * 0.5;
        }
        Assert.Equal(1, area);

        void AddPanel(string name, double x) => model.AddMesh(name, [new(x, 0, 0), new(x, 1, 0), new(x, 1, 1), new(x, 0, 1)],
            [0, 1, 2, 0, 2, 3], ifcType: "IFCBUILDINGELEMENTPROXY");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_TranslatedSiteAcceptsPrintSeparators(IfcSchema schema, bool decorateAggregate)
    {
        string plain = TranslatedSite(schema);
        string decorated = decorateAggregate
            ? plain.Replace("((32.,48.,6.))", "(\\N\\ (32. \\F\\,48.,\\N\\ 6.) \\F\\)", StringComparison.Ordinal)
            : plain.Replace("(#900001,#900007,#900005)", "(\\N\\ #900001,#900007,\\F\\ #900005 \\N\\)", StringComparison.Ordinal)
                .Replace("($,#900002)", "(\\F\\ $,\\N\\ #900002 \\F\\)", StringComparison.Ordinal);
        var expected = Assert.Single(Open(plain).AllElements).GetEffectiveMesh()!.Vertices.ToArray();
        var model = Open(decorated);
        string saved = model.ToStepString();
        var file = Read(saved);
        var site = Assert.Single(file.OfType("IFCSITE"));
        Assert.Equal(["(44,48,20,0)", "(-20,-27,-30)", "117."], Args(site, 9, 10, 11));
        Assert.Equal((32d, 48d, 6d), PlacementOrigin(file, site.GetRef(5)));
        Assert.Equal(expected, Assert.Single(Open(saved).AllElements).GetEffectiveMesh()!.Vertices.ToArray());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "placement")]
    [InlineData(IfcSchema.Ifc2x3, "assignment")]
    [InlineData(IfcSchema.Ifc2x3, ".LENGTHUNIT.")]
    [InlineData(IfcSchema.Ifc2x3, ".CENTI.")]
    [InlineData(IfcSchema.Ifc2x3, ".METRE.")]
    [InlineData(IfcSchema.Ifc4, "placement")]
    [InlineData(IfcSchema.Ifc4, "assignment")]
    [InlineData(IfcSchema.Ifc4, ".LENGTHUNIT.")]
    [InlineData(IfcSchema.Ifc4, ".CENTI.")]
    [InlineData(IfcSchema.Ifc4, ".METRE.")]
    public void Save_KeepsTheSiteFrameWithDecoratedPlacementAndUnitTokens(IfcSchema schema, string decoration)
    {
        string plain = TranslatedSite(schema).Replace(".LENGTHUNIT.,$,.METRE.", ".LENGTHUNIT.,.CENTI.,.METRE.", StringComparison.Ordinal);
        var input = Read(plain);
        var wall = Assert.Single(input.OfType("IFCWALL"));
        var unit = Assert.Single(input.OfType("IFCSIUNIT"), entity => entity.GetRaw(1) == ".LENGTHUNIT.");
        var assignment = Assert.Single(input.OfType("IFCUNITASSIGNMENT"));
        var arguments = wall.Arguments.ToArray();
        arguments[5] += " \\N\\";
        string decorated = decoration switch
        {
            "assignment" => ReplaceEntity(plain, assignment, assignment.RawArgs.Replace($"#{unit.Id},", $"#{unit.Id} \\F\\,", StringComparison.Ordinal)),
            "placement" => ReplaceEntity(plain, wall, string.Join(',', arguments)),
            _ => ReplaceEntity(plain, unit, unit.RawArgs.Replace(decoration, decoration + " \\F\\", StringComparison.Ordinal)),
        };
        Assert.NotEqual(plain, decorated);

        var expected = RelativeVertices(plain);
        Assert.Equal(0.01, expected.Max(vertex => vertex.X) - expected.Min(vertex => vertex.X), 12);
        Assert.Equal(expected, RelativeVertices(decorated));

        IfcVector3[] RelativeVertices(string step)
        {
            var model = Open(step);
            string saved = model.ToStepString();
            var file = Read(saved);
            var site = Assert.Single(file.OfType("IFCSITE"));
            var project = Assert.Single(file.OfType("IFCPROJECT"));
            var units = file.Find(project.GetRef(8))!.GetRefList(0).Select(id => file.Find(id)!);
            var length = Assert.Single(units, entity => entity.GetRaw(1) == ".LENGTHUNIT.");
            Assert.Equal(1.17, site.GetReal(11)!.Value * (length.GetRaw(2) == ".MILLI." ? 0.001 : 1), 12);
            Assert.Equal(["*", ".LENGTHUNIT.", "$", ".METRE."], length.Arguments);
            var (x, y, z) = PlacementOrigin(file, site.GetRef(5));
            Assert.Equal((0.32, 0.48, 0.06), (x, y, z));
            return Assert.Single(Open(saved).AllElements).GetEffectiveMesh()!.Vertices
                .Select(vertex => vertex - new IfcVector3(x, y, z)).ToArray();
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsExplicitTrueNorthWithTranslatedSite(IfcSchema schema)
    {
        string step = WithTrueNorth(TranslatedSite(schema), "\\N\\ #900006 \\F\\");
        var opened = Open(step);
        var sourceVertices = Assert.Single(opened.AllElements).GetEffectiveMesh()!.Vertices.ToArray();
        foreach (var model in new[] { opened, IfcPatch.Extract(opened, _ => true), IfcPatch.Merge([opened, IfcModel.Create("Other", schema)]) })
        {
            string saved = model.ToStepString();
            for (int pass = 0; pass < 2; pass++)
            {
                var file = Read(saved);
                var site = Assert.Single(file.OfType("IFCSITE"));
                Assert.Equal((32d, 48d, 6d), PlacementOrigin(file, site.GetRef(5)));
                Assert.Equal("117.", site.GetRaw(11));
                var context = Assert.Single(file.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT"));
                var direction = file.Find(context.GetRef(5));
                Assert.NotNull(direction);
                Assert.Equal("IFCDIRECTION", direction.Type);
                Assert.Equal("(1.,0.)", direction.GetRaw(0));
                var reopened = Open(saved);
                Assert.Equal(sourceVertices, Assert.Single(reopened.AllElements).GetEffectiveMesh()!.Vertices.ToArray());
                saved = reopened.ToStepString();
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_DoesNotPublishSiteReferenceWithInvalidTrueNorth(IfcSchema schema)
    {
        // TrueNorth requires a 2D direction; one that points up is not usable.
        string step = WithTrueNorth(TranslatedSite(schema), "#900006");
        var model = Open(step.Replace("#900006=IFCDIRECTION((1.,0.));", "#900006=IFCDIRECTION((2.,0.,1.));", StringComparison.Ordinal));
        var file = Read(model.ToStepString());
        Assert.Equal(["$", "$", "$"], Args(Assert.Single(file.OfType("IFCSITE")), 9, 10, 11));
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("TrueNorth", StringComparison.Ordinal));

        // A zero third ratio leaves the direction in the plane, and it is written as 2D.
        model = Open(WithTrueNorth(TranslatedSite(schema), "#900005"));
        file = Read(model.ToStepString());
        Assert.Equal("117.", Assert.Single(file.OfType("IFCSITE")).GetRaw(11));
        Assert.Equal("(1.,0.)", file.Find(Assert.Single(file.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT")).GetRef(5))!.GetRaw(0));
        Assert.DoesNotContain(model.SaveWarnings, warning => warning.Contains("TrueNorth", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0.,1.", false)]
    [InlineData("0.9961946980917455,0.08715574274765817", true)]
    [InlineData("$,$", true)]
    public void Save_WarnsAboutDroppedMapConversionWithoutPromotingInformationalNorth(string mapAxis, bool hasSiteReference)
    {
        var source = Described(IfcSchema.Ifc4, metres: true);
        source.SiteRefLatitude = hasSiteReference ? [0, 0, 0] : null;
        source.SiteRefLongitude = hasSiteReference ? [15, 0, 0] : null;
        source.SiteRefElevation = hasSiteReference ? 117 : null;
        string step = WithTrueNorth(source.ToStepString(), "#900006");
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), "#900006=IFCDIRECTION((0.,1.));\n");
        int context = Assert.Single(Read(step).OfType("IFCGEOMETRICREPRESENTATIONCONTEXT")).Id;
        string Converted(int sourceCrs, string scale) => step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#900010=IFCPROJECTEDCRS('EPSG:32633',$,$,$,$,$,$);\n#900011=IFCMAPCONVERSION(#{sourceCrs},#900010,500000.,0.,117.,{mapAxis},{scale});\n");

        var opened = Open(Converted(context, "0."));
        var vertices = Assert.Single(opened.AllElements).GetEffectiveMesh()!.Vertices.ToArray();
        foreach (var model in new[] { opened, IfcPatch.Extract(opened, _ => true), IfcPatch.Merge([opened, IfcModel.Create("Other", IfcSchema.Ifc4)]) })
        {
            string saved = model.ToStepString();
            Assert.Contains(model.SaveWarnings, warning => warning.Contains("IfcMapConversion", StringComparison.Ordinal));
            for (int pass = 0; pass < 2; pass++)
            {
                var file = Read(saved);
                Assert.Empty(file.OfType("IFCMAPCONVERSION"));
                Assert.Equal("$", Assert.Single(file.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT")).Arguments[5]);
                Assert.Equal(["$", "$", "$"], Args(Assert.Single(file.OfType("IFCSITE")), 9, 10, 11));
                var reopened = Open(saved);
                Assert.Equal(vertices, Assert.Single(reopened.AllElements).GetEffectiveMesh()!.Vertices.ToArray());
                saved = reopened.ToStepString();
            }
        }

        // A conversion of another coordinate system says nothing about this context.
        var unrelated = Open(Converted(900012, "1.").Replace("#900010=", "#900012=IFCPROJECTEDCRS('Other CRS',$,$,$,$,$,$);\n#900010=",
            StringComparison.Ordinal));
        var control = Read(unrelated.ToStepString());
        var controlContext = Assert.Single(control.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT"));
        Assert.Equal("(0.,1.)", control.Find(controlContext.GetRef(5))?.GetRaw(0));
        Assert.Equal(hasSiteReference ? "117." : "$", Assert.Single(control.OfType("IFCSITE")).Arguments[11]);
        Assert.DoesNotContain(unrelated.SaveWarnings, warning => warning.Contains("Omitted the model context's", StringComparison.Ordinal));

        var supported = Open(Converted(context, "1."));
        foreach (var mapped in new[] { supported, IfcPatch.Extract(supported, _ => true),
            IfcPatch.Merge([supported, Open(supported.ToStepString())]) })
        {
            string saved = mapped.ToStepString();
            for (int pass = 0; pass < 2; pass++)
            {
                var file = Read(saved);
                var operation = Assert.Single(file.OfType("IFCMAPCONVERSION"));
                var writtenContext = Assert.Single(file.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT"));
                Assert.Equal(writtenContext.Id, operation.GetRef(0));
                Assert.Null(writtenContext.GetRef(5));
                var site = Assert.Single(file.OfType("IFCSITE"));
                Assert.Equal(SiteGuid, site.GetString(0));
                Assert.Equal(hasSiteReference ? ["(0,0,0)", "(15,0,0)", "117."] : ["$", "$", "$"], Args(site, 9, 10, 11));
                var reopened = Open(saved);
                Assert.All(reopened.AllElements, element => Assert.Equal(vertices, element.GetEffectiveMesh()!.Vertices.ToArray()));
                saved = reopened.ToStepString();
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_UsesTheProjectContextInsteadOfAnEarlierUnusedModelContext(bool unusedContext)
    {
        string step = TranslatedSite(IfcSchema.Ifc4);
        var context = Assert.Single(Read(step).OfType("IFCGEOMETRICREPRESENTATIONCONTEXT"));
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900020=IFCPROJECTEDCRS('EPSG:32633',$,$,$,$,$,$);
            #900021=IFCMAPCONVERSION(#{context.Id},#900020,500000.,0.,117.,0.,1.,1.);

            """);
        if (unusedContext)
            step = step.Insert(step.IndexOf($"#{context.Id}=", StringComparison.Ordinal), """
                #900017=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-5,#900018,$);
                #900018=IFCAXIS2PLACEMENT3D(#900019,$,$);
                #900019=IFCCARTESIANPOINT((1000.,0.,0.));

                """);

        var model = Open(step);
        string saved = model.ToStepString();
        var file = Read(saved);
        var site = Assert.Single(file.OfType("IFCSITE"));
        var mesh = Assert.Single(Open(saved).AllElements).GetEffectiveMesh()!;
        Assert.Equal((32d, 48d, 6d), PlacementOrigin(file, site.GetRef(5)));
        Assert.Equal(31.5, mesh.Vertices.Min(v => v.X));
        Assert.Equal(["(44,48,20,0)", "(-20,-27,-30)", "117."], Args(site, 9, 10, 11));
        var operation = Assert.Single(file.OfType("IFCMAPCONVERSION"));
        Assert.Equal(Assert.Single(file.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT")).Id, operation.GetRef(0));
        Assert.DoesNotContain(model.SaveWarnings, w => w.Contains("IfcMapConversion", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_UsesTranslatedWorldFrameWithDecoratedContextDimension(IfcSchema schema, bool decorated)
    {
        var source = Described(schema, metres: true);
        string step = source.ToStepString();
        var context = Assert.Single(Read(step).OfType("IFCGEOMETRICREPRESENTATIONCONTEXT"));
        var args = context.Arguments.ToArray();
        if (decorated) args[2] += " \\N\\";
        args[4] = "#900018";
        step = ReplaceEntity(step, context, string.Join(',', args));
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), """
            #900018=IFCAXIS2PLACEMENT3D(#900019,$,$);
            #900019=IFCCARTESIANPOINT((1000.,0.,0.));

            """);
        if (schema == IfcSchema.Ifc4)
            step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
                #900020=IFCPROJECTEDCRS('EPSG:32633',$,$,$,$,$,$);
                #900021=IFCMAPCONVERSION(#{context.Id},#900020,500000.,0.,117.,0.,1.,1.);

                """);
        var model = Open(step);
        string saved = model.ToStepString();
        var file = Read(saved);
        var site = Assert.Single(file.OfType("IFCSITE"));
        var mesh = Assert.Single(Open(saved).AllElements).GetEffectiveMesh()!;
        Assert.Equal(999.5, mesh.Vertices.Min(v => v.X));
        Assert.Equal(1000.5, mesh.Vertices.Max(v => v.X));
        if (schema == IfcSchema.Ifc4)
        {
            Assert.Single(file.OfType("IFCMAPCONVERSION"));
            Assert.DoesNotContain(model.SaveWarnings, w => w.Contains("IfcMapConversion", StringComparison.Ordinal));
        }
        Assert.Equal("(44,48,20,0)", site.GetRaw(9));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_PrefersTheModelContextWithDecoratedContextType(IfcSchema schema, bool decorated)
    {
        string step = TranslatedSite(schema);
        var source = Read(step);
        var context = Assert.Single(source.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT"));
        var project = Assert.Single(source.OfType("IFCPROJECT"));
        var projectArgs = project.Arguments.ToArray();
        projectArgs[7] = $"(#900017,#{context.Id})";
        step = ReplaceEntity(step, project, string.Join(',', projectArgs));
        if (decorated)
        {
            var contextArgs = context.Arguments.ToArray();
            contextArgs[1] += " \\N\\";
            step = ReplaceEntity(step, context, string.Join(',', contextArgs));
        }
        step = step.Insert(step.IndexOf($"#{context.Id}=", StringComparison.Ordinal), """
            #900019=IFCCARTESIANPOINT((1000.,0.,0.));
            #900018=IFCAXIS2PLACEMENT3D(#900019,$,$);
            #900017=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Design',3,1.E-5,#900018,$);

            """);
        if (schema == IfcSchema.Ifc4)
            step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
                #900020=IFCPROJECTEDCRS('EPSG:32633',$,$,$,$,$,$);
                #900021=IFCMAPCONVERSION(#{context.Id},#900020,500000.,0.,117.,$,$,1.);

                """);

        var model = Open(step);
        string saved = model.ToStepString();
        var file = Read(saved);
        var site = Assert.Single(file.OfType("IFCSITE"));
        Assert.Equal(schema == IfcSchema.Ifc4, file.OfType("IFCMAPCONVERSION").Any());
        Assert.DoesNotContain(model.SaveWarnings, w => w.Contains("IfcMapConversion", StringComparison.Ordinal));
        Assert.Equal("(44,48,20,0)", site.Arguments[9]);
        Assert.Equal((32d, 48d, 6d), PlacementOrigin(file, site.GetRef(5)));
        var wall = Assert.Single(Open(saved).AllElements).GetEffectiveMesh()!;
        Assert.Equal(31.5, wall.Vertices.Min(v => v.X));
    }

    private static string WithTrueNorth(string step, string reference)
    {
        var context = Assert.Single(Read(step).OfType("IFCGEOMETRICREPRESENTATIONCONTEXT"));
        return ReplaceEntity(step, context, string.Join(',', context.Arguments.Take(5).Append(reference)));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0, 0, 0, 1)]
    [InlineData(IfcSchema.Ifc4, 0, 0, 0, 1)]
    [InlineData(IfcSchema.Ifc2x3, 17, -12, 0, 0)]
    [InlineData(IfcSchema.Ifc4, 17, -12, 0, 0)]
    [InlineData(IfcSchema.Ifc2x3, 17, -12, 4, 1)]
    [InlineData(IfcSchema.Ifc4, 17, -12, 4, 1)]
    public void Save_KeepsSpatialReferencesWhenTheWorldAxesAreUnchanged(IfcSchema schema, int x, int y, int z, int refZ)
    {
        string step = WithTrueNorth(TranslatedSite(schema), "#900006")
            .Replace("((0.,0.,2.))", FormattableString.Invariant($"((0.,0.,{-6 - z}.))"), StringComparison.Ordinal);
        var context = Assert.Single(Read(step).OfType("IFCGEOMETRICREPRESENTATIONCONTEXT"));
        step = ReplaceEntity(step, context, string.Join(',', context.Arguments.Take(4).Concat(["#900010", "#900006"])));
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), FormattableString.Invariant($"""
            #900010=IFCAXIS2PLACEMENT3D(#900011,#900007,#900012);
            #900011=IFCCARTESIANPOINT(({x}.,{y}.,{z}.));
            #900012=IFCDIRECTION((1.,0.,{refZ}.));

            """));

        var model = Open(step);
        var vertices = Assert.Single(model.AllElements).GetEffectiveMesh()!.Vertices.ToArray();
        Assert.Equal((31.5 + x, 47d + y, 0d), (vertices.Min(v => v.X), vertices.Min(v => v.Y), vertices.Min(v => v.Z)));
        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var file = Read(saved);
            var site = Assert.Single(file.OfType("IFCSITE"));
            var building = Assert.Single(file.OfType("IFCBUILDING"));
            var writtenContext = Assert.Single(file.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT"));
            Assert.Equal((32d + x, 48d + y, 6d + z), PlacementOrigin(file, site.GetRef(5)));
            Assert.Equal(["(44,48,20,0)", "(-20,-27,-30)", "117."], Args(site, 9, 10, 11));
            Assert.Equal("(1.,0.)", file.Find(writtenContext.GetRef(5))?.GetRaw(0));
            Assert.Equal((0d, 0d, 0d), PlacementOrigin(file, building.GetRef(5)));
            Assert.Equal("119.", building.GetRaw(9));
            Assert.Empty(model.SaveWarnings);
            model = Open(saved);
            Assert.Equal(vertices, Assert.Single(model.AllElements).GetEffectiveMesh()!.Vertices.ToArray());
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "1.E16", "-1.E16", "0.", true)]
    [InlineData(IfcSchema.Ifc2x3, "1.E16", "-1.E16", "1.", false)]
    [InlineData(IfcSchema.Ifc4, "1.E16", "-1.E16", "0.", true)]
    [InlineData(IfcSchema.Ifc4, "1.E16", "-1.E16", "1.", false)]
    [InlineData(IfcSchema.Ifc2x3, "0.1", "0.2", "-0.3", true)]
    [InlineData(IfcSchema.Ifc4, "0.1", "0.2", "-0.3", true)]
    [InlineData(IfcSchema.Ifc4, "0.125", "0.25", "-0.375", true)]
    [InlineData(IfcSchema.Ifc4, "0.1", "0.2", "-0.30000000000000004", false)]
    [InlineData(IfcSchema.Ifc4, "1.E16", "-1.E16", "-1.", false, "1.")]
    [InlineData(IfcSchema.Ifc4, "1.E16", "-1.E16", "0.", true, "0.")]
    public void Save_ChecksExactBuildingDatum(IfcSchema schema, string siteZ, string parentZ, string innerZ, bool atZero,
        string? intermediateZ = null)
    {
        string step = TranslatedSite(schema).Replace("((32.,48.,6.))", $"((32.,48.,{siteZ}))", StringComparison.Ordinal)
            .Replace("((0.,0.,2.))", $"((0.,0.,{innerZ}))", StringComparison.Ordinal);
        var source = Read(step);
        var site = Assert.Single(source.OfType("IFCSITE"));
        var building = Assert.Single(source.OfType("IFCBUILDING"));
        var relation = Assert.Single(source.OfType("IFCRELAGGREGATES"), rel => rel.GetRef(4) == site.Id);
        step = ReplaceEntity(step, relation, string.Join(',', relation.Arguments.Take(5).Append("(#900013)")));
        step = ReplaceEntity(step, building, string.Join(',', building.Arguments.Take(8).Append(".PARTIAL.").Concat(building.Arguments.Skip(9))));
        step = ReplaceEntity(step, source.Find(building.GetRef(5))!, "#900010,#900004");
        int? parentPlacement = site.GetRef(5);
        if (intermediateZ is not null)
        {
            step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
                #900015=IFCLOCALPLACEMENT(#{parentPlacement},#900016);
                #900016=IFCAXIS2PLACEMENT3D(#900017,$,$);
                #900017=IFCCARTESIANPOINT((0.,0.,{intermediateZ}));

                """);
            parentPlacement = 900015;
        }
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900010=IFCLOCALPLACEMENT(#{parentPlacement},#900011);
            #900011=IFCAXIS2PLACEMENT3D(#900012,$,$);
            #900012=IFCCARTESIANPOINT((0.,0.,{parentZ}));
            #900013=IFCBUILDING('{IfcGuid.NewGuid()}',{building.Arguments[1]},'Parent',$,$,#900010,$,$,.COMPLEX.,$,$,$);
            #900014=IFCRELAGGREGATES('{IfcGuid.NewGuid()}',{relation.Arguments[1]},$,$,#900013,(#{building.Id}));

            """);

        var model = Open(step);
        var vertices = Assert.Single(model.AllElements).GetEffectiveMesh()!.Vertices.ToArray();
        Assert.Equal(PlacementOrigin(Read(step), building.GetRef(5)).Z, vertices.Min(v => v.Z));
        if (intermediateZ is not null) Assert.Equal(atZero ? 0 : -1, vertices.Min(v => v.Z));
        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var file = Read(saved);
            var written = Assert.Single(file.OfType("IFCBUILDING"));
            Assert.Equal(BuildingGuid, written.GetString(0));
            Assert.Equal((0d, 0d, 0d), PlacementOrigin(file, written.GetRef(5)));
            Assert.Equal(atZero ? "119." : "$", written.Arguments[9]);
            Assert.Equal(!atZero && pass == 0, model.SaveWarnings.Any(w => w.Contains("ElevationOfRefHeight", StringComparison.Ordinal)));
            model = Open(saved);
            Assert.Equal(vertices, Assert.Single(model.AllElements).GetEffectiveMesh()!.Vertices.ToArray());
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_OmitsReferenceHeightWhenBuildingDatumMoves(IfcSchema schema)
    {
        string step = TranslatedSite(schema);
        var source = Read(step);
        var sourceBuilding = Assert.Single(source.OfType("IFCBUILDING"));
        var sourceStorey = Assert.Single(source.OfType("IFCBUILDINGSTOREY"));
        Assert.Equal((32d, 48d, 8d), PlacementOrigin(source, sourceBuilding.GetRef(5)));
        Assert.Equal((32d, 48d, 8d), PlacementOrigin(source, sourceStorey.GetRef(5)));
        Assert.Equal("0.", sourceStorey.GetRaw(9));
        var opened = Open(step);
        Assert.Equal(119d, opened.BuildingElevationOfRefHeight);
        var original = Assert.Single(opened.AllElements).GetEffectiveMesh()!.Vertices.ToArray();
        Assert.Equal(8d, original.Min(v => v.Z));
        foreach (var model in new[] { opened, IfcPatch.Extract(opened, _ => true), IfcPatch.Merge([opened, IfcModel.Create("Other", schema)]) })
        {
            string saved = model.ToStepString();
            var file = Read(saved);
            var site = Assert.Single(file.OfType("IFCSITE"));
            var building = Assert.Single(file.OfType("IFCBUILDING"));
            Assert.Equal((32d, 48d, 6d), PlacementOrigin(file, site.GetRef(5)));
            Assert.Equal("117.", site.GetRaw(11));
            Assert.Equal("$", building.Arguments[9]);
            Assert.Equal("116800.", building.GetRaw(10));
            Assert.Contains(model.SaveWarnings, warning => warning.Contains("ElevationOfRefHeight", StringComparison.Ordinal));
            var reopened = Open(saved);
            Assert.Null(reopened.BuildingElevationOfRefHeight);
            Assert.Equal(original, Assert.Single(reopened.AllElements).GetEffectiveMesh()!.Vertices.ToArray());
            Assert.Null(Open(reopened.ToStepString()).BuildingElevationOfRefHeight);
        }

        // The datum stays at zero when the heights of the site and the building cancel out, wherever the building
        // stands on the site and however the site is turned.
        foreach (string turned in new[] { "(1.,0.,0.)", "(0.,1.,0.)" })
            foreach (string offset in new[] { "((-32.,-48.,-6.))", "((5.,7.,-6.))" })
            {
                var control = Open(step.Replace("((0.,0.,2.))", offset, StringComparison.Ordinal)
                    .Replace("#900005=IFCDIRECTION((1.,0.,0.))", $"#900005=IFCDIRECTION({turned})", StringComparison.Ordinal));
                var writtenControl = Read(control.ToStepString());
                var unchanged = Assert.Single(writtenControl.OfType("IFCBUILDING"));
                Assert.Equal((0d, 0d, 0d), PlacementOrigin(writtenControl, unchanged.GetRef(5)));
                Assert.Equal("119.", unchanged.GetRaw(9));
                Assert.DoesNotContain(control.SaveWarnings, warning => warning.Contains("ElevationOfRefHeight", StringComparison.Ordinal));
            }

        // A tilted building has no vertical datum to keep.
        var tilted = Open(step.Replace("((0.,0.,2.))", "((0.,0.,-6.))", StringComparison.Ordinal)
            .Replace("(#900003,$,$)", "(#900003,#900005,#900007)", StringComparison.Ordinal));
        Assert.Equal("$", Assert.Single(Read(tilted.ToStepString()).OfType("IFCBUILDING")).Arguments[9]);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_ReservesWallIdentityBeforeChoosingSiteIdentity(IfcSchema schema)
    {
        var other = IfcModel.Create("Other", schema);
        other.AddExtrudedRectangle("Other wall", 300, 4000, 2700, ifcType: "IFCWALL").GlobalId = SiteGuid;
        string first = Described(schema).ToStepString();
        string second = other.ToStepString();
        AssertUniqueRootIds(Read(first));
        AssertUniqueRootIds(Read(second));

        var merged = IfcPatch.Merge([Open(first), Open(second)]);
        var written = Read(merged.ToStepString());
        AssertUniqueRootIds(written);
        Assert.Equal(SiteGuid, Assert.Single(written.OfType("IFCWALL"), wall => wall.GetString(2) == "Other wall").GetString(0));
        string? writtenSiteId = Assert.Single(written.OfType("IFCSITE")).GetString(0);
        Assert.NotEqual(SiteGuid, writtenSiteId);
        Assert.Equal(BuildingGuid, Assert.Single(written.OfType("IFCBUILDING")).GetString(0));
        Assert.Contains(merged.SaveWarnings, warning => warning.Contains("IfcSite", StringComparison.Ordinal) &&
            warning.Contains(SiteGuid, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_KeepsTypeIdentityAndAssignmentWhenSiteHasTheSameId(IfcSchema schema, bool catalogue)
    {
        var model = Described(schema);
        var wall = Assert.Single(model.AllElements);
        var type = catalogue ? model.GetOrCreateType("Wall type", "IFCWALLTYPE")
            : new IfcTypeProduct { Name = "Wall type", IfcType = "IFCWALLTYPE" };
        type.GlobalId = SiteGuid;
        wall.TypeProduct = type;
        // The site's replacement must not lose the building's unrelated authored identity.
        // A generated occurrence must also avoid this final spatial ID.
        model.BuildingGlobalId = IfcGuid.FromElementId(wall.Id, "IfcIO");

        string saved = model.ToStepString();
        var file = Read(saved);
        var site = Assert.Single(file.OfType("IFCSITE"));
        var occurrence = Assert.Single(file.OfType("IFCWALL"));
        var definition = Assert.Single(file.OfType("IFCWALLTYPE"));
        AssertUniqueRootIds(file);
        Assert.Equal(SiteGuid, definition.GetString(0));
        Assert.NotEqual(SiteGuid, site.GetString(0));
        Assert.Equal(model.BuildingGlobalId, Assert.Single(file.OfType("IFCBUILDING")).GetString(0));
        var assignment = Assert.Single(file.OfType("IFCRELDEFINESBYTYPE"));
        Assert.Equal(definition.Id, assignment.GetRef(5));
        Assert.Equal(occurrence.Id, Assert.Single(assignment.GetRefList(4)));
        Assert.Equal(SiteGuid, Assert.Single(Open(saved).AllElements).TypeProduct?.GlobalId);
    }

    private static void AssertUniqueRootIds(StepFile file)
    {
        // These fixtures contain only these root classes (and their relationships).
        var ids = file.Entities.Values.Where(entity => entity.Type.StartsWith("IFCREL", StringComparison.Ordinal) ||
            entity.Type is "IFCPROJECT" or "IFCSITE" or "IFCBUILDING" or "IFCBUILDINGSTOREY" or "IFCWALL" or "IFCWALLTYPE"
                or "IFCBUILDINGELEMENTPROXY" or "IFCPROPERTYSET" or "IFCELEMENTQUANTITY")
            .Select(entity => entity.GetString(0)).ToArray();
        Assert.All(ids, guid => Assert.NotNull(IfcGuid.Parse(guid!)));
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SaveAndExtract_ComposeTheRetainedSitesParentPlacement(IfcSchema schema)
    {
        foreach (string parentReference in new[] { "(1.,0.,0.)", "(0.,1.,0.)", "(0.,1.E-13,1.)" })
        {
            bool yaw = parentReference != "(1.,0.,0.)";
            var source = Open(ParentedSite(schema, yaw).Replace(
                "#900023=IFCDIRECTION((0.,1.,0.));", $"#900023=IFCDIRECTION({parentReference});", StringComparison.Ordinal));
            var expected = Corners(source);
            foreach (var copy in new[] { source, IfcPatch.Extract(source, _ => true) })
            {
                string saved = copy.ToStepString();
                var written = Read(saved);
                var site = Assert.Single(written.OfType("IFCSITE"));
                Assert.Equal(SiteGuid, site.GetString(0));
                var origin = PlacementOrigin(written, site.GetRef(5));
                Assert.Equal(yaw ? (-38d, 52d, 9d) : (42d, 68d, 9d), origin);
                Assert.Equal(["(44,48,20,0)", "(-20,-27,-30)", "117."], Args(site, 9, 10, 11));
                var reopened = Corners(Open(saved));
                Assert.Equal(expected, reopened);
                Assert.Equal((yaw ? -1d : -0.5, yaw ? -0.5 : -1d, 2d),
                    (reopened.Min(v => v.X) - origin.X, reopened.Min(v => v.Y) - origin.Y, reopened.Min(v => v.Z) - origin.Z));
            }
        }

        static (double X, double Y, double Z)[] Corners(IfcModel model) => Assert.Single(model.AllElements)
            .Mesh!.Vertices.Select(v => (v.X, v.Y, v.Z)).Order().ToArray();
    }

    private static string ParentedSite(IfcSchema schema, bool yaw)
    {
        string step = TranslatedSite(schema).Replace("$,#900002)", "#900020,#900002)", StringComparison.Ordinal);
        var file = Read(step);
        var site = Assert.Single(file.OfType("IFCSITE"));
        var relation = Assert.Single(file.OfType("IFCRELAGGREGATES"), rel => rel.GetRefList(5).Contains(site.Id));
        step = ReplaceEntity(step, relation, string.Join(',', relation.Arguments.Take(5).Append("(#900024)")));
        step = ReplaceEntity(step, site, string.Join(',', site.Arguments.Take(8).Append(".PARTIAL.").Concat(site.Arguments.Skip(9))));
        return step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900020=IFCLOCALPLACEMENT($,#900021);
            #900021=IFCAXIS2PLACEMENT3D(#900022,#900007,#900023);
            #900022=IFCCARTESIANPOINT((10.,20.,3.));
            #900023=IFCDIRECTION({(yaw ? "(0.,1.,0.)" : "(1.,0.,0.)")});
            #900024=IFCSITE('{IfcGuid.NewGuid()}',{site.Arguments[1]},'Parent',$,$,#900020,$,$,.COMPLEX.,$,$,$,$,$);
            #900025=IFCRELAGGREGATES('{IfcGuid.NewGuid()}',{relation.Arguments[1]},$,$,#900024,(#{site.Id}));

            """);
    }

    [Theory]
    [InlineData("same", true)]
    [InlineData("latitude", false)]
    [InlineData("longitude", false)]
    [InlineData("elevation", false)]
    [InlineData("site origin", false)]
    [InlineData("true north", false)]
    [InlineData("default first north", true)]
    [InlineData("default second north", true)]
    [InlineData("default versus east", false)]
    [InlineData("missing", false)]
    public void Merge_PublishesTheAnchorOnlyForCompatibleInputs(string change, bool keep)
    {
        var first = Described(IfcSchema.Ifc2x3, metres: true);
        var second = Described(IfcSchema.Ifc4, metres: true);
        first.SiteRefLatitude = [45, 0, 0];
        second.SiteRefLatitude = [change == "latitude" ? 46 : 45, 0, 0, 0];
        second.SiteRefLongitude = [20, 27, change == "longitude" ? 31 : 30];
        if (change == "elevation") second.SiteRefElevation += 1;
        if (change == "missing") second.SiteRefLatitude = null;
        string step = second.ToStepString();
        if (change == "site origin")
        {
            var file = Read(step);
            var site = Assert.Single(file.OfType("IFCSITE"));
            step = ReplaceEntity(step, file.Find(site.GetRef(5))!, "$,#900002");
            step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), """
                #900001=IFCCARTESIANPOINT((1.,0.,0.));
                #900002=IFCAXIS2PLACEMENT3D(#900001,$,$);

                """);
        }
        static string WithNorth(string input, string direction)
        {
            input = WithTrueNorth(input, "#900003");
            return input.Insert(input.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"#900003=IFCDIRECTION({direction});\n");
        }
        bool firstOmitsNorth = change is "default first north" or "default versus east";
        string firstStep = first.ToStepString();
        var inputs = new[] { Open(firstOmitsNorth ? firstStep : WithNorth(firstStep, "(0.,1.)")),
            Open(change == "default second north" ? step : WithNorth(step, change is "true north" or "default versus east" ? "(1.,0.)" : "(0.,2.)")) };
        var merged = IfcPatch.Merge(inputs);
        string saved = merged.ToStepString();
        var fileAfterMerge = Read(saved);
        var written = Assert.Single(fileAfterMerge.OfType("IFCSITE"));
        Assert.Equal(keep ? ["(45,0,0)", "(20,27,30)", "117000."] : ["$", "$", "$"], Args(written, 9, 10, 11));
        var context = Assert.Single(fileAfterMerge.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT"));
        Assert.Equal(keep && !firstOmitsNorth ? "(0.,1.)" : null, fileAfterMerge.Find(context.GetRef(5))?.GetRaw(0));
        Assert.Equal(!keep, merged.SaveWarnings.Any(warning => warning.Contains("incompatible geographic references", StringComparison.Ordinal)));
        Assert.Equal(inputs.SelectMany(input => input.AllElements).SelectMany(element => element.Mesh!.Vertices).ToArray(),
            Open(saved).AllElements.SelectMany(element => element.Mesh!.Vertices).ToArray());
    }

    private static string WithTerrain(string step, bool sibling = false, bool decorated = false)
    {
        var file = Read(step);
        var site = Assert.Single(file.OfType("IFCSITE"));
        var wall = Assert.Single(file.OfType("IFCWALL"));
        var shape = file.Find(wall.GetRef(6))!;
        var body = file.Find(Assert.Single(shape.GetRefList(2)))!;
        // Give the site its own shape and Body; the geometry item can be shared, but the representations cannot.
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#900030=IFCPRODUCTDEFINITIONSHAPE($,$,(#900031));\n#900031={body.Type}({body.RawArgs});\n");
        var arguments = site.Arguments.ToArray();
        arguments[6] = "#900030";
        if (decorated) arguments[0] += " \\N\\";
        step = ReplaceEntity(step, site, string.Join(',', arguments));
        if (sibling)
        {
            var project = Assert.Single(file.OfType("IFCPROJECT"));
            var building = Assert.Single(file.OfType("IFCBUILDING"));
            var relation = Assert.Single(file.OfType("IFCRELAGGREGATES"), rel => rel.GetRef(4) == site.Id);
            step = ReplaceEntity(step, relation, string.Join(',', relation.Arguments.Take(4).Append($"#{project.Id}").Append(relation.Arguments[5])));
            var placement = file.Find(building.GetRef(5))!;
            step = ReplaceEntity(step, placement, $"$,{placement.Arguments[1]}");
        }
        return step;
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_DecodesTheTerrainIdWithAStepPrintSeparator(IfcSchema schema)
    {
        string step = Described(schema).ToStepString();
        var plain = Read(Open(WithTerrain(step)).ToStepString());
        var decorated = Read(Open(WithTerrain(step, decorated: true)).ToStepString());
        AssertUniqueRootIds(decorated);
        Assert.Equal(SiteGuid, Assert.Single(decorated.OfType("IFCSITE")).GetString(0));
        Assert.Equal(Assert.Single(plain.OfType("IFCBUILDINGELEMENTPROXY")).GetString(0),
            Assert.Single(decorated.OfType("IFCBUILDINGELEMENTPROXY")).GetString(0));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsTerrainInItsSiteBesideTheSiblingBuilding(IfcSchema schema)
    {
        var source = Open(WithTerrain(TranslatedSite(schema), sibling: true));
        var expected = Assert.Single(source.AllElements, element => element.IfcType == "IFCSITE").Mesh!.Vertices.ToArray();
        foreach (var copy in new[] { source, IfcPatch.Extract(source, _ => true), IfcPatch.Merge([source, IfcModel.Create("Empty", schema)]) })
        {
            var model = copy;
            for (int i = 0; i < 2; i++)
            {
                string saved = model.ToStepString();
                var file = Read(saved);
                var site = Assert.Single(file.OfType("IFCSITE"));
                var building = Assert.Single(file.OfType("IFCBUILDING"));
                var proxy = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY"));
                var contained = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(proxy.Id));
                Assert.Equal(site.Id, contained.GetRef(5));
                Assert.Equal(site.GetRef(5), file.Find(proxy.GetRef(5))!.GetRef(0));
                Assert.Equal("IFCPROJECT", WholeOf(file, SiteGuid).Type);
                Assert.Equal("IFCPROJECT", WholeOf(file, BuildingGuid).Type);
                Assert.Equal((32d, 48d, 6d), PlacementOrigin(file, site.GetRef(5)));
                Assert.Equal((0d, 0d, 0d), PlacementOrigin(file, building.GetRef(5)));
                model = Open(saved);
                Assert.Equal(expected, Assert.Single(model.AllElements, element => element.GlobalId == proxy.GetString(0)).Mesh!.Vertices.ToArray());
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_KeepsTheWallGlobalIdWhenTheRetainedSiteHasTheSameId(IfcSchema schema, bool withTerrain)
    {
        string first = Described(schema).ToStepString();
        var incoming = IfcModel.Create("Second", schema);
        incoming.AddExtrudedRectangle("Incoming wall", 300, 4000, 2700, ifcType: "IFCWALL").GlobalId = SiteGuid;
        var model = IfcPatch.Merge([Open(withTerrain ? WithTerrain(first) : first), Open(incoming.ToStepString())]);

        for (int pass = 0; pass < 2; pass++)
        {
            AssertUniqueElementIds(model);
            Assert.Equal(SiteGuid, Assert.Single(model.AllElements, e => e.Name == "Incoming wall").GlobalId);
            string saved = model.ToStepString();
            var written = Read(saved);
            AssertUniqueRootIds(written);
            var site = Assert.Single(written.OfType("IFCSITE"));
            Assert.NotEqual(SiteGuid, site.GetString(0));
            var wall = Assert.Single(written.OfType("IFCWALL"), e => e.GetString(2) == "Incoming wall");
            Assert.Equal(SiteGuid, wall.GetString(0));
            if (withTerrain)
            {
                var proxy = Assert.Single(written.OfType("IFCBUILDINGELEMENTPROXY"));
                Assert.NotNull(proxy.GetRef(6));
                AssertContainer(written, proxy, site);
            }
            else
                Assert.Empty(written.OfType("IFCBUILDINGELEMENTPROXY"));
            model = Open(saved);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 2)]
    [InlineData(IfcSchema.Ifc2x3, 3)]
    [InlineData(IfcSchema.Ifc4, 2)]
    [InlineData(IfcSchema.Ifc4, 3)]
    public void Merge_GivesLaterTerrainOfTheRetainedSiteItsOwnGlobalId(IfcSchema schema, int count)
    {
        string step = WithTerrain(Described(schema).ToStepString());
        // Terrain of another site keeps its own GlobalId.
        string otherSite = IfcGuid.NewGuid();
        var model = IfcPatch.Merge(Enumerable.Range(0, count).Select(_ => Open(step))
            .Append(Open(step.Replace(SiteGuid, otherSite, StringComparison.Ordinal))));
        Assert.Equal(SiteGuid, model.AllElements.First(element => element.IfcType == "IFCSITE").GlobalId);

        for (int pass = 0; pass < 2; pass++)
        {
            AssertUniqueElementIds(model);
            Assert.Single(model.AllElements, element => element.GlobalId == otherSite);
            string saved = model.ToStepString();
            var written = Read(saved);
            AssertUniqueRootIds(written);
            var site = Assert.Single(written.OfType("IFCSITE"));
            Assert.Equal(SiteGuid, site.GetString(0));
            var terrain = written.OfType("IFCBUILDINGELEMENTPROXY").ToArray();
            Assert.Equal(count + 1, terrain.Length);
            Assert.All(terrain, proxy => AssertContainer(written, proxy, site));
            model = Open(saved);
            Assert.Equal(SiteGuid, model.SiteGlobalId);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_ConvertsSharedLayersBesideLaterTerrainOfTheRetainedSite(IfcSchema schema)
    {
        var millimetres = Open(WithTerrain(Described(schema).ToStepString()));
        var layers = new IfcMaterialLayerSet("Wall layers", [new(new IfcMaterial { Name = "Concrete" }, 200)]);
        var inset = Assert.Single(millimetres.AllElements, element => element.IfcType == "IFCWALL");
        inset.Name = "Inset wall";
        inset.MaterialLayerSet = new(layers, -100);
        millimetres.AddExtrudedRectangle("Offset wall", 300, 4000, 2700, ifcType: "IFCWALL").MaterialLayerSet = new(layers, 50);
        // Not saved and reopened first: saving writes the terrain as a proxy that is no longer the site's own.
        var model = IfcPatch.Merge([Open(WithTerrain(Described(schema, metres: true).ToStepString())), millimetres]);
        string laterTerrainId = model.AllElements.Last(element => element.IfcType == "IFCSITE").GlobalId!;
        Assert.NotEqual(SiteGuid, laterTerrainId);

        for (int pass = 0; pass < 2; pass++)
        {
            Assert.Equal(IfcLengthUnit.Metre, model.LengthUnit);
            Assert.Equal(SiteGuid, model.SiteGlobalId);
            AssertUniqueElementIds(model);
            Assert.Single(model.AllElements, element => element.GlobalId == laterTerrainId);
            var insetUsage = Assert.Single(model.AllElements, element => element.Name == "Inset wall").MaterialLayerSet!;
            var offsetUsage = Assert.Single(model.AllElements, element => element.Name == "Offset wall").MaterialLayerSet!;
            Assert.Same(insetUsage.ForLayerSet, offsetUsage.ForLayerSet);
            Assert.Equal(0.2, Assert.Single(insetUsage.ForLayerSet.Layers).LayerThickness, 9);
            Assert.Equal(-0.1, insetUsage.OffsetFromReferenceLine, 9);
            Assert.Equal(0.05, offsetUsage.OffsetFromReferenceLine, 9);

            string saved = model.ToStepString();
            var written = Read(saved);
            AssertUniqueRootIds(written);
            var site = Assert.Single(written.OfType("IFCSITE"));
            Assert.Equal(SiteGuid, site.GetString(0));
            var terrain = written.OfType("IFCBUILDINGELEMENTPROXY").ToArray();
            Assert.Equal(2, terrain.Length);
            Assert.All(terrain, proxy => AssertContainer(written, proxy, site));
            Assert.Single(terrain, proxy => proxy.GetString(0) == laterTerrainId);
            Assert.Single(written.OfType("IFCMATERIALLAYERSET"));
            Assert.Equal(2, written.OfType("IFCMATERIALLAYERSETUSAGE").Count());
            model = Open(saved);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_KeepsAGroupsGlobalIdWhenTheRetainedSiteTerrainHasTheSameId(IfcSchema schema)
    {
        var incoming = IfcModel.Create("Second", schema);
        var group = new IfcGroup("Grouped") { GlobalId = SiteGuid };
        group.Elements.Add(incoming.AddExtrudedRectangle("Member", 300, 4000, 2700, ifcType: "IFCWALL"));
        incoming.Groups.Add(group);
        var model = IfcPatch.Merge([Open(WithTerrain(Described(schema).ToStepString())), incoming]);

        Assert.Equal(SiteGuid, Assert.Single(model.Groups).GlobalId);
        Assert.DoesNotContain(model.AllElements, element => element.GlobalId == SiteGuid);
        var written = Read(model.ToStepString());
        Assert.Equal(SiteGuid, Assert.Single(written.OfType("IFCGROUP")).GetString(0));
        Assert.NotEqual(SiteGuid, Assert.Single(written.OfType("IFCSITE")).GetString(0));
    }

    private static void AssertUniqueElementIds(IfcModel model)
    {
        var ids = model.AllElements.Select(element => element.GlobalId).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        var validation = model.Validate();
        Assert.True(validation.IsValid, string.Join(Environment.NewLine, validation.Issues.Select(issue => issue.Message)));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_KeepsTheSiteIdWhenNativeTerrainOnlyComesFromALaterInput(IfcSchema schema, bool firstHasProxy)
    {
        string step = TranslatedSite(schema);
        string nativeTerrain = WithTerrain(step);
        string otherSite = IfcGuid.NewGuid();
        var first = Open(firstHasProxy ? Open(nativeTerrain).ToStepString() : step);
        var second = Open(nativeTerrain);
        var expected = Assert.Single(second.AllElements, element => element.IfcType == "IFCSITE").Mesh!.Vertices.ToArray();
        var model = IfcPatch.Merge([first, second, Open(nativeTerrain.Replace(SiteGuid, otherSite, StringComparison.Ordinal))]);
        string sameSiteTerrainId = Assert.Single(model.AllElements, element =>
            element.IfcType == "IFCSITE" && element.GlobalId != otherSite).GlobalId!;

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var written = Read(saved);
            AssertUniqueRootIds(written);
            var site = Assert.Single(written.OfType("IFCSITE"));
            Assert.Equal("IFCSITE", Assert.Single(written.Entities.Values, entity => entity.GetString(0) == SiteGuid).Type);
            var terrain = written.OfType("IFCBUILDINGELEMENTPROXY").ToArray();
            Assert.Equal(firstHasProxy ? 3 : 2, terrain.Length);
            Assert.All(terrain, proxy => AssertContainer(written, proxy, site));
            Assert.Single(terrain, proxy => proxy.GetString(0) == otherSite);

            model = Open(saved);
            Assert.Equal(SiteGuid, model.SiteGlobalId);
            Assert.Equal(expected, Assert.Single(model.AllElements, element => element.GlobalId == sameSiteTerrainId).Mesh!.Vertices.ToArray());
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_GivesTheWallIdPrecedenceOverLaterTerrainOfTheRetainedSite(IfcSchema schema)
    {
        string step = Described(schema).ToStepString();
        var incoming = IfcModel.Create("Third", schema);
        incoming.AddExtrudedRectangle("Incoming wall", 300, 4000, 2700, ifcType: "IFCWALL").GlobalId = SiteGuid;
        var merged = IfcPatch.Merge([Open(step), Open(WithTerrain(step)), incoming]);
        AssertUniqueElementIds(merged);
        string saved = merged.ToStepString();
        var written = Read(saved);
        AssertUniqueRootIds(written);
        Assert.NotEqual(SiteGuid, Assert.Single(written.OfType("IFCSITE")).GetString(0));
        Assert.Equal("IFCWALL", Assert.Single(written.Entities.Values, entity => entity.GetString(0) == SiteGuid).Type);
        Assert.Equal("IFCWALL", Assert.Single(Open(saved).AllElements, element => element.GlobalId == SiteGuid).IfcType);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_KeepsDirectMembershipFromBothInputOrders(IfcSchema schema)
    {
        var authored = Described(schema, metres: true);
        authored.AddStorey("Upper", 3);
        authored.AddExtrudedRectangle("Building wall", 1, 2, 3, storey: authored.Storeys[^1], ifcType: "IFCWALL");
        string step = authored.ToStepString();
        var file = Read(step);
        var walls = file.OfType("IFCWALL").ToArray();
        foreach (var wall in walls)
        {
            string containerType = wall.GetString(2) == "Building wall" ? "IFCBUILDING" : "IFCSITE";
            var container = Assert.Single(file.OfType(containerType));
            var relation = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(wall.Id));
            step = ReplaceEntity(step, relation, string.Join(',', relation.Arguments.Take(5).Append($"#{container.Id}")));
        }
        var source = Open(step);
        var other = IfcModel.Create("Other", schema);
        other.LengthUnit = source.LengthUnit;
        other.SiteName = "Other site";
        other.SiteGlobalId = IfcGuid.NewGuid();
        other.BuildingGlobalId = IfcGuid.NewGuid();
        other.BuildingDescription = "Other building";
        other.AddExtrudedRectangle("Storey wall", 1, 2, 3, ifcType: "IFCWALL");

        foreach (var (first, second) in new[] { (source, other), (other, source) })
        {
            var model = IfcPatch.Merge([first, second]);
            for (int pass = 0; pass < 2; pass++)
            {
                string saved = model.ToStepString();
                var written = Read(saved);
                var site = Assert.Single(written.OfType("IFCSITE"));
                var building = Assert.Single(written.OfType("IFCBUILDING"));
                Assert.Equal(first.SiteGlobalId, site.GetString(0));
                Assert.Equal(first.SiteName, site.GetString(2));
                Assert.Equal(first.BuildingGlobalId, building.GetString(0));
                Assert.Equal(first.BuildingDescription, building.GetString(3));
                foreach (var wall in walls)
                    AssertContainer(written, Assert.Single(written.OfType("IFCWALL"), entity => entity.GetString(0) == wall.GetString(0)),
                        wall.GetString(2) == "Building wall" ? building : site);
                var storeyWall = Assert.Single(written.OfType("IFCWALL"), entity => entity.GetString(2) == "Storey wall");
                var containment = Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(storeyWall.Id));
                Assert.Equal("IFCBUILDINGSTOREY", written.Find(containment.GetRef(5))!.Type);
                model = Open(saved);
            }
        }
    }

    [Fact]
    public void ExtractAndMerge_KeepTheSiteAndBuildingOfTheSource()
    {
        var source = Open(Described(IfcSchema.Ifc4).ToStepString());
        foreach (var copy in new[] { IfcPatch.Extract(source, _ => true), IfcPatch.Merge([source, IfcModel.Create("Other")]) })
        {
            var file = Read(copy.ToStepString());
            Assert.Equal(SiteGuid, Assert.Single(file.OfType("IFCSITE")).GetString(0));
            Assert.Equal("Main Site", Assert.Single(file.OfType("IFCSITE")).GetString(2));
            Assert.Equal(BuildingGuid, Assert.Single(file.OfType("IFCBUILDING")).GetString(0));
            Assert.Equal("Office block", Assert.Single(file.OfType("IFCBUILDING")).GetString(3));
            // The extract or merge is a new project
            Assert.NotEqual(ProjectGuid, Assert.Single(file.OfType("IFCPROJECT")).GetString(0));
        }
    }
}
