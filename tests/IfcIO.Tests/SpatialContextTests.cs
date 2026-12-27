using IfcIO.Core;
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

    private static IfcModel Described(IfcSchema schema)
    {
        var model = IfcModel.Create("Proj", schema);
        model.AddExtrudedRectangle("Wall", 300, 4000, 2700, ifcType: "IFCWALL");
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
