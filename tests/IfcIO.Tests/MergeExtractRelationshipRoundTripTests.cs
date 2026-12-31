using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class MergeExtractRelationshipRoundTripTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc4, ".EXTERNAL_EARTH.", IfcInternalOrExternal.External)]
    [InlineData(IfcSchema.Ifc4, ".EXTERNAL_WATER.", IfcInternalOrExternal.External)]
    [InlineData(IfcSchema.Ifc4, ".EXTERNAL_FIRE.", IfcInternalOrExternal.External)]
    [InlineData(IfcSchema.Ifc4, ".EXTERNAL.", IfcInternalOrExternal.External)]
    [InlineData(IfcSchema.Ifc4, ".NOTDEFINED.", IfcInternalOrExternal.NotDefined)]
    [InlineData(IfcSchema.Ifc2x3, ".NOTDEFINED.", IfcInternalOrExternal.NotDefined)]
    public void KeepBoundaryClassificationOnSaveAndCopy(IfcSchema schema, string classification, IfcInternalOrExternal value)
    {
        var source = IfcModel.Create("Source", schema);
        var wall = source.AddExtrudedRectangle("Partition", 100, 1500, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        source.AddSpace("Room").Boundaries.Add(new() { Name = "Partition boundary", RelatedBuildingElement = wall });
        string text = source.ToStepString();
        var original = Assert.Single(Read(text).OfType("IFCRELSPACEBOUNDARY"));
        text = text.Replace($"#{original.Id}=IFCRELSPACEBOUNDARY({original.RawArgs});",
            $"#{original.Id}=IFCRELSPACEBOUNDARY({string.Join(',', original.Arguments.Take(8))},\\N\\ {classification} \\F\\);",
            StringComparison.Ordinal);
        var input = Open(text);
        bool specialized = classification.StartsWith(".EXTERNAL_", StringComparison.Ordinal);
        foreach (var model in new[] { input, input.Extract(_ => true), IfcModel.Merge([input, IfcModel.Create("Other", schema)]) })
        {
            string saved = model.ToStepString();
            AssertBoundary(saved, classification);
            var reopened = Open(saved);
            Assert.Equal(value, Assert.Single(Assert.Single(reopened.AllSpaces).Boundaries).InternalOrExternal);
            AssertBoundary(reopened.ToStepString(), classification);
            Assert.DoesNotContain(model.SaveWarnings, w => w.Contains(classification, StringComparison.Ordinal));

            reopened.Schema = schema == IfcSchema.Ifc4 ? IfcSchema.Ifc2x3 : IfcSchema.Ifc4;
            AssertBoundary(reopened.ToStepString(), specialized ? ".EXTERNAL." : classification);
            Assert.Equal(specialized, reopened.SaveWarnings.Any(w => w.Contains("Partition boundary", StringComparison.Ordinal) &&
                w.Contains(classification, StringComparison.Ordinal)));
        }

        var edited = Assert.Single(Assert.Single(input.AllSpaces).Boundaries);
        edited.InternalOrExternal = IfcInternalOrExternal.External;
        AssertBoundary(input.ToStepString(), ".EXTERNAL.");

        static void AssertBoundary(string text, string expected)
        {
            var step = Read(text);
            var boundary = Assert.Single(step.OfType("IFCRELSPACEBOUNDARY"));
            Assert.Equal(Assert.Single(step.OfType("IFCSPACE")).Id, boundary.GetRef(4));
            Assert.Equal(Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY")).Id, boundary.GetRef(5));
            Assert.Equal(expected, boundary.GetRaw(8));
        }
    }

    [Fact]
    public void CopiesReportOmittedBoundarySubtypes()
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        var wall = source.AddExtrudedRectangle("Partition", 100, 1500, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        source.AddSpace("Room").Boundaries.Add(new() { Name = "Base boundary", RelatedBuildingElement = wall });
        string text = source.ToStepString();
        var original = Assert.Single(Read(text).OfType("IFCRELSPACEBOUNDARY"));
        string owner = original.Arguments[1];
        string BoundaryArgs(string name) => $"'{IfcGuid.NewGuid()}',{owner}," +
            $"'{name}',$,#{original.GetRef(4)},#{original.GetRef(5)},#5004,.PHYSICAL.,.INTERNAL.";
        var baseArgs = original.Arguments.ToArray();
        baseArgs[6] = "#5004";
        text = text.Replace($"#{original.Id}=IFCRELSPACEBOUNDARY({original.RawArgs});",
            $"#{original.Id}=IFCRELSPACEBOUNDARY({string.Join(',', baseArgs)});", StringComparison.Ordinal);
        text = text.Insert(text.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #5001=IFCCARTESIANPOINT((0.,0.,0.));
            #5002=IFCAXIS2PLACEMENT3D(#5001,$,$);
            #5003=IFCPLANE(#5002);
            #5004=IFCCONNECTIONSURFACEGEOMETRY(#5003,$);
            #5005=IFCRELSPACEBOUNDARY1STLEVEL({BoundaryArgs("First level")},$);
            #5006=IFCRELSPACEBOUNDARY2NDLEVEL({BoundaryArgs("Second level")},#5005,$);

            """);

        var input = Open(text);
        foreach (var model in new[] { input, input.Extract(_ => true), IfcModel.Merge([input, input]) })
        {
            int count = model.AllSpaces.Count();
            var step = Read(model.ToStepString());
            var boundaries = step.OfType("IFCRELSPACEBOUNDARY").ToArray();
            Assert.Equal(count, boundaries.Length);
            Assert.All(boundaries, boundary => Assert.Null(boundary.GetRef(6)));
            Assert.Empty(step.OfType("IFCRELSPACEBOUNDARY1STLEVEL"));
            Assert.Empty(step.OfType("IFCRELSPACEBOUNDARY2NDLEVEL"));
            Assert.Equal(count * 3, model.SaveWarnings.Count);
            Assert.Equal(count, model.SaveWarnings.Count(w => w.Contains("'Base boundary' of space 'Room': connection geometry #5004", StringComparison.Ordinal)));
            Assert.Equal(count, model.SaveWarnings.Count(w => w.Contains("IfcRelSpaceBoundary1stLevel #5005 'First level'", StringComparison.Ordinal)));
            Assert.Equal(count, model.SaveWarnings.Count(w => w.Contains("IfcRelSpaceBoundary2ndLevel #5006 'Second level'", StringComparison.Ordinal)));
        }
        var withoutRoom = input.Extract(e => e is not IfcSpace);
        _ = withoutRoom.ToStepString();
        Assert.Empty(withoutRoom.SaveWarnings);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void CopyReservesNestedFillingIdsBeforeAddingElements(IfcSchema schema, bool listed)
    {
        var source = CreateNestedFilling(schema, listed);
        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([source]) })
        {
            var opening = Assert.Single(Assert.Single(copy.AllElements, e => e.Name == "Host").Openings);
            var panel = Assert.IsType<IfcElement>(opening.Filling);
            var cut = Assert.Single(panel.Openings);
            int first = copy.AddExtrudedRectangle("New A", 100, 300, 200).Id;
            int second = copy.AddExtrudedRectangle("New B", 100, 300, 200).Id;
            Assert.DoesNotContain(first, new[] { opening.Id, panel.Id, cut.Id });
            Assert.DoesNotContain(second, new[] { opening.Id, panel.Id, cut.Id });
            Assert.NotEqual(first, second);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void CopyEnumeratesAndValidatesNestedOpeningPortsBeforeSaving(IfcSchema schema, bool listed)
    {
        var source = CreateNestedFilling(schema, listed);
        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([source]) })
        {
            Assert.Equal(2, copy.AllOpenings.Count());
            var ports = copy.AllPorts.ToDictionary(p => p.Name);
            Assert.Equal(2, ports.Count);
            Assert.Same(ports["Inner"], ports["Outer"].ConnectedPort);
            var cut = Assert.Single(copy.AllOpenings, opening => opening.Name == "Panel cut");
            string? guid = cut.GlobalId;
            var host = Assert.Single(copy.AllElements, e => e.Name == "Host");
            string? hostGuid = host.GlobalId;
            cut.GlobalId = host.GlobalId = IfcGuid.NewGuid();
            var issues = copy.Validate().Issues;
            cut.GlobalId = guid;
            host.GlobalId = hostGuid;
            Assert.Contains("'Panel cut'", Assert.Single(issues, issue => issue.RuleId == "IFC_GLOBAL_ID_UNIQUE").Message,
                StringComparison.Ordinal);
            var warning = Assert.Single(issues, issue => issue.RuleId == "IFC_PORT_DIRECTION");
            Assert.Contains("'Inner'", warning.Message, StringComparison.Ordinal);
            string saved = copy.ToStepString();
            Assert.Equal(2, Read(saved).OfType("IFCRELVOIDSELEMENT").Count());
            Assert.Equal(2, Open(saved).AllPorts.Count());
        }
    }

    private static IfcModel CreateNestedFilling(IfcSchema schema, bool listed)
    {
        var source = IfcModel.Create("Source", schema);
        var wall = source.AddExtrudedRectangle("Host", 300, 4000, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        var panel = source.AddExtrudedRectangle("Panel", 80, 980, 2080, ifcType: "IFCBUILDINGELEMENTPROXY");
        var opening = source.AddOpening(wall, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100), filling: panel);
        var cut = source.AddOpening(panel, "Panel cut", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(80, 100), 150));
        IfcModel.ConnectPorts(IfcModel.AddDistributionPort(opening, "Outer", IfcFlowDirection.Source),
            IfcModel.AddDistributionPort(cut, "Inner", IfcFlowDirection.NotDefined));
        if (!listed) Assert.Single(source.Storeys).Elements.Remove(panel);
        return source;
    }

    [Fact]
    public void CopiesReportOmittedBoundaryConnectionGeometry()
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        var wall = source.AddExtrudedRectangle("Partition", 100, 1500, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        var room = source.AddSpace("Room");
        room.Boundaries.Add(new() { Name = "With surface", RelatedBuildingElement = wall });
        room.Boundaries.Add(new() { Name = "Without surface", RelatedBuildingElement = wall });
        string text = source.ToStepString();
        var original = Assert.Single(Read(text).OfType("IFCRELSPACEBOUNDARY"), b => b.GetString(2) == "With surface");
        string[] args = original.Arguments.ToArray();
        args[6] = @"\N\#5004\F\";
        text = text.Replace($"#{original.Id}=IFCRELSPACEBOUNDARY({original.RawArgs});",
            $"#{original.Id}=IFCRELSPACEBOUNDARY({string.Join(',', args)});", StringComparison.Ordinal);
        text = text.Insert(text.LastIndexOf("ENDSEC;", StringComparison.Ordinal), """
            #5001=IFCCARTESIANPOINT((0.,0.,0.));
            #5002=IFCAXIS2PLACEMENT3D(#5001,$,$);
            #5003=IFCPLANE(#5002);
            #5004=IFCCONNECTIONSURFACEGEOMETRY(#5003,$);

            """);

        var input = Open(text);
        var metres = IfcModel.Create("Other", IfcSchema.Ifc4);
        metres.LengthUnit = IfcLengthUnit.Metre;
        foreach (var model in new[] { input, input.Extract(_ => true), IfcModel.Merge([metres, input]) })
        {
            var step = Read(model.ToStepString());
            var boundaries = step.OfType("IFCRELSPACEBOUNDARY").ToArray();
            Assert.Equal(2, boundaries.Length);
            Assert.All(boundaries, boundary =>
            {
                Assert.Equal("Room", step.Find(boundary.GetRef(4))!.GetString(2));
                Assert.Equal("Partition", step.Find(boundary.GetRef(5))!.GetString(2));
                Assert.Null(boundary.GetRef(6));
            });
            string warning = Assert.Single(model.SaveWarnings);
            Assert.Contains("'With surface'", warning, StringComparison.Ordinal);
            Assert.Contains("#5004", warning, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CopiesKeepOneRoomWithItsBoundaryAndPortPerInput(bool listedTwice)
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        var wall = source.AddExtrudedRectangle("Partition", 100, 1500, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        var room = source.AddSpace("Room");
        room.Boundaries.Add(new() { Name = "Partition", RelatedBuildingElement = wall });
        IfcModel.AddDistributionPort(room, "Inlet", IfcFlowDirection.Sink);
        var input = Open(source.ToStepString());
        if (listedTwice) Assert.Single(input.Storeys).Spaces.Add(Assert.Single(input.AllSpaces));

        foreach (var (model, count) in new[] { (input.Extract(_ => true), 1), (IfcModel.Merge([input, input]), 2) })
        {
            Assert.Equal(count, model.AllSpaces.Count());
            var reopened = Open(model.ToStepString());
            Assert.Equal(count, reopened.AllSpaces.Count());
            Assert.Equal(count, reopened.AllSpaces.Select(s => s.GlobalId).Distinct().Count());
            Assert.All(reopened.AllSpaces, copy =>
            {
                Assert.Equal("Partition", Assert.Single(copy.Boundaries).RelatedBuildingElement!.Name);
                Assert.Equal("Inlet", Assert.Single(copy.Ports).Name);
            });
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SpaceMaterialAssociationIsWrittenOnlyInIfc2x3(IfcSchema schema)
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc2x3);
        var room = source.AddSpace("Room");
        var product = source.AddExtrudedRectangle("Partition", 100, 1500, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        room.Material = product.Material = new IfcMaterial { Name = "Limestone" };
        var input = Open(source.ToStepString());
        Assert.Equal("Limestone", Assert.Single(input.AllSpaces).Material?.Name);

        var extracted = input.Extract(_ => true);
        extracted.Schema = schema;
        foreach (var model in new[] { extracted, IfcModel.Merge([IfcModel.Create("Other", schema), input]) })
        {
            var step = Read(model.ToStepString());
            int roomId = Assert.Single(step.OfType("IFCSPACE")).Id;
            int productId = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY")).Id;
            var targets = step.OfType("IFCRELASSOCIATESMATERIAL").SelectMany(relation => relation.GetRefList(4)).ToArray();
            Assert.Contains(productId, targets);
            Assert.Equal(schema == IfcSchema.Ifc2x3, targets.Contains(roomId));
            Assert.Equal(schema == IfcSchema.Ifc4, model.SaveWarnings.Any(w => w.Contains("'Room'", StringComparison.Ordinal) &&
                w.Contains("IFCSPACE", StringComparison.Ordinal)));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, "IFCVOIDINGFEATURE", "IFCVOIDINGFEATURE")]
    [InlineData(IfcSchema.Ifc4, "IFCOPENINGELEMENT", "IFCOPENINGELEMENT")]
    [InlineData(IfcSchema.Ifc2x3, "IFCVOIDINGFEATURE", "IFCOPENINGELEMENT")]
    public void SubtractionFeatureDoesNotAssociateMaterial(IfcSchema schema, string requestedClass, string writtenClass)
    {
        var source = IfcModel.Create("Source", schema);
        var host = source.AddExtrudedRectangle("Host", 300, 4000, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        var feature = source.AddOpening(host, "Cutout", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100));
        feature.IfcType = requestedClass;
        var material = new IfcMaterial { Name = "Limestone" };
        host.Material = material;
        foreach (bool assigned in new[] { false, true })
        {
            feature.Material = assigned ? material : null;
            foreach (var model in new[] { source, source.Extract(_ => true), IfcModel.Merge([source, IfcModel.Create("Other", schema)]) })
            {
                var step = Read(model.ToStepString());
                var cut = Assert.Single(step.OfType("IFCRELVOIDSELEMENT"));
                Assert.Equal(writtenClass, step.Find(cut.GetRef(5))!.Type);
                var association = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"));
                Assert.Equal(cut.GetRef(4), Assert.Single(association.GetRefList(4)));
                Assert.Equal(assigned, model.SaveWarnings.Any(w => w.Contains("'Cutout'", StringComparison.Ordinal) &&
                    w.Contains(writtenClass, StringComparison.Ordinal) && w.Contains("Material", StringComparison.Ordinal)));
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void DuplicateHostWritesSeparateVoidAndFillRelationships(IfcSchema schema, bool withFilling)
    {
        var source = IfcModel.Create("Source", schema);
        var wall = source.AddExtrudedRectangle("Wall", 300, 4000, 2700, ifcType: "IFCWALL");
        var door = withFilling ? new IfcElement
        {
            Id = 900,
            Name = "Door",
            IfcType = "IFCDOOR",
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(80, 980), 2080),
        } : null;
        var opening = source.AddOpening(wall, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100), filling: door);
        if (door is not null)
        {
            var inlet = IfcModel.AddDistributionPort(opening, "Inlet", IfcFlowDirection.Sink);
            var outlet = IfcModel.AddDistributionPort(door, "Outlet", IfcFlowDirection.Source);
            IfcModel.ConnectPorts(outlet, inlet);
        }

        // Reopening makes the filling a listed product. Both it and the opening-only form must save.
        foreach (var input in new[] { source, Open(source.ToStepString()) })
        {
            var storey = Assert.Single(input.Storeys);
            storey.Elements.Add(Assert.Single(storey.Elements, e => e.Name == "Wall"));
            foreach (var copy in new[] { input.Extract(_ => true), IfcModel.Merge([input, IfcModel.Create("Other", schema)]) })
            {
                string text = copy.ToStepString();
                var step = Read(text);
                var voids = step.OfType("IFCRELVOIDSELEMENT").ToArray();
                Assert.Equal(2, voids.Length);
                Assert.Equal(2, voids.Select(r => r.GetRef(4)).Distinct().Count());
                Assert.Equal(2, voids.Select(r => r.GetRef(5)).Distinct().Count());
                var fills = step.OfType("IFCRELFILLSELEMENT").ToArray();
                Assert.Equal(withFilling ? 2 : 0, fills.Length);
                if (withFilling)
                {
                    Assert.Equal(voids.Select(r => r.GetRef(5)).Order(), fills.Select(r => r.GetRef(4)).Order());
                    Assert.Equal(2, fills.Select(r => r.GetRef(5)).Distinct().Count());
                    Assert.All(fills, r => Assert.Equal("IFCDOOR", step.Find(r.GetRef(5))!.Type));
                }
                var globalIds = step.Entities.Values.Select(e => e.GetString(0)).Where(id => id?.Length == 22).ToArray();
                Assert.Equal(globalIds.Length, globalIds.Distinct().Count());
                var reopened = Open(text);
                Assert.Equal(2, reopened.AllOpenings.Count());
                if (withFilling)
                    Assert.All(reopened.AllOpenings, o =>
                        Assert.Same(Assert.Single(o.Filling!.Ports), Assert.Single(o.Ports).ConnectedPort));
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void CopiedOpeningsKeepIndependentExtrusionDimensions(IfcSchema schema, bool merge)
    {
        var source = IfcModel.Create("Source", schema);
        var wall = source.AddExtrudedRectangle("Wall", 300, 4000, 2700, ifcType: "IFCWALL");
        source.AddOpening(wall, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100));
        source = Open(source.ToStepString());
        var storey = Assert.Single(source.Storeys);
        storey.Elements.Add(Assert.Single(storey.Elements));
        var copy = merge ? IfcModel.Merge([source, IfcModel.Create("Other", schema)]) : source.Extract(_ => true);
        var openings = copy.AllOpenings.ToArray();
        Assert.Equal(2, openings.Length);
        var edited = Assert.IsType<IfcExtrudedAreaSolid>(openings[1].Solid);
        edited.Depth = 2080;
        Assert.IsType<IfcRectangleProfileDef>(edited.Profile).YDim = 990;
        Assert.NotEqual(openings[0].GlobalId, openings[1].GlobalId);

        string saved = copy.ToStepString();
        foreach (string text in new[] { saved, Open(saved).ToStepString() })
        {
            var step = Read(text);
            Assert.Equal(2, step.OfType("IFCRELVOIDSELEMENT").Count());
            AssertDimensions(step, openings[0].GlobalId, 2100, 1000);
            AssertDimensions(step, openings[1].GlobalId, 2080, 990);
        }
        var original = Assert.Single(source.AllOpenings.Distinct());
        Assert.Equal(2100, original.Solid!.Depth);
        Assert.Equal(1000, Assert.IsType<IfcRectangleProfileDef>(original.Solid.Profile).YDim);

        static void AssertDimensions(StepFile step, string? globalId, double depth, double span)
        {
            var opening = Assert.Single(step.OfType("IFCRELVOIDSELEMENT").Select(r => step.Find(r.GetRef(5))!),
                e => e.GetString(0) == globalId);
            var shape = step.Find(opening.GetRef(6))!;
            var body = Assert.Single(shape.GetRefList(2).Select(id => step.Find(id)!), e => e.GetString(1) == "Body");
            var solid = step.Find(Assert.Single(body.GetRefList(3)))!;
            Assert.Equal("IFCEXTRUDEDAREASOLID", solid.Type);
            Assert.Equal(depth, solid.GetReal(3));
            Assert.Equal(span, step.Find(solid.GetRef(0))!.GetReal(4));
        }
    }

    [Fact]
    public void DuplicateHostDoesNotBringBackAnExcludedListedFilling()
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        var host = source.AddExtrudedRectangle("Host", 300, 4000, 2700);
        var panel = source.AddExtrudedRectangle("Panel", 80, 980, 2080);
        source.AddOpening(host, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100), filling: panel);
        Assert.Single(source.Storeys).Elements.Add(host);

        var step = Read(source.Extract(e => e == host).ToStepString());
        Assert.Equal(2, step.OfType("IFCRELVOIDSELEMENT").Count());
        Assert.Empty(step.OfType("IFCRELFILLSELEMENT"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void DuplicateHostResolvesRealizingElement(bool hostRealizesLink, bool crossInput)
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        var host = source.AddExtrudedRectangle("Host A", 300, 4000, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        var filling = source.AddExtrudedRectangle("Panel", 80, 980, 2080, ifcType: "IFCBUILDINGELEMENTPROXY");
        var opening = source.AddOpening(host, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100), filling: filling);
        var coupling = source.AddExtrudedRectangle("Coupling A", 200, 200, 100, ifcType: "IFCBUILDINGELEMENTPROXY");
        IfcModel.ConnectPorts(IfcModel.AddDistributionPort(opening, "Out", IfcFlowDirection.Source),
            IfcModel.AddDistributionPort(filling, "In", IfcFlowDirection.Sink));
        IfcModel.ConnectPorts(IfcModel.AddDistributionPort(filling, "External out", IfcFlowDirection.Source),
            IfcModel.AddDistributionPort(coupling, "External in", IfcFlowDirection.Sink));

        string text = source.ToStepString();
        var step = Read(text);
        var link = Assert.Single(step.OfType("IFCRELCONNECTSPORTS"), r => step.Find(r.GetRef(4))!.GetString(2) == "Out");
        int realizingId = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"), e =>
            e.GetString(2) == (hostRealizesLink ? "Host A" : "Coupling A")).Id;
        text = text.Replace($"#{link.Id}=IFCRELCONNECTSPORTS({link.RawArgs});",
            $"#{link.Id}=IFCRELCONNECTSPORTS({string.Join(',', link.Arguments.Take(6))},#{realizingId});", StringComparison.Ordinal);
        var input = Open(text);
        var single = Read(input.ToStepString());
        Assert.NotNull(Assert.Single(single.OfType("IFCRELCONNECTSPORTS"), r => single.Find(r.GetRef(4))!.GetString(2) == "Out").GetRef(6));
        var other = Open(text.Replace("'Host A'", "'Host B'", StringComparison.Ordinal)
            .Replace("'Coupling A'", "'Coupling B'", StringComparison.Ordinal));
        foreach (var model in new[] { input, other })
        {
            var storey = Assert.Single(model.Storeys);
            storey.Elements.Add(Assert.Single(storey.Elements, e => e.Name.StartsWith("Host ", StringComparison.Ordinal)));
        }

        if (crossInput)
        {
            var listed = Assert.Single(input.Storeys).Elements;
            var movedCoupling = Assert.Single(listed, e => e.Name == "Coupling A");
            listed.Remove(movedCoupling);
            Assert.Single(other.Storeys).Elements.Add(movedCoupling);
        }
        var outputs = new List<(IfcModel Model, int Inputs)>();
        if (!crossInput) outputs.Add((input.Extract(_ => true), 1));
        outputs.Add((IfcModel.Merge([input, other]), 2));
        foreach (var (model, inputs) in outputs)
        {
            var current = model;
            for (int round = 0; round < 2; round++)
            {
                string saved = current.ToStepString();
                step = Read(saved);
                var ports = step.OfType("IFCRELNESTS").SelectMany(n => n.GetRefList(5).Select(port => (port, Host: n.GetRef(4))))
                    .ToDictionary(pair => pair.port, pair => pair.Host);
                var links = step.OfType("IFCRELCONNECTSPORTS").ToArray();
                var internalLinks = links.Where(r => step.Find(r.GetRef(4))!.GetString(2) == "Out").ToArray();
                Assert.Equal(2 * inputs, internalLinks.Length);
                Assert.Equal(3 * inputs, links.Length); // Outside endpoints stay with the primary graph.
                var voids = step.OfType("IFCRELVOIDSELEMENT").ToDictionary(r => r.GetRef(5)!.Value);
                var fills = step.OfType("IFCRELFILLSELEMENT").ToDictionary(r => r.GetRef(4)!.Value);
                var openingsByFilling = fills.ToDictionary(pair => pair.Value.GetRef(5)!.Value, pair => pair.Key);
                var externalLinks = links.Except(internalLinks).ToArray();
                Assert.Equal(inputs, externalLinks.Select(r => ports[r.GetRef(5)!.Value]).Distinct().Count());
                foreach (var connection in externalLinks)
                {
                    int fillingId = ports[connection.GetRef(4)!.Value]!.Value;
                    var wall = step.Find(voids[openingsByFilling[fillingId]].GetRef(4))!;
                    var externalHost = step.Find(ports[connection.GetRef(5)!.Value])!;
                    Assert.Equal($"Coupling {wall.GetString(2)![^1]}", externalHost.GetString(2));
                }
                foreach (var connection in internalLinks)
                {
                    int openingId = ports[connection.GetRef(4)!.Value]!.Value;
                    Assert.Equal(fills[openingId].GetRef(5), ports[connection.GetRef(5)!.Value]);
                    int? wallId = voids[openingId].GetRef(4);
                    string hostName = step.Find(wallId)!.GetString(2)!;
                    var expected = hostRealizesLink ? wallId : Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"),
                        e => e.GetString(2) == $"Coupling {hostName[^1]}").Id;
                    Assert.Equal(expected, connection.GetRef(6));
                }
                Assert.DoesNotContain(current.SaveWarnings, w => w.Contains("RealizingElement", StringComparison.Ordinal));
                current = Open(saved);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CopyPreservesDoorDimensionsAndRecessType(bool turnedDoor)
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var host = source.AddExtrudedRectangle("Host", 4, 0.3, 2.7, ifcType: "IFCBUILDINGELEMENTPROXY");
        var door = source.AddExtrudedRectangle("Door", 0.98, 0.08, 2.075, ifcType: "IFCDOOR");
        source.AddOpening(host, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 0.3), 2.1), filling: door);
        source.AddOpening(host, "Recess", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(0.2, 0.1), 0.3)
        {
            Position = new IfcVector3(1.5, 0.1, 1),
        });

        string text = source.ToStepString();
        var step = Read(text);
        var writtenDoor = Assert.Single(step.OfType("IFCDOOR"));
        var recess = Assert.Single(step.OfType("IFCOPENINGELEMENT"), e => e.GetString(2) == "Recess");
        string[] doorArgs = [.. writtenDoor.Arguments.Take(8), "2.075", "0.98", ".DOOR.", ".SINGLE_SWING_LEFT.", "$"];
        if (turnedDoor)
        {
            var placement = step.Find(writtenDoor.GetRef(5))!;
            doorArgs[5] = "#5000";
            text = text.Insert(text.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
                #5000=IFCLOCALPLACEMENT(#{placement.GetRef(0)},#5001);
                #5001=IFCAXIS2PLACEMENT3D(#5002,#5003,#5004);
                #5002=IFCCARTESIANPOINT((0.,0.,0.));
                #5003=IFCDIRECTION((0.,0.,1.));
                #5004=IFCDIRECTION((0.,1.,0.));

                """);
            text = text.Replace($"#{placement.Id}=IFCLOCALPLACEMENT({placement.RawArgs});", "", StringComparison.Ordinal);
        }
        text = text.Replace($"#{writtenDoor.Id}=IFCDOOR({writtenDoor.RawArgs});",
            $"#{writtenDoor.Id}=IFCDOOR({string.Join(',', doorArgs)});", StringComparison.Ordinal);
        text = text.Replace($"#{recess.Id}=IFCOPENINGELEMENT({recess.RawArgs});",
            $"#{recess.Id}=IFCOPENINGELEMENT({string.Join(',', recess.Arguments.Take(8))},.RECESS.);", StringComparison.Ordinal);
        var input = Open(text);
        var metres = IfcModel.Create("Metres", IfcSchema.Ifc4);
        metres.LengthUnit = IfcLengthUnit.Metre;
        var millimetres = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        millimetres.LengthUnit = IfcLengthUnit.Millimetre;

        foreach (var (model, scaled) in new[] { (input, false), (input.Extract(_ => true), false),
            (IfcModel.Merge([metres, input]), false), (IfcModel.Merge([millimetres, input]), true) })
        {
            var current = model;
            for (int round = 0; round < 2; round++)
            {
                string saved = current.ToStepString();
                step = Read(saved);
                var project = Assert.Single(step.OfType("IFCPROJECT"));
                var units = step.Find(project.GetRef(8))!;
                var length = Assert.Single(units.GetRefList(0).Select(id => step.Find(id)!), u => u.GetRaw(1) == ".LENGTHUNIT.");
                Assert.Equal(scaled ? ".MILLI." : null, length.GetRaw(2));
                var fill = Assert.Single(step.OfType("IFCRELFILLSELEMENT"));
                var voids = step.OfType("IFCRELVOIDSELEMENT").ToArray();
                Assert.Equal(2, voids.Length);
                var openingVoid = Assert.Single(voids, v => v.GetRef(5) == fill.GetRef(4));
                var recessVoid = Assert.Single(voids, v => v.Id != openingVoid.Id);
                Assert.Equal(Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY")).Id, openingVoid.GetRef(4));
                Assert.Equal(openingVoid.GetRef(4), recessVoid.GetRef(4));
                Assert.Equal(".OPENING.", step.Find(fill.GetRef(4))!.GetRaw(8));
                Assert.Equal(".RECESS.", step.Find(recessVoid.GetRef(5))!.GetRaw(8));
                var filling = step.Find(fill.GetRef(5))!;
                Assert.Equal("IFCDOOR", filling.Type);
                Assert.Equal(scaled ? 2075 : 2.075, filling.GetReal(8));
                Assert.Equal(scaled ? 980 : 0.98, filling.GetReal(9));
                Assert.Equal(".DOOR.", filling.GetRaw(10));
                Assert.Equal(turnedDoor ? null : ".SINGLE_SWING_LEFT.", filling.GetRaw(11));
                Assert.Equal(turnedDoor && round == 0, current.SaveWarnings.Any(w => w.Contains("local axes", StringComparison.Ordinal)));
                current = Open(saved);
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    public void RepeatedFillingsKeepTheirOwnOpeningsAndStorey(IfcSchema schema, bool listed)
    {
        var source = IfcModel.Create("Source", schema);
        var host = source.AddExtrudedRectangle("Host", 300, 4000, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        var upper = source.AddStorey("Upper", 3000);
        var panel = source.AddExtrudedRectangle("Panel", 80, 980, 2080, storey: upper, ifcType: "IFCBUILDINGELEMENTPROXY");
        source.AddOpening(host, "Outer opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100), filling: panel);
        source.AddOpening(panel, "Panel cut", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(80, 100), 150));
        var input = Open(source.ToStepString());
        var hostStorey = Assert.Single(input.Storeys, s => s.Name != "Upper");
        hostStorey.Elements.Add(Assert.Single(hostStorey.Elements));
        if (!listed) Assert.Single(input.Storeys, s => s.Name == "Upper").Elements.Clear();

        foreach (var model in new[] { input.Extract(_ => true), IfcModel.Merge([input, IfcModel.Create("Other", schema)]) })
        {
            var current = model;
            for (int round = 0; round < 2; round++)
            {
                string saved = current.ToStepString();
                var step = Read(saved);
                var voids = step.OfType("IFCRELVOIDSELEMENT").ToArray();
                foreach (var fill in step.OfType("IFCRELFILLSELEMENT"))
                {
                    int panelId = fill.GetRef(5)!.Value;
                    var innerVoid = Assert.Single(voids, v => v.GetRef(4) == panelId);
                    Assert.Equal("Panel cut", step.Find(innerVoid.GetRef(5))!.GetString(2));
                    var outerVoid = Assert.Single(voids, v => v.GetRef(5) == fill.GetRef(4));
                    Assert.Equal(step.Find(outerVoid.GetRef(5))!.GetRef(5), step.Find(step.Find(panelId)!.GetRef(5))!.GetRef(0));
                }
                var reopened = Open(saved);
                var panels = reopened.AllElements.Where(e => e.Name == "Panel").ToArray();
                Assert.Equal(2, panels.Length);
                Assert.All(panels, p => Assert.Equal("Panel cut", Assert.Single(p.Openings).Name));
                var containingStorey = Assert.Single(reopened.Storeys, s => (s.Name == "Upper") == listed);
                Assert.Equal(panels.Select(p => p.GlobalId).Order(),
                    containingStorey.Elements.Where(e => e.Name == "Panel").Select(e => e.GlobalId).Order());
                var fillings = reopened.AllOpenings.Where(o => o.Name == "Outer opening").Select(o => o.Filling).ToArray();
                Assert.Equal(2, fillings.Length);
                Assert.All(panels, p => Assert.Single(fillings, filling => ReferenceEquals(p, filling)));
                current = reopened;
            }
        }
    }

    [Fact]
    public void AdjacentSpacesKeepTheirSharedVirtualElementPerInput()
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        source.AddSpace("A").Boundaries.Add(new() { Name = "Shared A", PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual });
        var b = source.AddSpace("B");
        b.Boundaries.Add(new() { Name = "Shared B", PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual });
        b.Boundaries.Add(new() { Name = "Other", PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual });
        string text = source.ToStepString();
        var original = Read(text).OfType("IFCRELSPACEBOUNDARY").ToDictionary(r => r.GetString(2)!);
        int sharedId = original["Shared A"].GetRef(5)!.Value;
        int replacedId = original["Shared B"].GetRef(5)!.Value;
        string globalId = Read(text).Find(sharedId)!.GetString(0)!;
        // Turn two separately authored fallback elements into one source delimiter for the adjacent rooms.
        text = text.Replace($",#{replacedId},$,.VIRTUAL.", $",#{sharedId},$,.VIRTUAL.", StringComparison.Ordinal);
        var input = Open(text);
        string[] boundaryNames = ["Shared A", "Shared B"];
        string[] spaceNames = ["A", "B"];

        foreach (var (model, occurrences) in new[]
        {
            (input, 1), (input.Extract(_ => true), 1),
            (IfcModel.Merge([input, input]), 2), (IfcModel.Merge([input, Open(text)]), 2),
        })
        {
            var current = model;
            for (int round = 0; round < 2; round++)
            {
                string saved = current.ToStepString();
                var step = Read(saved);
                var sharedPairs = step.OfType("IFCRELSPACEBOUNDARY")
                    .Where(r => r.GetString(2) != "Other").GroupBy(r => r.GetRef(5)).ToArray();
                Assert.Equal(occurrences, sharedPairs.Length);
                Assert.All(sharedPairs, pair =>
                {
                    Assert.Equal(boundaryNames, pair.Select(r => r.GetString(2)).Order());
                    Assert.Equal(spaceNames, pair.Select(r => step.Find(r.GetRef(4))!.GetString(2)).Order());
                    Assert.Equal("IFCVIRTUALELEMENT", step.Find(pair.Key)!.Type);
                });
                var targets = step.OfType("IFCVIRTUALELEMENT").ToArray();
                Assert.Equal(2 * occurrences, targets.Length);
                Assert.Single(targets, t => t.GetString(0) == globalId);
                Assert.Equal(targets.Length, targets.Select(t => t.GetString(0)).Distinct().Count());
                current = Open(saved);
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void CopiesKeepClassificationTargetsOnSpaceOpeningAndFilling(IfcSchema schema)
    {
        var source = IfcModel.Create("Source", schema);
        var host = source.AddExtrudedRectangle("Host", 300, 4000, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        var filling = new IfcElement
        {
            Name = "Panel", Id = 900, IfcType = "IFCBUILDINGELEMENTPROXY",
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(80, 980), 2080),
        };
        var opening = source.AddOpening(host, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100), filling: filling);
        var room = source.AddSpace("Room");
        var system = new IfcClassification { Name = "Inventory", Source = "Example", Edition = "1" };
        opening.Classifications.Add(new() { Identification = "O", Classification = system });
        filling.Classifications.Add(new() { Identification = "P", Classification = system });
        room.Classifications.Add(new() { Identification = "R", Classification = system });

        var input = Open(source.ToStepString());
        var other = IfcModel.Create("Other", schema);
        other.LengthUnit = IfcLengthUnit.Metre;
        foreach (var model in new[] { input, input.Extract(_ => true), IfcModel.Merge([other, input]) })
        {
            var step = Read(model.ToStepString());
            var fill = Assert.Single(step.OfType("IFCRELFILLSELEMENT"));
            Assert.Equal(Assert.Single(step.OfType("IFCRELVOIDSELEMENT")).GetRef(5), fill.GetRef(4));
            var expected = new Dictionary<string, int?>
            {
                ["O"] = fill.GetRef(4), ["P"] = fill.GetRef(5), ["R"] = Assert.Single(step.OfType("IFCSPACE")).Id,
            };
            var associations = step.OfType("IFCRELASSOCIATESCLASSIFICATION").ToArray();
            Assert.Equal(expected.Count, associations.Length);
            foreach (var assoc in associations)
            {
                var reference = step.Find(assoc.GetRef(5))!;
                Assert.Equal(expected[reference.GetString(1)!], Assert.Single(assoc.GetRefList(4)));
                Assert.Equal("Inventory", step.Find(reference.GetRef(3))!.GetString(3));
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void GroupSystemAndZonePropertySetsSurviveSaveAndCopy(IfcSchema schema)
    {
        var source = IfcModel.Create("Source", schema);
        var product = source.AddExtrudedRectangle("Product", 300, 4000, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        var room = source.AddSpace("Room");
        IfcGroup[] groups =
        [
            source.AddGroup("Envelope", elements: [product]),
            source.AddSystem("Water", "PLUMBING", [product]),
            source.AddZone("Offices", spaces: [room]),
        ];
        foreach (var group in groups)
        {
            group.GetOrCreatePropertySet("Grouping").Add("Label", group.Name);
            group.GetOrCreatePropertySet("Empty");
        }

        foreach (var model in new[] { source, source.Extract(_ => true), IfcModel.Merge([source, IfcModel.Create("Other", schema)]) })
        {
            string written = model.ToStepString();
            for (int round = 0; round < 2; round++)
            {
                var step = Read(written);
                var assignments = step.OfType("IFCRELASSIGNSTOGROUP").ToArray();
                Assert.Equal(groups.Length, assignments.Length);
                foreach (var assignment in assignments)
                {
                    var group = step.Find(assignment.GetRef(6))!;
                    var relation = Assert.Single(step.OfType("IFCRELDEFINESBYPROPERTIES"), r => r.GetRefList(4).Contains(group.Id));
                    var set = step.Find(relation.GetRef(5))!;
                    Assert.Equal("Grouping", set.GetString(2));
                    Assert.Equal("Label", step.Find(Assert.Single(set.GetRefList(4)))!.GetString(0));
                }

                var reopened = Open(written);
                IfcGroup[] reopenedGroups = [Assert.Single(reopened.Groups), Assert.Single(reopened.Systems), Assert.Single(reopened.Zones)];
                Assert.All(reopenedGroups, group => Assert.Equal(group.Name, Assert.Single(group.PropertySets).GetValue("Label")));
                written = reopened.ToStepString();
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, "IFCOPENINGELEMENT")]
    [InlineData(IfcSchema.Ifc2x3, null)]
    public void VirtualOpeningBoundaryUsesOnlyASchemaValidTarget(IfcSchema schema, string? expectedClass)
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        var host = source.AddExtrudedRectangle("Host", 300, 4000, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        var opening = source.AddOpening(host, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100));
        var space = source.AddSpace("Room");
        space.Boundaries.Add(new() { Name = "Virtual", PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual, RelatedBuildingElement = opening });
        space.Boundaries.Add(new() { Name = "Physical", RelatedBuildingElement = host });

        var input = Open(source.ToStepString());
        Assert.Same(Assert.Single(input.AllOpenings), Assert.Single(Assert.Single(input.AllSpaces).Boundaries, b => b.Name == "Virtual").RelatedBuildingElement);
        foreach (var model in new[] { input, input.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", schema), input]) })
        {
            model.Schema = schema;
            var step = Read(model.ToStepString());
            var boundaries = step.OfType("IFCRELSPACEBOUNDARY").ToDictionary(r => r.GetString(2)!);
            Assert.Equal(expectedClass, step.Find(boundaries["Virtual"].GetRef(5))?.Type);
            Assert.Equal("IFCBUILDINGELEMENTPROXY", step.Find(boundaries["Physical"].GetRef(5))!.Type);
            Assert.Equal(schema == IfcSchema.Ifc2x3, model.SaveWarnings.Any(w => w.Contains("IFCOPENINGELEMENT", StringComparison.Ordinal)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VirtualSurfaceDelimiterKeepsItsClassGeometryAndSharedIdentity(bool withBody)
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        source.AddSpace("A").Boundaries.Add(new() { Name = "A", PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual });
        source.AddSpace("B").Boundaries.Add(new() { Name = "B", PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual });
        string text = source.ToStepString();
        var step = Read(text);
        var delimiters = step.OfType("IFCVIRTUALELEMENT").ToArray();
        int id = delimiters[0].Id;
        string guid = delimiters[0].GetString(0)!;
        text = text.Replace($",#{delimiters[1].Id},$,.VIRTUAL.", $",#{id},$,.VIRTUAL.", StringComparison.Ordinal);
        if (withBody)
        {
            int placement = step.OfType("IFCSPACE").First().GetRef(5)!.Value;
            int context = Assert.Single(step.OfType("IFCGEOMETRICREPRESENTATIONSUBCONTEXT"), r => r.GetString(0) == "Body").Id;
            text = text.Replace($"#{id}=IFCVIRTUALELEMENT({delimiters[0].RawArgs});",
                $"#{id}=IFCVIRTUALELEMENT('{guid}',#{delimiters[0].GetRef(1)},'Delimiter',$,$,#{placement},#5009,$);", StringComparison.Ordinal);
            text = text.Insert(text.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
                #5000=IFCCARTESIANPOINT((10.,20.,30.));
                #5001=IFCCARTESIANPOINT((10.,120.,30.));
                #5002=IFCCARTESIANPOINT((10.,20.,230.));
                #5003=IFCPOLYLOOP((#5000,#5001,#5002));
                #5004=IFCFACEOUTERBOUND(#5003,.T.);
                #5005=IFCFACE((#5004));
                #5006=IFCCONNECTEDFACESET((#5005));
                #5007=IFCFACEBASEDSURFACEMODEL((#5006));
                #5008=IFCSHAPEREPRESENTATION(#{context},'Body','SurfaceModel',(#5007));
                #5009=IFCPRODUCTDEFINITIONSHAPE($,$,(#5008));

                """);
        }

        var input = Open(text);
        foreach (var model in new[] { input, input.Extract(_ => true), IfcModel.Merge([input, IfcModel.Create("Other", IfcSchema.Ifc4)]) })
        {
            var current = model;
            for (int round = 0; round < 2; round++)
            {
                current.UseTessellationInIfc4 = true;
                string saved = current.ToStepString();
                step = Read(saved);
                var target = step.Find(Assert.Single(step.OfType("IFCRELSPACEBOUNDARY").Select(r => r.GetRef(5)).Distinct()))!;
                Assert.Equal(2, step.OfType("IFCRELSPACEBOUNDARY").Count());
                Assert.Equal("IFCVIRTUALELEMENT", target.Type);
                Assert.Equal(guid, target.GetString(0));
                Assert.Equal(withBody, target.GetRef(6).HasValue);
                if (withBody)
                {
                    var shape = step.Find(target.GetRef(6))!;
                    Assert.Equal("SurfaceModel", step.Find(Assert.Single(shape.GetRefList(2)))!.GetString(2));
                }
                current = Open(saved);
                if (withBody)
                {
                    var mesh = Assert.Single(current.AllElements, e => e.Name == "Delimiter").GetEffectiveMesh()!;
                    Assert.Equal(3, mesh.Indices.Count);
                    Assert.Contains(new IfcVector3(10, 20, 230), mesh.Vertices);
                }
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void OpeningDefinitionsAreWrittenAgainstTheOpening(IfcSchema schema)
    {
        var source = IfcModel.Create("Source", schema);
        var host = source.AddExtrudedRectangle("Host", 300, 4000, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        source.AddOpening(host, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100));
        host.GetOrCreatePropertySet("Pset_OpeningElementCommon").Add("Reference", "A1");
        var quantities = new IfcQuantitySet("Opening quantities");
        quantities.AddLength("Width", 1000);
        host.QuantitySets.Add(quantities);

        string text = source.ToStepString();
        var step = Read(text);
        var voidRelation = Assert.Single(step.OfType("IFCRELVOIDSELEMENT"));
        foreach (var relation in step.OfType("IFCRELDEFINESBYPROPERTIES"))
        {
            string args = relation.RawArgs.Replace($"(#{voidRelation.GetRef(4)})", $"(#{voidRelation.GetRef(5)})", StringComparison.Ordinal);
            text = text.Replace($"#{relation.Id}=IFCRELDEFINESBYPROPERTIES({relation.RawArgs});",
                $"#{relation.Id}=IFCRELDEFINESBYPROPERTIES({args});", StringComparison.Ordinal);
        }
        var input = Open(text);
        foreach (var model in new[] { input, input.Extract(_ => true), IfcModel.Merge([input, IfcModel.Create("Other", schema)]) })
        {
            AssertOpeningDefinitions(model);
            string saved = model.ToStepString();
            step = Read(saved);
            int openingId = Assert.Single(step.OfType("IFCRELVOIDSELEMENT")).GetRef(5)!.Value;
            var definitions = step.OfType("IFCRELDEFINESBYPROPERTIES").ToArray();
            Assert.Equal(2, definitions.Length);
            Assert.All(definitions, r => Assert.Equal(openingId, Assert.Single(r.GetRefList(4))));
            AssertOpeningDefinitions(Open(saved));
        }

        static void AssertOpeningDefinitions(IfcModel model)
        {
            var opening = Assert.Single(model.AllOpenings);
            Assert.Equal("A1", Assert.Single(opening.PropertySets).GetValue("Reference"));
            Assert.Equal(1000, Assert.Single(opening.QuantitySets).GetLength("Width"));
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void GroupKeepsPropertySetsAndReportsOmittedQuantities(bool decorated, bool mixedSelect, bool timeOnly)
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        var product = source.AddExtrudedRectangle("Product", 300, 4000, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        var group = source.AddGroup("Envelope", elements: [product]);
        group.GetOrCreatePropertySet("First").Add("Label", "A");
        group.GetOrCreatePropertySet("Second").Add("Label", "B");

        string text = source.ToStepString();
        var step = Read(text);
        var relations = step.OfType("IFCRELDEFINESBYPROPERTIES").ToArray();
        Assert.Equal(2, relations.Length);
        var a = relations[0];
        var b = relations[1];
        string select = decorated
            ? $@"\N\IFCPROPERTYSETDEFINITIONSET\F\(\N\(#{a.GetRef(5)}\F\,\N\#{b.GetRef(5)},#5002)\F\)\N\"
            : $"IFCPROPERTYSETDEFINITIONSET((#{a.GetRef(5)},#{b.GetRef(5)}{(mixedSelect ? ",#5002" : "")}))";
        text = text.Replace($"#{a.Id}=IFCRELDEFINESBYPROPERTIES({a.RawArgs});",
                $"#{a.Id}=IFCRELDEFINESBYPROPERTIES({string.Join(',', a.Arguments.Take(5))},{select});", StringComparison.Ordinal)
            .Replace($"#{b.Id}=IFCRELDEFINESBYPROPERTIES({b.RawArgs});", "", StringComparison.Ordinal);
        text = text.Insert(text.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #5001={(timeOnly ? "IFCQUANTITYTIME('Duration',$,$,60.,$)" : "IFCQUANTITYLENGTH('Width',$,$,4000.,$)")};
            #5002=IFCELEMENTQUANTITY('{IfcGuid.NewGuid()}',#{a.GetRef(1)},'Envelope quantities',$,$,(#5001));

            """ + (mixedSelect ? "" : $"#5003=IFCRELDEFINESBYPROPERTIES('{IfcGuid.NewGuid()}',#{a.GetRef(1)},$,$,({StepWriter.Ref(Assert.Single(a.GetRefList(4)))}),#5002);\n"));

        var input = Open(text);
        string[] expected = ["First", "Second"];
        foreach (var model in new[] { input, input.Extract(_ => true), IfcModel.Merge([input, IfcModel.Create("Other", IfcSchema.Ifc4)]) })
        {
            AssertGroupSets(model);
            string saved = model.ToStepString();
            string warning = Assert.Single(model.SaveWarnings);
            Assert.Contains("'Envelope'", warning, StringComparison.Ordinal);
            Assert.Contains("'Envelope quantities'", warning, StringComparison.Ordinal);
            step = Read(saved);
            int groupId = Assert.Single(step.OfType("IFCGROUP")).Id;
            var sets = step.OfType("IFCRELDEFINESBYPROPERTIES").Where(r => r.GetRefList(4).Contains(groupId))
                .Select(r => step.Find(r.GetRef(5))!.GetString(2)).Order();
            Assert.Equal(expected, sets);
            AssertGroupSets(Open(saved));
        }

        static void AssertGroupSets(IfcModel model)
        {
            var sets = Assert.Single(model.Groups).PropertySets.ToDictionary(p => p.Name);
            Assert.Equal(2, sets.Count);
            Assert.Equal("A", sets["First"].GetValue("Label"));
            Assert.Equal("B", sets["Second"].GetValue("Label"));
        }
    }

    private static StepFile Read(string text)
    {
        using var reader = new StringReader(text);
        return StepReader.Read(reader);
    }

    private static IfcModel Open(string text)
    {
        using var reader = new StringReader(text);
        return IfcModel.Open(reader);
    }
}