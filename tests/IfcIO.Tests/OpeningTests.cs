using System.Text;
using IfcIO.Geometry;
using IfcIO.Model;
using Xunit;

namespace IfcIO.Tests;

public class OpeningTests
{
    [Fact]
    public void AddOpening_WithFilling_CreatesRelationships()
    {
        var model = IfcModel.Create("OpeningTest");
        var wall = model.AddExtrudedRectangle(
            name: "HostWall",
            xDim: 300.0,
            yDim: 6000.0,
            depth: 3000.0);

        var openingSolid = new IfcExtrudedAreaSolid(
            new IfcRectangleProfileDef(300.0, 1200.0),
            depth: 1500.0,
            position: new IfcVector3(0, 2000, 900));

        var windowSolid = new IfcExtrudedAreaSolid(
            new IfcRectangleProfileDef(100.0, 1180.0),
            depth: 1480.0,
            position: new IfcVector3(0, 2010, 910));

        var window = new IfcElement
        {
            Id = 55,
            Name = "Window1",
            IfcType = "IFCWINDOW",
            Solid = windowSolid,
        };

        var opening = model.AddOpening(wall, "WallOpening1", solid: openingSolid, filling: window);

        Assert.Single(wall.Openings);
        Assert.Same(opening, wall.Openings[0]);
        Assert.Same(window, opening.Filling);
    }

    [Fact]
    public void OpeningAndFilling_RoundtripThroughStepSerialization()
    {
        var model = IfcModel.Create("OpeningRoundtrip");
        var wall = model.AddExtrudedRectangle(
            name: "ExteriorWall",
            xDim: 300.0,
            yDim: 4000.0,
            depth: 2700.0);

        var openingSolid = new IfcExtrudedAreaSolid(
            new IfcRectangleProfileDef(300.0, 1000.0),
            depth: 2100.0);

        var doorSolid = new IfcExtrudedAreaSolid(
            new IfcRectangleProfileDef(80.0, 980.0),
            depth: 2080.0);

        var door = new IfcElement
        {
            Id = 88,
            Name = "EntranceDoor",
            IfcType = "IFCDOOR",
            Solid = doorSolid,
        };

        model.AddOpening(wall, "DoorOpening", solid: openingSolid, filling: door);

        using var ms = new MemoryStream();
        model.Save(ms);
        ms.Position = 0;

        string step = Encoding.UTF8.GetString(ms.ToArray());
        Assert.Contains("IFCOPENINGELEMENT", step);
        Assert.Contains("IFCRELVOIDSELEMENT", step);
        Assert.Contains("IFCRELFILLSELEMENT", step);
        Assert.Contains("IFCDOOR", step);

        ms.Position = 0;
        using var reader = new StreamReader(ms, Encoding.UTF8);
        var reopened = IfcModel.Open(reader, "ReopenedWithOpenings");

        var reopenedWall = Assert.Single(reopened.AllElements, e => e.Name == "ExteriorWall");
        Assert.Single(reopenedWall.Openings);

        var reopenedOpening = reopenedWall.Openings[0];
        Assert.Equal("DoorOpening", reopenedOpening.Name);
        Assert.NotNull(reopenedOpening.Solid);
        Assert.NotNull(reopenedOpening.Filling);
        Assert.Equal("EntranceDoor", reopenedOpening.Filling.Name);
        Assert.Equal("IFCDOOR", reopenedOpening.Filling.IfcType);
    }

    // A reopened filling is both a storey element and the filling of its opening: it is written once, with its GlobalId
    [Theory]
    [InlineData(IfcIO.Schema.IfcSchema.Ifc2x3)]
    [InlineData(IfcIO.Schema.IfcSchema.Ifc4)]
    public void Save_WritesAReopenedFillingOnce(IfcIO.Schema.IfcSchema schema)
    {
        var model = IfcModel.Create("Fillings", schema);
        var wall = model.AddExtrudedRectangle(name: "ExteriorWall", xDim: 300.0, yDim: 4000.0, depth: 2700.0);
        var door = new IfcElement
        {
            Id = 88,
            Name = "EntranceDoor",
            IfcType = "IFCDOOR",
            GlobalId = "2ZfKvRLbnB6PNvEdIscwwB",
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(80.0, 980.0), depth: 2080.0),
        };
        door.GetOrCreatePropertySet("Pset_DoorCommon").Add("FireRating", "EI30");
        door.GetOrCreatePropertySet("OptionalMetadata");
        var doorQuantities = door.GetOrCreateQuantitySet("Qto_DoorBaseQuantities");
        doorQuantities.AddArea("GrossArea", 1.95);
        model.AddOpening(wall, "DoorOpening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300.0, 1000.0), depth: 2100.0), filling: door);

        // Descriptions come only from a read file: add them to the saved text to check that later saves keep them
        string saved = model.ToStepString()
            .Replace("'Pset_DoorCommon',$,", "'Pset_DoorCommon','Door requirements',")
            .Replace("'FireRating',$,", "'FireRating','Rated for 30 minutes',");
        for (int round = 0; round < 3; round++)
        {
            using var reader = new StringReader(saved);
            var reopened = IfcModel.Open(reader);
            var filling = Assert.Single(Assert.Single(reopened.AllElements, e => e.Name == "ExteriorWall").Openings).Filling;
            Assert.NotNull(filling);
            Assert.Same(filling, Assert.Single(reopened.AllElements, e => e.Name == "EntranceDoor"));
            var pset = Assert.Single(filling.PropertySets);
            Assert.Equal("Pset_DoorCommon", pset.Name);
            Assert.Equal("EI30", pset.GetValue("FireRating"));
            var quantities = Assert.Single(filling.QuantitySets);
            Assert.Equal("Qto_DoorBaseQuantities", quantities.Name);
            var area = Assert.IsType<IfcQuantityArea>(Assert.Single(quantities.Quantities));
            Assert.Equal("GrossArea", area.Name);
            Assert.Equal(1.95, area.AreaValue);

            saved = reopened.ToStepString();
            using var stepReader = new StringReader(saved);
            var file = IfcIO.Core.StepReader.Read(stepReader);
            var written = Assert.Single(file.OfType("IFCDOOR"));
            Assert.Equal("2ZfKvRLbnB6PNvEdIscwwB", written.GetString(0));
            var fills = Assert.Single(file.OfType("IFCRELFILLSELEMENT"));
            Assert.Equal(written.Id, fills.GetRef(5));
            Assert.Equal("IFCOPENINGELEMENT", file.Find(fills.GetRef(4))!.Type);
            var writtenPset = Assert.Single(file.OfType("IFCPROPERTYSET"));
            Assert.Equal("Pset_DoorCommon", writtenPset.GetString(2));
            Assert.Equal("Door requirements", writtenPset.GetString(3));
            Assert.Equal("Rated for 30 minutes", file.Find(Assert.Single(writtenPset.GetRefList(4)))!.GetString(1));
            Assert.Equal("Qto_DoorBaseQuantities", Assert.Single(file.OfType("IFCELEMENTQUANTITY")).GetString(2));
        }
    }
}
