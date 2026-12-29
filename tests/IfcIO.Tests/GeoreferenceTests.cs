using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

// IFC4 IfcMapConversion and IfcProjectedCRS are read and written again
public class GeoreferenceTests
{
    private static StepFile Read(string step)
    {
        using var reader = new StringReader(step);
        return StepReader.Read(reader);
    }

    private static IfcModel Open(string step)
    {
        using var reader = new StringReader(step);
        return IfcModel.Open(reader);
    }

    private static IfcModel Georeferenced(IfcSchema schema = IfcSchema.Ifc4, IfcLengthUnit? mapUnit = null)
    {
        var model = IfcModel.Create("Geo", schema);
        model.AddExtrudedRectangle("Wall", 300, 4000, 2700, ifcType: "IFCWALL");
        model.MapConversion = new IfcMapConversion
        {
            TargetCrs = new IfcProjectedCrs
            {
                Name = "EPSG:32634",
                Description = "UTM 34N",
                GeodeticDatum = "WGS84",
                VerticalDatum = "EVRF2007",
                MapProjection = "UTM",
                MapZone = "34N",
                MapUnit = mapUnit,
            },
            Eastings = 458000.125,
            Northings = 4960000.5,
            OrthogonalHeight = 117.25,
            XAxisAbscissa = 0.99,
            XAxisOrdinate = 0.01,
            Scale = 0.9996,
        };
        return model;
    }

    private static void AssertSame(IfcMapConversion expected, IfcMapConversion? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Eastings, actual.Eastings);
        Assert.Equal(expected.Northings, actual.Northings);
        Assert.Equal(expected.OrthogonalHeight, actual.OrthogonalHeight);
        Assert.Equal(expected.XAxisAbscissa, actual.XAxisAbscissa);
        Assert.Equal(expected.XAxisOrdinate, actual.XAxisOrdinate);
        Assert.Equal(expected.Scale, actual.Scale);
        var crs = actual.TargetCrs;
        Assert.Equal(expected.TargetCrs.Name, crs.Name);
        Assert.Equal(expected.TargetCrs.Description, crs.Description);
        Assert.Equal(expected.TargetCrs.GeodeticDatum, crs.GeodeticDatum);
        Assert.Equal(expected.TargetCrs.VerticalDatum, crs.VerticalDatum);
        Assert.Equal(expected.TargetCrs.MapProjection, crs.MapProjection);
        Assert.Equal(expected.TargetCrs.MapZone, crs.MapZone);
        Assert.Equal(expected.TargetCrs.MapUnit, crs.MapUnit);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(IfcLengthUnit.Metre)]
    [InlineData(IfcLengthUnit.Foot)]
    public void Save_WritesTheMapConversionOfTheModelContext(IfcLengthUnit? mapUnit)
    {
        var model = Georeferenced(mapUnit: mapUnit);
        string step = model.ToStepString();
        var file = Read(step);
        var conversion = Assert.Single(file.OfType("IFCMAPCONVERSION"));
        var context = file.Find(conversion.GetRef(0))!;
        Assert.Equal("IFCGEOMETRICREPRESENTATIONCONTEXT", context.Type);
        Assert.Equal("Model", context.GetString(1));
        var crs = file.Find(conversion.GetRef(1))!;
        Assert.Equal("IFCPROJECTEDCRS", crs.Type);
        Assert.Equal(7, crs.Arguments.Count);
        Assert.Equal(8, conversion.Arguments.Count);
        Assert.Equal(mapUnit is null, crs.IsNullParameter(6));

        var reopened = Open(step);
        AssertSame(model.MapConversion!, reopened.MapConversion);
        AssertSame(model.MapConversion!, Open(reopened.ToStepString()).MapConversion);
    }

    [Fact]
    public void Save_DoesNotWriteAMapConversionToIfc2x3()
    {
        var model = Open(Georeferenced().ToStepString());
        model.Schema = IfcSchema.Ifc2x3;
        string step = model.ToStepString();
        Assert.DoesNotContain("IFCMAPCONVERSION", step, StringComparison.Ordinal);
        Assert.DoesNotContain("IFCPROJECTEDCRS", step, StringComparison.Ordinal);
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("IfcMapConversion", StringComparison.Ordinal));
        var unmapped = IfcModel.Create("Unmapped", IfcSchema.Ifc2x3);
        unmapped.ToStepString();
        Assert.DoesNotContain(unmapped.SaveWarnings, warning => warning.Contains("IfcMapConversion", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(double.NaN, 0.99, 0.01, 1.0, "offsets")]
    [InlineData(458000.0, 0.0, 0.0, 1.0, "direction")]
    [InlineData(458000.0, 0.99, 0.01, 0.0, "scale")]
    [InlineData(458000.0, double.PositiveInfinity, 0.01, 1.0, "direction")]
    public void Save_WarnsAboutAMapConversionThatCannotBeWritten(double eastings, double abscissa,
        double ordinate, double scale, string reason)
    {
        var model = Georeferenced();
        model.MapConversion!.Eastings = eastings;
        model.MapConversion.XAxisAbscissa = abscissa;
        model.MapConversion.XAxisOrdinate = ordinate;
        model.MapConversion.Scale = scale;
        Assert.DoesNotContain("IFCMAPCONVERSION", model.ToStepString(), StringComparison.Ordinal);
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("IfcMapConversion", StringComparison.Ordinal)
            && warning.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    public void ToMapCoordinates_ShrinksBeforeAnOverflowingRotationSum()
    {
        var map = Georeferenced().MapConversion!;
        map.Offsets = IfcVector3.Zero;
        map.XAxisAbscissa = map.XAxisOrdinate = 1;
        map.Scale = 0.5;
        var point = map.ToMapCoordinates(new IfcVector3(1.5e308, -1.5e308, 0));
        Assert.True(double.IsFinite(point.X), $"Expected a finite easting, got {point.X}.");
        Assert.Equal(1 / Math.Sqrt(2), point.X / 1.5e308, 15);
        Assert.Equal(0, point.Y);
    }

    [Fact]
    public void ToMapCoordinates_CombinesScaleAndOffsetBeforeAnOverflow()
    {
        var map = Georeferenced().MapConversion!;
        map.Offsets = new IfcVector3(-1e308, 1e308, -1e308);
        map.XAxisAbscissa = map.XAxisOrdinate = null;
        map.Scale = 2;
        Assert.Equal(new IfcVector3(1e308, -1e308, 1e308),
            map.ToMapCoordinates(new IfcVector3(1e308, -1e308, 1e308)));
        Assert.Equal(IfcVector3.Zero, map.ToMapCoordinates(new IfcVector3(5e307, -5e307, 5e307)));
        Assert.Equal(double.PositiveInfinity, map.ToMapCoordinates(new IfcVector3(double.MaxValue, 0, 0)).X);
    }

    [Theory]
    [InlineData(-7.5e307)]
    [InlineData(-1e308)]
    public void ToMapCoordinates_ScalesBeforeSubtractingAnOverflowingSourceOrigin(double wcsX)
    {
        var model = Georeferenced();
        model.MapConversion!.XAxisAbscissa = model.MapConversion.XAxisOrdinate = null;
        model.MapConversion.Scale = 0.5;
        string step = WithWorldFrame(model.ToStepString(), "Tilted")
            .Replace("(100.,30.,5.)", $"({StepWriter.RealRoundTrip(wcsX)},0.,0.)", StringComparison.Ordinal);
        var map = Open(step).MapConversion!;
        Assert.Equal(new IfcVector3(wcsX * 2, 0, 0), map.SourceFrame?.Origin);
        foreach (double x in new[] { 1e307, 1.5e308 })
        {
            var point = map.ToMapCoordinates(new IfcVector3(x, 0, 0));
            Assert.Equal((x * 0.5 - wcsX) / 1e308, point.X / 1e308, 15);
            Assert.Equal(map.Northings, point.Y);
            Assert.Equal(map.OrthogonalHeight, point.Z);
        }
    }

    [Fact]
    public void OpenAndSave_NormalizeOmittedDimensionsOnAnExplicitSiMapUnit()
    {
        var model = LocalModel();
        model.MapConversion!.TargetCrs.MapUnit = IfcLengthUnit.Metre;
        string step = model.ToStepString();
        var file = Read(step);
        var crs = Assert.Single(file.OfType("IFCPROJECTEDCRS"));
        var unit = file.Find(crs.GetRef(6))!;
        Assert.True(unit.GetToken(0).SequenceEqual("*"));
        var args = unit.Arguments.ToArray();
        args[0] = "$";
        var imported = Open(ReplaceEntity(step, unit, args));
        for (int i = 0; i < 2; i++)
        {
            AssertSame(model.MapConversion, imported.MapConversion);
            Assert.DoesNotContain(imported.GeometryImportWarnings, warning => warning.Contains("IfcMapConversion", StringComparison.Ordinal));
            string saved = imported.ToStepString();
            var written = Read(saved);
            var operation = Assert.Single(written.OfType("IFCMAPCONVERSION"));
            var target = written.Find(operation.GetRef(1))!;
            var mapUnit = written.Find(target.GetRef(6))!;
            Assert.Equal("IFCSIUNIT", mapUnit.Type);
            Assert.Equal("*,.LENGTHUNIT.,$,.METRE.", mapUnit.RawArgs);
            var point = Bounds(imported).Max;
            AssertPoint(MapPoint(step, point), MapPoint(saved, point));
            imported = Open(saved);
        }
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, 0.9996)]
    [InlineData(true, 0.001)]
    [InlineData(true, 0.9996)]
    public void OpenAndSave_KeepAnOmittedMapUnitWithoutAProjectLengthUnit(bool hasAssignment, double? scale)
    {
        var model = LocalModel();
        var map = model.MapConversion!;
        map.Offsets = new IfcVector3(458000, 4960000, 117);
        (map.XAxisAbscissa, map.XAxisOrdinate, map.Scale) = (0.8, 0.6, scale);
        string step = model.ToStepString();
        var file = Read(step);
        var project = Assert.Single(file.OfType("IFCPROJECT"));
        var assignment = file.Find(project.GetRef(8))!;
        if (hasAssignment)
        {
            step = Append(ReplaceEntity(step, assignment, ["(#9001)"]), "#9001=IFCSIUNIT(*,.TIMEUNIT.,$,.SECOND.);");
        }
        else
        {
            var args = project.Arguments.ToArray();
            args[8] = "$";
            step = ReplaceEntity(step, project, args)
                .Replace($"#{assignment.Id}={assignment.Type}({assignment.RawArgs});", "", StringComparison.Ordinal);
        }
        var imported = Open(step);
        var point = new IfcVector3(10, 5, 2);
        var expected = map.Offsets + (scale ?? 1) * new IfcVector3(5, 10, 2);
        for (int i = 0; i < 2; i++)
        {
            AssertSame(map, imported.MapConversion);
            AssertPoint(expected, imported.MapConversion!.ToMapCoordinates(point));
            AssertPoint(Bounds(model).Max, Bounds(imported).Max);
            string saved = imported.ToStepString();
            var written = Read(saved);
            var operation = Assert.Single(written.OfType("IFCMAPCONVERSION"));
            Assert.True(written.Find(operation.GetRef(1))!.IsNullParameter(6));
            Assert.Equal(scale, operation.GetReal(7));
            AssertPoint(expected, MapPoint(saved, point));
            imported = Open(saved);
        }
    }

    [Fact]
    public void Open_WarnsWhenTheBoundMapUnitHasNoConversionToMetres()
    {
        var model = Georeferenced(mapUnit: IfcLengthUnit.Metre);
        string step = model.ToStepString();
        Assert.Empty(Open(step).GeometryImportWarnings);
        var crs = Read(step).OfType("IFCPROJECTEDCRS").Single();
        var args = crs.Arguments.ToArray();
        args[6] = "#9002";
        step = Append(ReplaceEntity(step, crs, args), "#9001=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);\n"
            + "#9002=IFCCONTEXTDEPENDENTUNIT(#9001,.LENGTHUNIT.,'Local length');");
        var imported = Open(step);
        Assert.Null(imported.MapConversion);
        Assert.Contains(imported.GeometryImportWarnings, warning => warning.Contains("IfcMapConversion", StringComparison.Ordinal)
            && warning.Contains("map unit", StringComparison.Ordinal));
        Assert.Empty(Read(imported.ToStepString()).OfType("IFCMAPCONVERSION"));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.0000000009)]
    [InlineData(0.3048006096012192)]
    public void OpenAndSave_RetainConversionBasedMapUnitAndCoordinates(double factor)
    {
        var model = Georeferenced(mapUnit: IfcLengthUnit.Metre);
        model.LengthUnit = IfcLengthUnit.Metre;
        model.MapConversion!.Scale = null;
        bool surveyFoot = factor < 1;
        if (surveyFoot)
        {
            model.MapConversion.TargetCrs.Name = "EPSG:2263";
            model.MapConversion.Eastings = 987000;
            model.MapConversion.Northings = 190000;
            model.MapConversion.Scale = 1 / factor;
        }
        string step = model.ToStepString();
        var file = Read(step);
        int metre = file.OfType("IFCPROJECTEDCRS").Single().GetRef(6)!.Value;
        var crs = file.OfType("IFCPROJECTEDCRS").Single();
        var args = crs.Arguments.ToArray();
        args[6] = "#9003";
        string name = surveyFoot ? "US survey foot" : "Survey metre";
        step = Append(ReplaceEntity(step, crs, args), "#9001=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);\n"
            + $"#9002=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE({StepWriter.RealRoundTrip(factor)}),#{metre});\n"
            + $"#9003=IFCCONVERSIONBASEDUNIT(#9001,.LENGTHUNIT.,'{name}',#9002);");
        var expectedOrigin = MapPoint(step, IfcVector3.Zero);
        var expectedCorner = MapPoint(step, Bounds(Open(step)).Max);
        var imported = Open(step);
        for (int i = 0; i < 2; i++)
        {
            string saved = imported.ToStepString();
            var written = Read(saved);
            var target = Assert.Single(written.OfType("IFCPROJECTEDCRS"));
            Assert.Equal(model.MapConversion.TargetCrs.Name, target.GetString(0));
            var unit = written.Find(target.GetRef(6))!;
            Assert.Equal("IFCCONVERSIONBASEDUNIT", unit.Type);
            Assert.Equal(name, unit.GetString(2));
            var measure = written.Find(unit.GetRef(3))!;
            Assert.Equal($"IFCLENGTHMEASURE({StepWriter.RealRoundTrip(factor)})", measure.GetRaw(0));
            Assert.Equal(".METRE.", written.Find(measure.GetRef(1))!.GetRaw(3));
            imported = Open(saved);
            Assert.Equal(model.MapConversion.Scale, imported.MapConversion!.Scale);
            Assert.Equal(factor, imported.MapConversion.TargetCrs.MetresPerMapUnit);
            AssertPoint(expectedOrigin, MapPoint(saved, IfcVector3.Zero));
            AssertPoint(expectedCorner, MapPoint(saved, Bounds(imported).Max));
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Open_LeavesTargetCoordinatesInTheirOriginalUnit(bool centimetreMapUnit, bool centimetreProject)
    {
        var model = Georeferenced(mapUnit: centimetreMapUnit ? IfcLengthUnit.Metre : null);
        model.LengthUnit = IfcLengthUnit.Metre;
        string step = model.ToStepString();
        var file = Read(step);
        if (centimetreMapUnit)
        {
            var unit = file.Find(file.OfType("IFCPROJECTEDCRS").Single().GetRef(6))!;
            step = step.Replace($"#{unit.Id}=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);", $"#{unit.Id}=IFCSIUNIT(*,.LENGTHUNIT.,.CENTI.,.METRE.);", StringComparison.Ordinal);
        }
        if (centimetreProject)
            step = step.Replace("IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.)", "IFCSIUNIT(*,.LENGTHUNIT.,.CENTI.,.METRE.)", StringComparison.Ordinal);
        Assert.Equal(centimetreMapUnit || centimetreProject, step.Contains(".CENTI.", StringComparison.Ordinal));

        var conversion = Open(step).MapConversion;
        Assert.NotNull(conversion);
        Assert.Equal(458000.125, conversion.Eastings, 9);
        Assert.Null(conversion.TargetCrs.MapUnit);
    }

    [Fact]
    public void Open_PrefersTheConversionOfThe3dModelContext()
    {
        string step = Georeferenced().ToStepString();
        var file = Read(step);
        var crs = file.OfType("IFCPROJECTEDCRS").Single();
        // A plan context with its own conversion, listed first in the file
        // The writer ends lines with Environment.NewLine
        int data = step.IndexOf("DATA;", StringComparison.Ordinal) + "DATA;".Length;
        step = step.Insert(data, $"\n#9001=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Plan',2,1.E-05,$,$);\n#9002=IFCMAPCONVERSION(#9001,#{crs.Id},1.,2.,3.,$,$,$);");
        Assert.Contains("#9002=IFCMAPCONVERSION", step, StringComparison.Ordinal);
        Assert.Equal(458000.125, Open(step).MapConversion!.Eastings);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void OpenAndSave_PreserveMapPositionWhenProjectUnitChanges(bool centimetreProject, bool explicitScale)
    {
        var model = Georeferenced(mapUnit: IfcLengthUnit.Metre);
        model.LengthUnit = IfcLengthUnit.Metre;
        var map = model.MapConversion!;
        map.Eastings = centimetreProject ? 458000 : 45800000;
        map.XAxisAbscissa = map.XAxisOrdinate = null;
        map.Scale = explicitScale ? (centimetreProject ? 0.01 : 100) : null;
        string step = model.ToStepString();
        var file = Read(step);
        var assignment = file.Find(file.OfType("IFCPROJECT").Single().GetRef(8))!;
        int unit = centimetreProject ? assignment.GetRefList(0).Select(id => file.Find(id)!)
                .Single(u => u.GetRaw(1) == ".LENGTHUNIT.").Id
            : file.OfType("IFCPROJECTEDCRS").Single().GetRef(6)!.Value;
        step = step.Replace($"#{unit}=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);",
            $"#{unit}=IFCSIUNIT(*,.LENGTHUNIT.,.CENTI.,.METRE.);", StringComparison.Ordinal);
        Assert.Contains(".CENTI.", step, StringComparison.Ordinal);
        var imported = Open(step);
        var point = Bounds(imported).Max;
        Assert.True(point.X > 0);
        double sourceEasting = map.Eastings + point.X / (centimetreProject ? 0.01 : 1) * (map.Scale ?? 1);

        string saved = imported.ToStepString();
        var reopened = Open(saved);
        Assert.Equal(IfcLengthUnit.Metre, reopened.LengthUnit);
        AssertPoint(point, Bounds(reopened).Max);
        Assert.Equal(sourceEasting, MapPoint(saved, Bounds(reopened).Max).X, 8);
        Assert.Equal(centimetreProject && explicitScale ? 1.0 : 100.0, reopened.MapConversion!.Scale);
        if (!centimetreProject)
        {
            var written = Read(saved);
            Assert.Equal(".CENTI.", written.Find(written.OfType("IFCPROJECTEDCRS").Single().GetRef(6))!.GetRaw(2));
        }
    }

    [Theory]
    [InlineData("Identity")]
    [InlineData("Translated")]
    [InlineData("Rotated")]
    [InlineData("Oblique")]
    [InlineData("Tilted")]
    public void OpenAndSave_PreserveWorldAndMapPosition(string placement)
    {
        var model = Georeferenced(mapUnit: IfcLengthUnit.Metre);
        model.LengthUnit = IfcLengthUnit.Metre;
        string step = WithWorldFrame(model.ToStepString(), placement);
        var source = Open(step);
        var world = Centre(source);
        var expectedMap = MapPoint(step, world);
        var corner = Bounds(source).Max;
        var mappedCorner = MapPoint(step, corner);
        if (placement == "Tilted")
        {
            var frame = source.MapConversion!.SourceFrame;
            Assert.NotNull(frame);
            Assert.Equal(new IfcVector3(200, 35, -25), frame.Value.Origin);
            Assert.Equal(-IfcVector3.UnitZ, frame.Value.ZAxis);
        }
        else
        {
            Assert.Null(source.MapConversion!.SourceFrame);
            AssertPoint(mappedCorner, ApplyPublicMapValues(source.MapConversion!, corner));
        }
        AssertPoint(mappedCorner, source.MapConversion!.ToMapCoordinates(corner));
        string[] spatialTypes = ["IFCSITE", "IFCBUILDING", "IFCBUILDINGSTOREY"];
        var datums = spatialTypes.Select(type => SpatialDatum(step, type)).ToArray();
        if (placement != "Identity")
            Assert.Throws<InvalidOperationException>(() => IfcPatch.Merge([source, model]));
        var extracted = IfcPatch.Extract(source, _ => true).ToStepString();
        AssertPoint(expectedMap, MapPoint(extracted, Centre(Open(extracted))));
        for (int i = 0; i < 2; i++)
        {
            string saved = source.ToStepString();
            Assert.Equal(Read(step).OfType("IFCMAPCONVERSION").Single().Arguments.Skip(2),
                Read(saved).OfType("IFCMAPCONVERSION").Single().Arguments.Skip(2));
            source = Open(saved);
            AssertPoint(world, Centre(source));
            AssertPoint(expectedMap, MapPoint(saved, Centre(source)));
            AssertPoint(corner, Bounds(source).Max);
            AssertPoint(mappedCorner, MapPoint(saved, Bounds(source).Max));
            AssertPoint(mappedCorner, source.MapConversion!.ToMapCoordinates(Bounds(source).Max));
            for (int j = 0; j < spatialTypes.Length; j++)
                AssertPoint(datums[j], SpatialDatum(saved, spatialTypes[j]));
        }
    }

    [Theory]
    [InlineData("IFCSITE")]
    [InlineData("IFCBUILDING")]
    [InlineData("IFCBUILDINGSTOREY")]
    public void Save_CompensatesTheMappedHostAtItsActualSpatialParent(string containerType)
    {
        var model = LocalModel();
        var host = Assert.Single(model.AllElements);
        var filling = model.AddExtrudedRectangle("Filling", 100, 200, 100, ifcType: "IFCBUILDINGELEMENTPROXY");
        filling.Solid!.Position = new(0, 0, 600);
        model.Storeys[0].Elements.Remove(filling);
        model.Storeys[0].Elements.Insert(0, filling);
        model.AddOpening(host, "Void", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(500, 400), 1000)
        { Position = new(0, 0, 500) }, filling: filling);
        string local = MakeWallPlacementAbsolute(WithSpatialPlacements(model.ToStepString()));
        var input = Read(local);
        var containment = Assert.Single(input.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        if (containerType != "IFCBUILDINGSTOREY")
        {
            var wallId = Assert.Single(input.OfType("IFCWALL")).Id;
            var containerId = Assert.Single(input.OfType(containerType)).Id;
            var args = containment.Arguments.ToArray();
            args[4] = StepWriter.List(containment.GetRefList(4).Where(id => id != wallId).Select(StepWriter.Ref));
            local = ReplaceEntity(local, containment, args);
            local = Append(local, $"#9060=IFCRELCONTAINEDINSPATIALSTRUCTURE({StepWriter.Str(IfcGuid.NewGuid())},{args[1]},$,$,(#{wallId}),#{containerId});");
        }

        string source = WithWorldFrame(local, "Sloped");
        var operationFile = Read(source);
        var localElements = Open(local).AllElements.ToDictionary(element => element.Name);
        string saved = Open(source).ToStepString();
        for (int save = 0; save < 2; save++)
        {
            var file = Read(saved);
            var wall = Assert.Single(file.OfType("IFCWALL"));
            var container = Assert.Single(file.OfType(containerType));
            var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(wall.Id));
            Assert.Equal(container.Id, rel.GetRef(5));
            Assert.Equal(container.GetRef(5), file.Find(wall.GetRef(5))!.GetRef(0));
            var voidRel = Assert.Single(file.OfType("IFCRELVOIDSELEMENT"));
            var opening = file.Find(voidRel.GetRef(5))!;
            var fillRel = Assert.Single(file.OfType("IFCRELFILLSELEMENT"));
            var door = file.Find(fillRel.GetRef(5))!;
            Assert.Equal(wall.Id, voidRel.GetRef(4));
            Assert.Equal(opening.Id, fillRel.GetRef(4));
            Assert.Equal(wall.GetRef(5), file.Find(opening.GetRef(5))!.GetRef(0));
            Assert.Equal(opening.GetRef(5), file.Find(door.GetRef(5))!.GetRef(0));

            var reopened = Open(saved);
            Assert.Equal(2, reopened.AllElements.Count());
            foreach (var element in reopened.AllElements)
            {
                var expected = localElements[element.Name].GetEffectiveMesh()!.Vertices.Select(v => MapPlacementPoint(operationFile, v)).ToArray();
                var actual = element.GetEffectiveMesh()!.Vertices.Select(v => MapPoint(saved, v)).ToArray();
                Assert.Equal(expected.Length, actual.Length);
                foreach (var vertex in expected)
                    AssertPoint(vertex, actual.MinBy(v => (v - vertex).Length));
            }
            saved = reopened.ToStepString();
        }
    }

    [Theory]
    [InlineData("Identity")]
    [InlineData("Sloped")]
    [InlineData("Oblique")]
    public void Save_PreservesProjectedWallAndSpatialDatumsAfterAssigningAnImportedConversion(string placement)
    {
        string localStep = WithSpatialPlacements(LocalModel().ToStepString());
        string step = WithWorldFrame(localStep, placement);
        var file = Read(step);
        var operation = Assert.Single(file.OfType("IFCMAPCONVERSION"));
        var crs = file.Find(operation.GetRef(1))!;
        var spatialTypes = new[] { "IFCSITE", "IFCBUILDING", "IFCBUILDINGSTOREY" };
        var datums = spatialTypes.Select(type => SpatialDatum(step, type)).ToArray();
        var projected = WallVertices(Open(localStep)).Select(v => MapPlacementPoint(file, v)).ToArray();
        var source = Open(step);
        var target = Open(step.Replace($"#{operation.Id}={operation.Type}({operation.RawArgs});", "", StringComparison.Ordinal)
            .Replace($"#{crs.Id}={crs.Type}({crs.RawArgs});", "", StringComparison.Ordinal));
        Assert.Null(target.MapConversion);
        target.MapConversion = source.MapConversion;

        var vertices = WallVertices(source);
        Assert.Equal(vertices.Count, projected.Length);
        Assert.Equal(vertices, WallVertices(target));
        for (int i = 0; i < vertices.Count; i++)
            AssertPoint(projected[i], target.MapConversion!.ToMapCoordinates(vertices[i]));

        foreach (var model in new[] { source, target })
        {
            string saved = model.ToStepString();
            for (int save = 0; save < 2; save++)
            {
                var reopened = Open(saved);
                var actual = WallVertices(reopened);
                Assert.Equal(vertices.Count, actual.Count);
                for (int i = 0; i < vertices.Count; i++)
                {
                    var vertex = actual.MinBy(v => (v - vertices[i]).Length);
                    AssertPoint(vertices[i], vertex);
                    AssertPoint(projected[i], MapPoint(saved, vertex));
                    AssertPoint(projected[i], reopened.MapConversion!.ToMapCoordinates(vertex));
                }
                for (int i = 0; i < spatialTypes.Length; i++)
                    AssertPoint(datums[i], SpatialDatum(saved, spatialTypes[i]));
                saved = reopened.ToStepString();
            }
        }
    }

    [Theory]
    [InlineData("Translated")]
    [InlineData("Oblique")]
    [InlineData("Tilted")]
    public void Save_PreservesNonIdentitySpatialPlacementsAndBakedBodies(string placement)
    {
        var model = Georeferenced();
        model.LengthUnit = IfcLengthUnit.Metre;
        string step = WithSpatialPlacements(WithWorldFrame(model.ToStepString(), placement));
        var imported = Open(step);
        var corner = Bounds(imported).Max;
        foreach (var copy in new[] { imported, IfcPatch.Extract(imported, _ => true), IfcPatch.Merge([imported, imported]) })
        {
            string saved = copy.ToStepString();
            for (int i = 0; i < 2; i++)
            {
                foreach (string type in new[] { "IFCSITE", "IFCBUILDING", "IFCBUILDINGSTOREY" })
                    AssertPoint(SpatialDatum(step, type), SpatialDatum(saved, type));
                var reopened = Open(saved);
                foreach (var element in reopened.AllElements)
                {
                    var actual = element.GetEffectiveMesh()!.BoundingBox.Max;
                    AssertPoint(corner, actual);
                    AssertPoint(MapPoint(step, corner), MapPoint(saved, actual));
                }
                saved = reopened.ToStepString();
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_OnlyRequiresAnInvertibleContextPlacementWhenWritingProducts(bool hasProduct)
    {
        var model = Georeferenced();
        model.BuildingName = "NaN and Infinity are labels here";
        model.LengthUnit = IfcLengthUnit.Metre;
        if (!hasProduct) Assert.Single(model.Storeys).Elements.Clear();
        string step = WithWorldFrame(model.ToStepString(), "Tilted")
            .Replace("(100.,30.,5.)", "(1.3E308,1.3E308,0.)", StringComparison.Ordinal)
            .Replace("#9003=IFCDIRECTION((0.,1.,0.));", "#9003=IFCDIRECTION((1.,1.,0.));", StringComparison.Ordinal)
            .Replace("#9004=IFCDIRECTION((1.,0.,0.));", "#9004=IFCDIRECTION((1.,-1.,0.));", StringComparison.Ordinal);
        var imported = Open(step);
        if (hasProduct)
        {
            using var destination = new StringWriter();
            destination.Write("unchanged");
            var error = Assert.Throws<InvalidDataException>(() => imported.Save(destination));
            Assert.Contains("placement", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("unchanged", destination.ToString());
        }
        else
        {
            string saved = imported.ToStepString();
            var file = Read(saved);
            foreach (string type in new[] { "IFCCARTESIANPOINT", "IFCDIRECTION" })
            {
                var vectors = file.OfType(type).ToArray();
                Assert.NotEmpty(vectors);
                foreach (var vector in vectors)
                    Assert.All(StepEntity.ParseArguments(vector.Arguments[0][1..^1]), component =>
                        Assert.True(double.IsFinite(double.Parse(component, System.Globalization.CultureInfo.InvariantCulture)),
                            $"{type} #{vector.Id} has a non-finite component: {component}"));
            }
            Assert.Equal(model.BuildingName, Assert.Single(file.OfType("IFCBUILDING")).GetString(2));
            var original = imported.MapConversion!.SourceFrame!.Value;
            var actual = Open(saved).MapConversion!.SourceFrame!.Value;
            Assert.Equal(original.Origin, actual.Origin);
            AssertPoint(original.XAxis, actual.XAxis);
            AssertPoint(original.YAxis, actual.YAxis);
            AssertPoint(original.ZAxis, actual.ZAxis);
        }
    }

    [Theory]
    [InlineData(25, false)]
    [InlineData(1e15, true)]
    public void Save_ChecksCancellationOfRotatedSitePlacement(double siteOffset, bool refuses)
    {
        var model = Georeferenced();
        model.LengthUnit = IfcLengthUnit.Metre;
        IfcModel.AddDistributionPort(Assert.Single(model.AllElements), "Placed port", position: IfcVector3.Zero);
        string step = MakeWallPlacementAbsolute(WithLocalDatum(model.ToStepString(), "IFCSITE", siteOffset, siteOffset, yaw: true));
        var imported = Open(step);
        Assert.Equal(IfcVector3.Zero, Assert.Single(imported.AllPorts).Position);
        if (refuses)
        {
            using var destination = new StringWriter();
            destination.Write("unchanged");
            var error = Assert.Throws<InvalidDataException>(() => imported.Save(destination));
            Assert.Contains("placement", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("unchanged", destination.ToString());
        }
        else
        {
            string saved = imported.ToStepString();
            AssertPoint(Bounds(imported).Max, Bounds(Open(saved)).Max);
            AssertPoint(SpatialDatum(step, "IFCDISTRIBUTIONPORT"), SpatialDatum(saved, "IFCDISTRIBUTIONPORT"));
        }
    }

    [Theory]
    [InlineData("Translated")]
    [InlineData("Rotated")]
    [InlineData("Tilted")]
    public void Save_UsesModelCoordinatesForAReplacementMapConversion(string placement)
    {
        var model = Georeferenced(mapUnit: IfcLengthUnit.Metre);
        model.LengthUnit = IfcLengthUnit.Metre;
        string step = WithSpatialPlacements(WithWorldFrame(model.ToStepString(), placement));
        var imported = Open(step);
        var corner = Bounds(imported).Max;
        imported.MapConversion = new IfcMapConversion
        {
            TargetCrs = new IfcProjectedCrs { Name = "EPSG:32634" },
            Eastings = 500000,
            Northings = 5000000,
        };
        var expected = corner + new IfcVector3(500000, 5000000, 0);
        for (int i = 0; i < 2; i++)
        {
            string saved = imported.ToStepString();
            imported = Open(saved);
            AssertPoint(corner, Bounds(imported).Max);
            AssertPoint(expected, MapPoint(saved, Bounds(imported).Max));
            AssertPoint(expected, ApplyPublicMapValues(imported.MapConversion!, corner));
            var originalFile = Read(step);
            var originalContext = ReadFrame(originalFile, originalFile.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT").Single().GetRef(4));
            foreach (string type in new[] { "IFCSITE", "IFCBUILDING", "IFCBUILDINGSTOREY" })
                AssertPoint(new IfcVector3(500000, 5000000, 0) + originalContext.Apply(PlacementOrigin(originalFile, type)),
                    SpatialDatum(saved, type));
        }
    }

    [Fact]
    public void Open_KeepsTheSourceFrameWhenRebasingWouldEraseTheMapDatum()
    {
        var model = Georeferenced();
        model.LengthUnit = IfcLengthUnit.Metre;
        var map = model.MapConversion!;
        map.Eastings = 0.00001;
        map.XAxisAbscissa = map.XAxisOrdinate = map.Scale = null;
        string step = WithWorldFrame(model.ToStepString(), "Translated")
            .Replace("(100.,30.,5.)", "(1000000000000.,30.,5.)", StringComparison.Ordinal);
        var imported = Open(step);
        var datum = new IfcVector3(2000000000000, 60, 10);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(datum, imported.MapConversion!.SourceFrame?.Origin);
            var saved = imported.ToStepString();
            Assert.Equal(map.Eastings, MapPoint(saved, datum).X);
            Assert.Equal(map.Eastings, imported.MapConversion.ToMapCoordinates(datum).X);
            imported = Open(saved);
        }
    }

    [Theory]
    [InlineData("Identity")]
    [InlineData("Translated")]
    [InlineData("Rotated")]
    [InlineData("Oblique")]
    [InlineData("Tilted")]
    [InlineData("Sloped")]
    public void ResetCoordinates_KeepsTheProjectedWallCorner(string placement)
    {
        var model = Georeferenced(mapUnit: IfcLengthUnit.Metre);
        model.LengthUnit = IfcLengthUnit.Metre;
        var wall = Assert.Single(model.AllElements);
        wall.Solid!.Position = new(20000, 13000, 1500);
        IfcModel.AddDistributionPort(wall, "Placed port", position: wall.Solid.Position);
        IfcModel.AddDistributionPort(wall, "Unplaced port").HasPlacement = false;
        string localStep = WithSpatialPlacements(model.ToStepString());
        // With identity WCS the read mesh is in placement coordinates. Changing only the WCS
        // leaves those STEP coordinates unchanged, including the spatial parent chain.
        var placementCorner = WallVertices(Open(localStep))[0];
        string step = WithWorldFrame(localStep, placement);
        var imported = Open(step);
        var corner = WallVertices(imported)[0];
        var projected = MapPlacementPoint(Read(step), placementCorner);
        AssertPoint(projected, imported.MapConversion!.ToMapCoordinates(corner));
        var portBefore = imported.AllPorts.Single(port => port.Name == "Placed port").Position;
        string[] anchorTypes = ["IFCDISTRIBUTIONPORT", "IFCSITE", "IFCBUILDING", "IFCBUILDINGSTOREY"];
        var projectedAnchors = anchorTypes.ToDictionary(type => type, type => SpatialDatum(step, type));
        double oldHeight = imported.MapConversion!.OrthogonalHeight;

        Assert.True(imported.ResetCoordinates(out var offset));
        var shifted = corner + offset;
        Assert.Equal(0, Centre(imported).X, 8);
        Assert.Equal(0, Centre(imported).Y, 8);
        Assert.Equal(corner.Z, shifted.Z);
        if (placement == "Sloped") Assert.NotEqual(oldHeight, imported.MapConversion!.OrthogonalHeight);
        AssertPoint(projected, imported.MapConversion!.ToMapCoordinates(shifted));
        Assert.False(imported.ResetCoordinates(out _));

        for (int i = 0; i < 2; i++)
        {
            string saved = imported.ToStepString();
            imported = Open(saved);
            var vertex = WallVertices(imported).MinBy(v => (v - shifted).Length);
            AssertPoint(shifted, vertex);
            AssertPoint(projected, MapPoint(saved, vertex));
            foreach (var (type, expected) in projectedAnchors)
            {
                var actual = SpatialDatum(saved, type);
                Assert.True((actual - expected).Length <= 1e-8, $"{type}: expected {expected}, got {actual}");
            }
            AssertPoint(portBefore + offset, imported.AllPorts.Single(port => port.Name == "Placed port").Position);
            Assert.False(imported.AllPorts.Single(port => port.Name == "Unplaced port").HasPlacement);
        }
    }

    [Theory]
    [InlineData("Identity", false)]
    [InlineData("Identity", true)]
    [InlineData("Oblique", false)]
    public void ResetCoordinates_ShiftsImportedSpatialDatumsBeforeAMapIsAssigned(string placement, bool reopenBeforeAssigning)
    {
        var model = LocalModel();
        var map = model.MapConversion!;
        model.MapConversion = null;
        string step = WithWorldFrame(WithLocalDatum(model.ToStepString(), "IFCSITE", 20000), placement);
        var file = Read(step);
        var context = ReadFrame(file, file.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT").Single().GetRef(4));
        string[] datums = ["IFCSITE", "IFCBUILDING", "IFCBUILDINGSTOREY"];
        var imported = Open(step);
        Assert.Null(imported.MapConversion);
        var corner = Bounds(imported).Max;
        Assert.True(imported.ResetCoordinates(out var shift));
        AssertPoint(corner + shift, Bounds(imported).Max);
        if (reopenBeforeAssigning) imported = Open(imported.ToStepString());
        imported.MapConversion = map;

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = imported.ToStepString();
            imported = Open(saved);
            AssertPoint(corner + shift, Bounds(imported).Max);
            AssertPoint(ApplyPublicMapValues(map, corner + shift), MapPoint(saved, Bounds(imported).Max));
            foreach (string datum in datums)
            {
                var expected = ApplyPublicMapValues(map, context.Apply(PlacementOrigin(file, datum)) + shift);
                AssertPoint(expected, SpatialDatum(saved, datum));
            }
        }
    }

    [Fact]
    public void OffsetCoordinates_MovesTheWallOnTheMap()
    {
        var model = Georeferenced();
        model.LengthUnit = IfcLengthUnit.Metre;
        string step = WithWorldFrame(model.ToStepString(), "Rotated");
        var imported = Open(step);
        var corner = WallVertices(imported)[0];
        var shifted = corner + new IfcVector3(23, -41, 7);
        var projected = MapPoint(step, shifted);
        Assert.NotEqual(MapPoint(step, corner), projected);
        var offsets = imported.MapConversion!.Offsets;
        imported.OffsetCoordinates(shifted - corner);
        Assert.Equal(offsets, imported.MapConversion.Offsets);
        string saved = imported.ToStepString();
        var vertex = WallVertices(Open(saved)).MinBy(v => (v - shifted).Length);
        AssertPoint(shifted, vertex);
        AssertPoint(projected, MapPoint(saved, vertex));
    }

    [Fact]
    public void ResetCoordinates_DoesNotMoveTheMapOfAnotherModelSharingTheConversion()
    {
        var model = Georeferenced(mapUnit: IfcLengthUnit.Metre);
        model.LengthUnit = IfcLengthUnit.Metre;
        Assert.Single(model.AllElements).Solid!.Position = new(20000, 0, 0);
        string step = model.ToStepString();
        var source = Open(step);
        var destination = Open(step);
        destination.MapConversion = source.MapConversion;
        var expected = MapPoint(step, Centre(source));
        var centre = Centre(source);

        Assert.True(destination.ResetCoordinates(out _));
        Assert.Equal(0, Centre(destination).X, 8);
        AssertPoint(centre, Centre(source));
        foreach (var input in new[] { destination, source })
        {
            string saved = input.ToStepString();
            var reopened = Open(saved);
            AssertPoint(expected, MapPoint(saved, Centre(reopened)));
            AssertPoint(expected, reopened.MapConversion!.ToMapCoordinates(Centre(reopened)));
        }
    }

    [Fact]
    public void ResetCoordinates_LeavesTheWallUnchangedWhenMapOffsetsWouldOverflow()
    {
        var model = Georeferenced();
        model.LengthUnit = IfcLengthUnit.Metre;
        Assert.Single(model.AllElements).Solid!.Position = new(20000, 3000, 1500);
        model.MapConversion!.Scale = double.MaxValue;
        var corner = WallVertices(model)[0];
        var offsets = model.MapConversion.Offsets;
        var error = Assert.Throws<InvalidDataException>(() => model.ResetCoordinates(out _));
        Assert.Contains("map", error.Message, StringComparison.Ordinal);
        Assert.Equal(corner, WallVertices(model)[0]);
        Assert.Equal(offsets, model.MapConversion.Offsets);
    }

    [Theory]
    [InlineData(20000, "IFCSITE", false)]
    [InlineData(1e12, "IFCSITE", true)]
    [InlineData(1e12, "IFCBUILDING", true)]
    [InlineData(1e12, "IFCBUILDINGSTOREY", true)]
    public void ResetCoordinates_ChecksEachProjectedSpatialDatumBeforeMovingBodies(double wallX, string datumType, bool refuses)
    {
        var model = Georeferenced();
        model.LengthUnit = IfcLengthUnit.Metre;
        model.MapConversion!.Eastings = 458000;
        model.MapConversion.XAxisAbscissa = model.MapConversion.XAxisOrdinate = model.MapConversion.Scale = null;
        var wall = Assert.Single(model.AllElements);
        wall.Solid!.Position = new(wallX, 0, 0);
        IfcModel.AddDistributionPort(wall, "Placed port", position: wall.Solid.Position);
        string step = MakeWallPlacementAbsolute(WithLocalDatum(model.ToStepString(), datumType, 0.00004));
        var imported = Open(step);
        var expected = SpatialDatum(step, datumType);
        Assert.Equal(458000.00004, expected.X, 8);
        if (refuses)
        {
            var vertices = WallVertices(imported).ToArray();
            var portBefore = Assert.Single(imported.AllPorts).Position;
            var offsets = imported.MapConversion!.Offsets;
            var error = Assert.Throws<InvalidDataException>(() => imported.ResetCoordinates(out _));
            Assert.Contains("datum", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(vertices, WallVertices(imported));
            Assert.Equal(portBefore, Assert.Single(imported.AllPorts).Position);
            Assert.Equal(offsets, imported.MapConversion.Offsets);
            Assert.Equal(expected, SpatialDatum(imported.ToStepString(), datumType));
        }
        else
        {
            Assert.True(imported.ResetCoordinates(out _));
            string saved = imported.ToStepString();
            AssertPoint(expected, SpatialDatum(saved, datumType));
            AssertPoint(expected, SpatialDatum(Open(saved).ToStepString(), datumType));
        }
    }

    [Theory]
    [InlineData(20000, false)]
    [InlineData(1e12, true)]
    public void ResetCoordinates_ChecksProjectedPortsBeforeMovingBodies(double wallX, bool refuses)
    {
        var model = Georeferenced();
        model.LengthUnit = IfcLengthUnit.Metre;
        model.MapConversion!.Eastings = 458000;
        model.MapConversion.XAxisAbscissa = model.MapConversion.XAxisOrdinate = model.MapConversion.Scale = null;
        var wall = Assert.Single(model.AllElements);
        wall.Solid!.Position = new(wallX, 0, 0);
        IfcModel.AddDistributionPort(wall, "Placed port", position: new(0.00004, 0, 0));
        IfcModel.AddDistributionPort(wall, "Unplaced port").HasPlacement = false;
        string step = model.ToStepString();
        var imported = Open(step);
        var expected = SpatialDatum(step, "IFCDISTRIBUTIONPORT");
        Assert.Equal(458000.00004, expected.X, 8);
        var vertex = WallVertices(imported)[0];
        var corner = MapPoint(step, vertex);

        if (refuses)
        {
            var ports = imported.AllPorts.Select(port => (port.Position, port.HasPlacement)).ToArray();
            var offsets = imported.MapConversion!.Offsets;
            var vertices = WallVertices(imported).ToArray();
            var error = Assert.Throws<InvalidDataException>(() => imported.ResetCoordinates(out _));
            Assert.Contains("Placed port", error.Message, StringComparison.Ordinal);
            Assert.Equal(vertices, WallVertices(imported));
            Assert.Equal(offsets, imported.MapConversion.Offsets);
            Assert.Equal(ports, imported.AllPorts.Select(port => (port.Position, port.HasPlacement)));
        }
        else
        {
            Assert.True(imported.ResetCoordinates(out var offset));
            for (int i = 0; i < 2; i++)
            {
                string saved = imported.ToStepString();
                AssertPoint(expected, SpatialDatum(saved, "IFCDISTRIBUTIONPORT"));
                imported = Open(saved);
                Assert.False(imported.AllPorts.Single(port => port.Name == "Unplaced port").HasPlacement);
                var movedVertex = WallVertices(imported).MinBy(v => (v - (vertex + offset)).Length);
                AssertPoint(corner, MapPoint(saved, movedVertex));
            }
        }
    }

    private static IReadOnlyList<IfcVector3> WallVertices(IfcModel model) =>
        Assert.Single(model.AllElements).GetEffectiveMesh()!.Vertices;

    private static string WithWorldFrame(string step, string placement)
    {
        if (placement == "Identity") return step;
        var context = Read(step).OfType("IFCGEOMETRICREPRESENTATIONCONTEXT").Single();
        var args = context.Arguments.ToArray();
        args[4] = "#9001";
        return Append(ReplaceEntity(step, context, args), placement switch
        {
            "Rotated" => "#9001=IFCAXIS2PLACEMENT3D(#9002,#9004,#9003);\n#9003=IFCDIRECTION((0.,1.,0.));\n#9004=IFCDIRECTION((0.,0.,1.));",
            "Oblique" => "#9001=IFCAXIS2PLACEMENT3D(#9002,#9004,#9003);\n#9003=IFCDIRECTION((3.,4.,0.));\n#9004=IFCDIRECTION((0.,0.,1.));",
            "Tilted" => "#9001=IFCAXIS2PLACEMENT3D(#9002,#9003,#9004);\n#9003=IFCDIRECTION((0.,1.,0.));\n#9004=IFCDIRECTION((1.,0.,0.));",
            "Sloped" => "#9001=IFCAXIS2PLACEMENT3D(#9002,#9003,#9004);\n#9003=IFCDIRECTION((0.,3.,4.));\n#9004=IFCDIRECTION((1.,0.,0.));",
            _ => "#9001=IFCAXIS2PLACEMENT3D(#9002,$,$);",
        } + "\n#9002=IFCCARTESIANPOINT((100.,30.,5.));");
    }

    private static string WithSpatialPlacements(string step)
    {
        var file = Read(step);
        var types = new[] { "IFCSITE", "IFCBUILDING", "IFCBUILDINGSTOREY" };
        var origins = new[] { "25.,7.,3.", "12.,-2.,1.", "-5.,14.,17." };
        for (int i = 0; i < types.Length; i++)
        {
            var placement = file.Find(file.OfType(types[i]).Single().GetRef(5))!;
            int axis = 9010 + 2 * i;
            step = ReplaceEntity(step, placement, [placement.Arguments[0], $"#{axis}"]);
            step = Append(step, $"#{axis}=IFCAXIS2PLACEMENT3D(#{axis + 1},{(i == 1 ? "#9021,#9020" : "$,$")});\n"
                + $"#{axis + 1}=IFCCARTESIANPOINT(({origins[i]}));");
        }
        return Append(step, "#9020=IFCDIRECTION((0.,1.,0.));\n#9021=IFCDIRECTION((0.,0.,1.));");
    }

    private static string WithLocalDatum(string step, string entity, double x, double y = 0, bool yaw = false)
    {
        var file = Read(step);
        var placement = file.Find(file.OfType(entity).Single().GetRef(5))!;
        step = ReplaceEntity(step, placement, [placement.Arguments[0], "#9050"]);
        var coordinates = StepWriter.List(StepWriter.RealRoundTrip(x), StepWriter.RealRoundTrip(y), "0.");
        return Append(step, $"#9050=IFCAXIS2PLACEMENT3D(#9051,{(yaw ? "#9052,#9053" : "$,$")});\n"
            + $"#9051=IFCCARTESIANPOINT({coordinates});"
            + (yaw ? "\n#9052=IFCDIRECTION((0.,0.,1.));\n#9053=IFCDIRECTION((3.,4.,0.));" : ""));
    }

    private static string MakeWallPlacementAbsolute(string step)
    {
        var file = Read(step);
        var placement = file.Find(file.OfType("IFCWALL").Single().GetRef(5))!;
        return ReplaceEntity(step, placement, ["$", placement.Arguments[1]]);
    }

    private static IfcVector3 ApplyPublicMapValues(IfcMapConversion map, IfcVector3 point)
    {
        var axis = new IfcVector3(map.XAxisAbscissa ?? (map.XAxisOrdinate is null ? 1 : 0),
            map.XAxisOrdinate ?? 0, 0).Normalized();
        var scaled = point * (map.Scale ?? 1);
        return new IfcVector3(map.Eastings + axis.X * scaled.X - axis.Y * scaled.Y,
            map.Northings + axis.Y * scaled.X + axis.X * scaled.Y, map.OrthogonalHeight + scaled.Z);
    }

    [Theory]
    [InlineData("CRS")]
    [InlineData("Plan")]
    [InlineData("UnreferencedModel")]
    public void Open_DoesNotPromoteAnOperationFromAnotherFrame(string sourceKind)
    {
        string step = Georeferenced().ToStepString();
        var file = Read(step);
        var operation = file.OfType("IFCMAPCONVERSION").Single();
        var args = operation.Arguments.ToArray();
        args[0] = "#9001";
        step = ReplaceEntity(step, operation, args);
        int wcs = file.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT").Single().GetRef(4)!.Value;
        if (sourceKind == "Plan")
        {
            var project = file.OfType("IFCPROJECT").Single();
            var projectArgs = project.Arguments.ToArray();
            projectArgs[7] = $"({string.Join(',', project.GetRefList(7).Select(StepWriter.Ref))},#9001)";
            step = ReplaceEntity(step, project, projectArgs);
        }
        step = Append(step, sourceKind switch
        {
            "CRS" => "#9001=IFCPROJECTEDCRS('EPSG:32635',$,$,$,$,$,$);",
            "Plan" => "#9001=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Plan',2,1.E-05,#9002,$);\n"
                + "#9002=IFCAXIS2PLACEMENT2D(#9003,$);\n#9003=IFCCARTESIANPOINT((0.,0.));",
            _ => $"#9001=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#{wcs},$);",
        });
        var reopened = Open(step);
        Assert.Null(reopened.MapConversion);
        void AssertOmission(IEnumerable<string> warnings) => Assert.Contains(warnings, warning =>
            warning.Contains($"IfcMapConversion #{operation.Id}", StringComparison.Ordinal)
            && warning.Contains("#9001", StringComparison.Ordinal)
            && (sourceKind != "Plan" || warning.Contains("Plan", StringComparison.Ordinal)));
        AssertOmission(reopened.GeometryImportWarnings);
        foreach (var model in new[] { reopened, IfcPatch.Extract(reopened, _ => true), IfcPatch.Merge([reopened, reopened]) })
        {
            Assert.Empty(Read(model.ToStepString()).OfType("IFCMAPCONVERSION"));
            AssertOmission(model.SaveWarnings);
        }
    }

    [Theory]
    [InlineData("Plan only", false, false, false)]
    [InlineData("Plan only", true, false, false)]
    [InlineData("Omitted", true, true, false)]
    [InlineData("Empty", true, true, false)]
    [InlineData("Plan and Model", true, true, true)]
    public void Save_PreservesTheSiteReferenceUsingOnlyTheProjectsDeclaredContexts(
        string contexts, bool hasOperation, bool usesModelFrame, bool keepsOperation)
    {
        var model = LocalModel();
        model.SiteRefLatitude = [44, 48, 20];
        model.SiteRefLongitude = [20, 27, 30];
        if (!hasOperation) model.MapConversion = null;
        string original = model.ToStepString();
        var originalCorner = Bounds(Open(original)).Max;
        string step = WithWorldFrame(original, "Translated")
            .Replace("#9002=IFCCARTESIANPOINT((100.,30.,5.));", "#9002=IFCCARTESIANPOINT((100.,20.,0.));", StringComparison.Ordinal);
        var file = Read(step);
        int context = Assert.Single(file.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT")).Id;
        var project = Assert.Single(file.OfType("IFCPROJECT"));
        var args = project.Arguments.ToArray();
        args[7] = contexts switch
        {
            "Omitted" => "$",
            "Empty" => "()",
            "Plan only" => "(#9010)",
            _ => $"(#9010,#{context})",
        };
        step = Append(ReplaceEntity(step, project, args),
            "#9010=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Plan',2,1.E-05,#9011,$);\n"
            + "#9011=IFCAXIS2PLACEMENT2D(#9012,$);\n#9012=IFCCARTESIANPOINT((0.,0.));");

        var imported = Open(step);
        Assert.Equal(keepsOperation, imported.MapConversion is not null);
        if (hasOperation && !keepsOperation)
            Assert.Contains(imported.GeometryImportWarnings, warning => warning.Contains("not the project's supported 3D geometry context"));
        string saved = imported.ToStepString();
        var written = Read(saved);
        var site = Assert.Single(written.OfType("IFCSITE"));
        Assert.Equal("(44,48,20)", site.Arguments[9]);
        Assert.Equal("(20,27,30)", site.Arguments[10]);
        var wcs = ReadFrame(written, Assert.Single(written.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT")).GetRef(4));
        var expectedOrigin = usesModelFrame ? new IfcVector3(100, 20, 0) : IfcVector3.Zero;
        AssertPoint(expectedOrigin, wcs.Apply(PlacementOrigin(written, site)));
        AssertPoint(originalCorner + expectedOrigin, Bounds(Open(saved)).Max);
        Assert.Equal(keepsOperation ? 1 : 0, written.OfType("IFCMAPCONVERSION").Count());
    }

    [Theory]
    [InlineData("PointReference")]
    [InlineData("DirectionReferences")]
    [InlineData("Components")]
    public void OpenAndSave_KeepWorldFrameWithStepPrintSeparators(string decorated)
    {
        var model = Georeferenced(mapUnit: IfcLengthUnit.Metre);
        model.LengthUnit = IfcLengthUnit.Metre;
        string step = model.ToStepString();
        var context = Read(step).OfType("IFCGEOMETRICREPRESENTATIONCONTEXT").Single();
        var contextArgs = context.Arguments.ToArray();
        contextArgs[4] = "#9001";
        step = ReplaceEntity(step, context, contextArgs);
        const string clean = "#9001=IFCAXIS2PLACEMENT3D(#9002,#9003,#9004);\n"
            + "#9002=IFCCARTESIANPOINT((100.,30.,5.));\n"
            + "#9003=IFCDIRECTION((0.,1.,0.));\n#9004=IFCDIRECTION((0.,0.,1.));";
        string input = Append(step, decorated switch
        {
            "PointReference" => clean.Replace("(#9002,", @"(\F\#9002\N\,", StringComparison.Ordinal),
            "DirectionReferences" => clean.Replace(",#9003,#9004)", @",\F\#9003\N\,\F\#9004\N\)", StringComparison.Ordinal),
            _ => clean.Replace("((100.,30.,5.))", @"(\F\(100.,\F\30.\N\,5.)\N\)", StringComparison.Ordinal)
                .Replace("((0.,1.,0.))", @"((0.,\F\1.\N\,0.))", StringComparison.Ordinal)
                .Replace("((0.,0.,1.))", @"(\F\(0.,0.,\F\1.\N\)\N\)", StringComparison.Ordinal),
        });
        string control = Append(step, clean);
        var controlCorner = Bounds(Open(control)).Max;
        var imported = Open(input);
        string saved = imported.ToStepString();
        var expectedFrame = ReadFrame(Read(control), 9001);
        var written = Read(saved);
        var actualFrame = ReadFrame(written, written.OfType("IFCGEOMETRICREPRESENTATIONCONTEXT").Single().GetRef(4));
        Assert.Equal(expectedFrame, actualFrame);
        AssertPoint(controlCorner, Bounds(imported).Max);
        AssertPoint(MapPoint(control, controlCorner), MapPoint(saved, Bounds(Open(saved)).Max));
    }

    [Theory]
    [InlineData("AssignmentReference")]
    [InlineData("LengthReference")]
    [InlineData("UnitType")]
    public void OpenAndSave_KeepImplicitMapUnitWithStepPrintSeparators(string decorated)
    {
        var model = Georeferenced();
        model.LengthUnit = IfcLengthUnit.Metre;
        model.MapConversion!.XAxisAbscissa = model.MapConversion.XAxisOrdinate = null;
        model.MapConversion.Scale = 0.01;
        model.MapConversion.Eastings = 458000;
        string step = model.ToStepString();
        var file = Read(step);
        var project = file.OfType("IFCPROJECT").Single();
        var assignment = file.Find(project.GetRef(8))!;
        var unit = assignment.GetRefList(0).Select(id => file.Find(id)!).Single(u => u.GetRaw(1) == ".LENGTHUNIT.");
        var unscaled = Bounds(Open(step));
        string[] unitArgs = ["*", ".LENGTHUNIT.", ".CENTI.", ".METRE."];
        if (decorated == "UnitType") unitArgs[1] = @"\F\.LENGTHUNIT.\N\";
        step = ReplaceEntity(step, unit, unitArgs);
        if (decorated == "AssignmentReference")
        {
            var args = project.Arguments.ToArray();
            args[8] = $@"\F\#{assignment.Id}\N\";
            step = ReplaceEntity(step, project, args);
            // The referenced assignment need not be the first in the file.
            step = step.Insert(step.IndexOf("DATA;", StringComparison.Ordinal) + "DATA;".Length,
                "\n#9001=IFCUNITASSIGNMENT((#9002));\n#9002=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);\n");
        }
        else if (decorated == "LengthReference")
        {
            step = ReplaceEntity(step, assignment,
                [StepWriter.List(assignment.GetRefList(0).Select(id => id == unit.Id ? $@"\F\#{id}\N\" : StepWriter.Ref(id)))]);
        }
        var imported = Open(step);
        string saved = imported.ToStepString();
        var reopened = Open(saved);
        Assert.Equal(IfcLengthUnit.Metre, reopened.LengthUnit);
        Assert.Null(reopened.MapConversion!.TargetCrs.MapUnit);
        Assert.Null(reopened.MapConversion.TargetCrs.MetresPerMapUnit);
        Assert.Equal(458000, reopened.MapConversion.Eastings);
        Assert.Equal(model.MapConversion.Northings, reopened.MapConversion.Northings);
        Assert.Equal(model.MapConversion.OrthogonalHeight, reopened.MapConversion.OrthogonalHeight);
        Assert.Equal(1, reopened.MapConversion.Scale);
        var bounds = Bounds(reopened);
        Assert.True(bounds.Max.X > bounds.Min.X);
        Assert.Equal((unscaled.Max.X - unscaled.Min.X) * 0.01, bounds.Max.X - bounds.Min.X, 8);
        Assert.Equal(458000 + unscaled.Max.X * 0.01, MapPoint(saved, bounds.Max).X, 8);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(IfcLengthUnit.Foot)]
    public void Open_IgnoresPrintSeparatorsAroundMapConversionTokens(IfcLengthUnit? unit)
    {
        var model = Georeferenced(mapUnit: unit);
        model.MapConversion!.TargetCrs.Description = "Map's description";
        model.MapConversion.Scale = null;
        string step = model.ToStepString();
        var file = Read(step);
        var entities = file.OfType("IFCMAPCONVERSION").Concat(file.OfType("IFCPROJECTEDCRS"));
        if (unit.HasValue)
        {
            var namedUnit = file.Find(file.OfType("IFCPROJECTEDCRS").Single().GetRef(6))!;
            var factor = file.Find(namedUnit.GetRef(3))!;
            entities = entities.Concat([namedUnit, factor, file.Find(factor.GetRef(1))!]);
        }
        foreach (var entity in entities)
            step = ReplaceEntity(step, entity, entity.Arguments.Select(arg => $@"\F\{arg}\N\").ToArray());
        var imported = Open(step);
        AssertSame(model.MapConversion, imported.MapConversion);
        AssertSame(model.MapConversion, Open(imported.ToStepString()).MapConversion);
    }

    [Fact]
    public void ExtractAndMerge_CopyTheMapConversionAndTargetCrs()
    {
        var source = Open(Georeferenced().ToStepString());
        foreach (var copy in new[] { IfcPatch.Extract(source, _ => true), IfcPatch.Merge([source, Open(source.ToStepString())]) })
        {
            AssertSame(source.MapConversion!, Open(copy.ToStepString()).MapConversion);
            copy.MapConversion!.Eastings += 1000;
            copy.MapConversion.TargetCrs.Name = "EPSG:32635";
            Assert.Equal(458000.125, source.MapConversion!.Eastings);
            Assert.Equal("EPSG:32634", source.MapConversion.TargetCrs.Name);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveAndReset_KeepAnIndependentMappedBuildingDatum(bool keepSiblingSite)
    {
        string step = WithWorldFrame(WithSpatialPlacements(LocalModel().ToStepString()), "Sloped");
        var file = Read(step);
        var project = Assert.Single(file.OfType("IFCPROJECT"));
        var site = Assert.Single(file.OfType("IFCSITE"));
        var building = Assert.Single(file.OfType("IFCBUILDING"));
        var aggregation = Assert.Single(file.OfType("IFCRELAGGREGATES"), rel => rel.GetRef(4) == project.Id);
        var siteAggregation = Assert.Single(file.OfType("IFCRELAGGREGATES"), rel => rel.GetRef(4) == site.Id);
        var buildingPlacement = file.Find(building.GetRef(5))!;
        step = ReplaceEntity(step, buildingPlacement, ["$", buildingPlacement.Arguments[1]]);
        var args = aggregation.Arguments.ToArray();
        args[5] = keepSiblingSite ? $"(#{site.Id},#{building.Id})" : $"(#{building.Id})";
        step = ReplaceEntity(step, aggregation, args)
            .Replace($"#{siteAggregation.Id}={siteAggregation.Type}({siteAggregation.RawArgs});", "", StringComparison.Ordinal);
        if (!keepSiblingSite)
        {
            var sitePlacement = file.Find(site.GetRef(5))!;
            step = step.Replace($"#{site.Id}={site.Type}({site.RawArgs});", "", StringComparison.Ordinal)
                .Replace($"#{sitePlacement.Id}={sitePlacement.Type}({sitePlacement.RawArgs});", "", StringComparison.Ordinal);
        }

        var imported = Open(step);
        var types = keepSiblingSite ? new[] { "IFCSITE", "IFCBUILDING", "IFCBUILDINGSTOREY" } : ["IFCBUILDING", "IFCBUILDINGSTOREY"];
        var datums = types.Select(type => SpatialDatum(step, type)).ToArray();
        var corner = Bounds(imported).Max;
        var projected = MapPoint(step, corner);
        for (int pass = 0; pass < 3; pass++)
        {
            string saved = imported.ToStepString();
            var written = Read(saved);
            Assert.Equal(keepSiblingSite ? 1 : 0, written.OfType("IFCSITE").Count());
            var writtenBuilding = Assert.Single(written.OfType("IFCBUILDING"));
            Assert.Equal(building.GetString(0), writtenBuilding.GetString(0));
            Assert.Null(written.Find(writtenBuilding.GetRef(5))!.GetRef(0));
            var relationship = Assert.Single(written.OfType("IFCRELAGGREGATES"), rel => rel.GetRefList(5).Contains(writtenBuilding.Id));
            Assert.Equal("IFCPROJECT", written.Find(relationship.GetRef(4))!.Type);
            for (int i = 0; i < types.Length; i++) AssertPoint(datums[i], SpatialDatum(saved, types[i]));
            imported = Open(saved);
            AssertPoint(corner, Bounds(imported).Max);
            AssertPoint(projected, MapPoint(saved, corner));
            if (pass == 0)
            {
                Assert.True(IfcPatch.ResetCoordinates(imported, out var offset, thresholdDistance: 1));
                corner += offset;
            }
        }
    }

    [Theory]
    [InlineData("Oblique")]
    [InlineData("Sloped")]
    public void Merge_AcceptsAnObliqueMapContextAfterRoundTrip(string kind)
    {
        // The yaw can be absorbed into the operation; a tilt leaves an explicit source frame.
        string sourceStep = WithWorldFrame(LocalModel().ToStepString(), kind);
        var source = Open(sourceStep);
        var copy = Open(source.ToStepString());
        var merged = IfcPatch.Merge([source, copy]);
        string saved = merged.ToStepString();
        var reopened = Open(saved);
        Assert.Single(reopened.Storeys);
        Assert.Equal(2, reopened.AllElements.Count());
        var corner = Bounds(source).Max;
        foreach (var element in reopened.AllElements)
        {
            var actual = element.GetEffectiveMesh()!.BoundingBox.Max;
            AssertPoint(corner, actual);
            AssertPoint(MapPoint(sourceStep, corner), MapPoint(saved, actual));
        }
    }

    [Fact]
    public void Merge_RejectsDifferentMapFramesInsteadOfCoincidingTheirGeometry()
    {
        var first = Georeferenced();
        var second = Georeferenced();
        second.MapConversion!.Eastings += 1000;
        Assert.Throws<InvalidOperationException>(() => IfcPatch.Merge([first, second]));
        var unmapped = Georeferenced();
        unmapped.MapConversion = null;
        Assert.Throws<InvalidOperationException>(() => IfcPatch.Merge([first, unmapped]));
        Assert.Throws<InvalidOperationException>(() => IfcPatch.Merge([unmapped, first]));
        second.MapConversion.Eastings = first.MapConversion!.Eastings;
        Assert.Equal(2, IfcPatch.Merge([first, second]).AllElements.Count());
    }

    [Theory]
    [InlineData(true, 25, false, 1)]
    [InlineData(false, 25, false, 1)]
    [InlineData(true, 125, false, 2)]
    [InlineData(false, 125, false, 2)]
    [InlineData(true, 25, true, 2)]
    public void Merge_OnlyCoalescesStoreysWithTheSameMappedPlacement(bool sameName, double secondX, bool yaw, int count)
    {
        var model = Georeferenced();
        model.LengthUnit = IfcLengthUnit.Metre;
        model.MapConversion!.Eastings = 458000;
        model.MapConversion.XAxisAbscissa = model.MapConversion.XAxisOrdinate = model.MapConversion.Scale = null;
        var wall = Assert.Single(model.AllElements);
        IfcModel.AddDistributionPort(wall, "Placed port", position: IfcVector3.Zero);
        var first = Open(MakeWallPlacementAbsolute(WithLocalDatum(model.ToStepString(), "IFCBUILDINGSTOREY", 25)));
        wall.Name = "Second wall";
        if (!sameName) Assert.Single(model.Storeys).Name = "Other level";
        var second = Open(MakeWallPlacementAbsolute(WithLocalDatum(model.ToStepString(), "IFCBUILDINGSTOREY", secondX, yaw: yaw)));
        var merged = IfcPatch.Merge([first, second]);
        for (int i = 0; i < 2; i++)
        {
            string saved = merged.ToStepString();
            var file = Read(saved);
            Assert.Equal(count, file.OfType("IFCBUILDINGSTOREY").Count());
            var op = Assert.Single(file.OfType("IFCMAPCONVERSION"));
            var walls = file.OfType("IFCWALL").ToArray();
            Assert.Equal(2, walls.Length);
            foreach (var wallEntity in walls)
            {
                var relation = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"),
                    rel => rel.GetRefList(4).Contains(wallEntity.Id));
                var storey = file.Find(relation.GetRef(5))!;
                var isSecond = wallEntity.GetString(2) == "Second wall";
                Assert.Equal(458000 + (isSecond ? secondX : 25), ApplyMap(op, PlacementOrigin(file, storey)).X, 8);
                var placement = file.Find(storey.GetRef(5))!;
                AssertPoint(isSecond && yaw ? new IfcVector3(0.6, 0.8, 0) : IfcVector3.UnitX,
                    ReadFrame(file, placement.GetRef(1)).X);
            }
            merged = Open(saved);
            Assert.Equal(2, merged.AllPorts.Count());
            Assert.All(merged.AllPorts, port => AssertPoint(IfcVector3.Zero, port.Position));
            Assert.All(merged.AllElements, element => AssertPoint(Bounds(first).Max, element.GetEffectiveMesh()!.BoundingBox.Max));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Merge_UsesTheBuildingsEffectiveFrameForAnUnplacedMappedStorey(bool buildingUnderSite, bool placeStorey)
    {
        string step = WithLocalDatum(MakeWallPlacementAbsolute(LocalModel().ToStepString()), "IFCSITE", 25);
        var file = Read(step);
        var project = Assert.Single(file.OfType("IFCPROJECT"));
        var site = Assert.Single(file.OfType("IFCSITE"));
        var building = Assert.Single(file.OfType("IFCBUILDING"));
        var storey = Assert.Single(file.OfType("IFCBUILDINGSTOREY"));
        var buildingPlacement = file.Find(building.GetRef(5))!;
        var storeyPlacement = file.Find(storey.GetRef(5))!;
        if (!buildingUnderSite)
        {
            var projectAggregation = Assert.Single(file.OfType("IFCRELAGGREGATES"), rel => rel.GetRef(4) == project.Id);
            var siteAggregation = Assert.Single(file.OfType("IFCRELAGGREGATES"), rel => rel.GetRef(4) == site.Id);
            var children = projectAggregation.Arguments.ToArray();
            children[5] = $"(#{site.Id},#{building.Id})";
            step = ReplaceEntity(step, projectAggregation, children)
                .Replace($"#{siteAggregation.Id}={siteAggregation.Type}({siteAggregation.RawArgs});", "", StringComparison.Ordinal);
        }
        var buildingArgs = building.Arguments.ToArray();
        buildingArgs[5] = "$";
        step = ReplaceEntity(step, building, buildingArgs)
            .Replace($"#{buildingPlacement.Id}={buildingPlacement.Type}({buildingPlacement.RawArgs});", "", StringComparison.Ordinal);
        if (placeStorey)
            step = ReplaceEntity(step, storeyPlacement, ["$", storeyPlacement.Arguments[1]]);
        else
        {
            var storeyArgs = storey.Arguments.ToArray();
            storeyArgs[5] = "$";
            step = ReplaceEntity(step, storey, storeyArgs)
                .Replace($"#{storeyPlacement.Id}={storeyPlacement.Type}({storeyPlacement.RawArgs});", "", StringComparison.Ordinal);
        }

        var source = Open(step);
        string standalone = source.ToStepString();
        double expectedEasting = buildingUnderSite ? 458025 : 458000;
        Assert.Equal(expectedEasting, SpatialDatum(standalone, "IFCBUILDINGSTOREY").X, 8);
        foreach (var other in new[] { Open(step), Open(standalone) })
        {
            var merged = IfcPatch.Merge([source, other]);
            for (int pass = 0; pass < 2; pass++)
            {
                string saved = merged.ToStepString();
                var written = Read(saved);
                var level = Assert.Single(written.OfType("IFCBUILDINGSTOREY"));
                Assert.Equal(expectedEasting, SpatialDatum(saved, level.Type).X, 8);
                Assert.Equal(458025, SpatialDatum(saved, "IFCSITE").X, 8);
                var walls = written.OfType("IFCWALL").ToArray();
                Assert.Equal(2, walls.Length);
                var containment = Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
                Assert.Equal(level.Id, containment.GetRef(5));
                Assert.All(walls, wall => Assert.Contains(wall.Id, containment.GetRefList(4)));
                merged = Open(saved);
                Assert.All(merged.AllElements, wall => AssertPoint(Bounds(source).Max, wall.GetEffectiveMesh()!.BoundingBox.Max));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merge_KeepsAnExtractedUnplacedStoreyAtItsBuildingDatum(bool extractedFirst)
    {
        var first = Source("First wall", 25);
        var second = Source("Second wall", 75);
        var extracted = IfcPatch.Extract(first, "IfcWall");
        foreach (var left in new[] { first, Open(extracted.ToStepString()), extracted })
        {
            var merged = IfcPatch.Merge(extractedFirst ? [left, second] : [second, left]);
            for (int pass = 0; pass < 2; pass++)
            {
                string saved = merged.ToStepString();
                var file = Read(saved);
                var walls = file.OfType("IFCWALL").ToArray();
                Assert.Equal(2, walls.Length);
                foreach (var wall in walls)
                {
                    var containment = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"),
                        rel => rel.GetRefList(4).Contains(wall.Id));
                    var storey = file.Find(containment.GetRef(5))!;
                    Assert.Equal("IFCBUILDINGSTOREY", storey.Type);
                    double expected = wall.GetString(2) == "First wall" ? 458025 : 458075;
                    Assert.Equal(expected, MapPlacementPoint(file, PlacementOrigin(file, storey)).X, 8);
                }
                Assert.Equal(2, file.OfType("IFCBUILDINGSTOREY").Count());
                merged = Open(saved);
                Assert.All(merged.AllElements, wall =>
                    AssertPoint(Bounds(first).Max, wall.GetEffectiveMesh()!.BoundingBox.Max));
            }
        }

        static IfcModel Source(string wallName, double buildingX)
        {
            var model = LocalModel();
            Assert.Single(model.AllElements).Name = wallName;
            string step = MakeWallPlacementAbsolute(WithLocalDatum(model.ToStepString(), "IFCBUILDING", buildingX));
            var file = Read(step);
            var storey = Assert.Single(file.OfType("IFCBUILDINGSTOREY"));
            var placement = file.Find(storey.GetRef(5))!;
            var args = storey.Arguments.ToArray();
            args[5] = "$";
            return Open(ReplaceEntity(step, storey, args)
                .Replace($"#{placement.Id}={placement.Type}({placement.RawArgs});", "", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Merge_RefusesToSaveWhenReparentingErasesAMappedStoreyDatum()
    {
        var model = Georeferenced();
        model.LengthUnit = IfcLengthUnit.Metre;
        model.MapConversion!.Eastings = 458000;
        model.MapConversion.XAxisAbscissa = model.MapConversion.XAxisOrdinate = model.MapConversion.Scale = null;
        string first = model.ToStepString();
        Assert.Single(model.AllElements).Name = "Second wall";
        string second = MakeWallPlacementAbsolute(WithLocalDatum(model.ToStepString(), "IFCBUILDINGSTOREY", 0.25));
        Assert.Equal(458000.25, SpatialDatum(second, "IFCBUILDINGSTOREY").X);
        var corner = Bounds(Open(second)).Max;

        var unsafeMerge = IfcPatch.Merge([Open(MakeWallPlacementAbsolute(WithLocalDatum(first, "IFCSITE", 1e16))), Open(second)]);
        using var destination = new StringWriter();
        destination.Write("unchanged");
        var error = Assert.Throws<InvalidDataException>(() => unsafeMerge.Save(destination));
        Assert.Contains("storey", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("unchanged", destination.ToString());

        var control = IfcPatch.Merge([Open(MakeWallPlacementAbsolute(WithLocalDatum(first, "IFCSITE", 25))), Open(second)]);
        for (int i = 0; i < 2; i++)
        {
            string saved = control.ToStepString();
            var file = Read(saved);
            var wall = Assert.Single(file.OfType("IFCWALL"), e => e.GetString(2) == "Second wall");
            var containment = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(wall.Id));
            var storey = file.Find(containment.GetRef(5))!;
            Assert.Equal("IFCBUILDINGSTOREY", storey.Type);
            Assert.Equal(458000.25, ApplyMap(Assert.Single(file.OfType("IFCMAPCONVERSION")), PlacementOrigin(file, storey)).X, 8);
            control = Open(saved);
            Assert.Equal(2, control.AllElements.Count());
            Assert.All(control.AllElements, element => AssertPoint(corner, element.GetEffectiveMesh()!.BoundingBox.Max));
        }
    }

    [Theory]
    [InlineData("EPSG:32634", IfcLengthUnit.Metre, IfcLengthUnit.Metre, true)]
    [InlineData("EPSG:32734", IfcLengthUnit.Millimetre, IfcLengthUnit.Metre, true)]
    [InlineData("EPSG:32634", IfcLengthUnit.Metre, IfcLengthUnit.Foot, false)]
    [InlineData("EPSG:2263", IfcLengthUnit.Metre, IfcLengthUnit.Metre, false)]
    [InlineData("Local grid", IfcLengthUnit.Metre, IfcLengthUnit.Metre, false)]
    public void Merge_MatchesAnOmittedMapUnitOnlyWhenTheCrsEstablishesTheSameUnit(
        string crs, IfcLengthUnit projectUnit, IfcLengthUnit explicitUnit, bool compatible)
    {
        var model = LocalModel();
        model.LengthUnit = projectUnit;
        model.MapConversion!.TargetCrs.Name = crs;
        var implicitUnit = Open(model.ToStepString());
        model.MapConversion.TargetCrs.MapUnit = explicitUnit;
        var explicitModel = Open(model.ToStepString());
        Assert.Equal(2, IfcPatch.Merge([implicitUnit, implicitUnit]).AllElements.Count());
        Assert.Equal(2, IfcPatch.Merge([explicitModel, explicitModel]).AllElements.Count());

        foreach (var inputs in new[] { new[] { implicitUnit, explicitModel }, new[] { explicitModel, implicitUnit } })
        {
            if (!compatible)
            {
                Assert.Throws<InvalidOperationException>(() => IfcPatch.Merge(inputs));
                continue;
            }

            var expected = inputs[0].MapConversion!;
            string saved = IfcPatch.Merge(inputs).ToStepString();
            var reopened = Open(saved);
            Assert.Equal(expected.TargetCrs.MapUnit, reopened.MapConversion!.TargetCrs.MapUnit);
            Assert.Equal(2, reopened.AllElements.Count());
            var vertices = WallVertices(inputs[0]);
            foreach (var wall in reopened.AllElements)
            {
                var actual = wall.GetEffectiveMesh()!.Vertices;
                Assert.Equal(vertices.Count, actual.Count);
                foreach (var vertex in vertices)
                {
                    var closest = actual.MinBy(v => (v - vertex).Length);
                    AssertPoint(vertex, closest);
                    AssertPoint(expected.ToMapCoordinates(vertex), MapPoint(saved, closest));
                }
            }
        }
    }

    [Theory]
    [InlineData("EPSG:32634", "UTM", "34N", IfcLengthUnit.Metre, true)]
    [InlineData("EPSG:32734", "utm", "34s", IfcLengthUnit.Metre, true)]
    [InlineData("EPSG:32634", null, "34", IfcLengthUnit.Metre, true)]
    [InlineData("EPSG:32634", "UTM", "34S", IfcLengthUnit.Metre, false)]
    [InlineData("EPSG:32634", "UTM", "35N", IfcLengthUnit.Metre, false)]
    [InlineData("EPSG:32634", "Other", "34N", IfcLengthUnit.Metre, false)]
    [InlineData("EPSG:32634", "UTM", "34N", IfcLengthUnit.Foot, false)]
    [InlineData("Local grid", "UTM", "34N", IfcLengthUnit.Metre, false)]
    public void Merge_MatchesOnlyProjectionMetadataEstablishedByTheNamedCrs(
        string name, string? projection, string zone, IfcLengthUnit unit, bool compatible)
    {
        var model = LocalModel();
        var crs = model.MapConversion!.TargetCrs;
        crs.Name = name;
        crs.MapUnit = IfcLengthUnit.Metre;
        crs.MapProjection = crs.MapZone = null;
        string plainStep = model.ToStepString();
        var first = Open(plainStep);
        Assert.Null(first.MapConversion!.TargetCrs.MapProjection);
        Assert.Null(first.MapConversion.TargetCrs.MapZone);
        crs.MapProjection = projection;
        crs.MapZone = zone;
        crs.MapUnit = unit;
        var second = Open(model.ToStepString());

        foreach (var inputs in new[] { new[] { first, second }, new[] { second, first } })
        {
            if (!compatible)
            {
                Assert.Throws<InvalidOperationException>(() => IfcPatch.Merge(inputs));
                continue;
            }

            string saved = IfcPatch.Merge(inputs).ToStepString();
            var reopened = Open(saved);
            var expectedCrs = inputs[0].MapConversion!.TargetCrs;
            var actualCrs = reopened.MapConversion!.TargetCrs;
            Assert.Equal(expectedCrs.MapProjection, actualCrs.MapProjection);
            Assert.Equal(expectedCrs.MapZone, actualCrs.MapZone);
            Assert.Equal(IfcLengthUnit.Metre, actualCrs.MapUnit);
            Assert.Equal(2, reopened.AllElements.Count());
            var vertices = WallVertices(first);
            foreach (var wall in reopened.AllElements)
            {
                var actual = wall.GetEffectiveMesh()!.Vertices;
                Assert.Equal(vertices.Count, actual.Count);
                foreach (var vertex in vertices)
                {
                    var closest = actual.MinBy(v => (v - vertex).Length);
                    AssertPoint(vertex, closest);
                    AssertPoint(MapPoint(plainStep, vertex), MapPoint(saved, closest));
                }
            }
        }
    }

    [Fact]
    public void Merge_DoesNotEquateAPartialAxisWithAnExplicitDiagonal()
    {
        var first = Georeferenced();
        first.MapConversion!.XAxisAbscissa = null;
        first.MapConversion.XAxisOrdinate = 1;
        var second = Georeferenced();
        second.MapConversion!.XAxisAbscissa = 1;
        second.MapConversion.XAxisOrdinate = 1;
        var point = new IfcVector3(2, 0, 0);
        Assert.Equal(first.MapConversion.Eastings, MapPoint(first.ToStepString(), point).X);
        Assert.True(MapPoint(second.ToStepString(), point).X > second.MapConversion.Eastings + 1);
        Assert.Throws<InvalidOperationException>(() => IfcPatch.Merge([first, second]));
        Assert.Throws<InvalidOperationException>(() => IfcPatch.Merge([second, first]));
        Assert.Equal(2, IfcPatch.Merge([first, Open(first.ToStepString())]).AllElements.Count());
    }

    [Theory]
    [InlineData(null, null, 1.0, 0.0)]
    [InlineData(1.0, 1.0, 0.70710678118654757, 0.70710678118654757)]
    [InlineData(null, 2.0, 0.0, 1.0)]
    public void Merge_AcceptsTheSameMapOperationWrittenDifferently(double? x, double? y, double otherX, double otherY)
    {
        var first = LocalModel();
        (first.MapConversion!.XAxisAbscissa, first.MapConversion.XAxisOrdinate, first.MapConversion.Scale) = (x, y, null);
        var second = LocalModel();
        (second.MapConversion!.XAxisAbscissa, second.MapConversion.XAxisOrdinate, second.MapConversion.Scale) = (otherX, otherY, 1);
        second.MapConversion.Eastings += 1e-9;
        Assert.Equal(2, IfcPatch.Merge([first, second]).AllElements.Count());
        Assert.Equal(2, IfcPatch.Merge([second, first]).AllElements.Count());

        second.MapConversion.Eastings += 1e-4;
        Assert.Throws<InvalidOperationException>(() => IfcPatch.Merge([first, second]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merge_AFileWithoutStoreysTakesRealStoreyPlacementAndElevation(bool elevationOmitted)
    {
        var model = LocalModel();
        string step = model.ToStepString();
        IfcModel Storeyless(double siteX) => Open(WithoutStorey(MakeWallPlacementAbsolute(WithLocalDatum(step, "IFCSITE", siteX))));
        Assert.Equal("Level 1", Assert.Single(Storeyless(25).Storeys).Name);
        var storey = Assert.Single(model.Storeys);
        storey.Name = "Level 1";
        storey.Elevation = 3;
        storey.ElevationOmitted = elevationOmitted;
        string realStep = WithLocalDatum(model.ToStepString(), "IFCBUILDINGSTOREY", 40)
            .Replace("#9051=IFCCARTESIANPOINT((40.,0.,0.));", "#9051=IFCCARTESIANPOINT((40.,0.,3.));", StringComparison.Ordinal);
        var real = Open(MakeWallPlacementAbsolute(realStep));

        Assert.Single(IfcPatch.Merge([Storeyless(25), Storeyless(125)]).Storeys);
        foreach (var merged in new[]
        {
            IfcPatch.Merge([Storeyless(25), Storeyless(125), real]),
            IfcPatch.Merge([real, Storeyless(25), Storeyless(125)]),
        })
        {
            Assert.Single(merged.Storeys);
            string saved = merged.ToStepString();
            for (int i = 0; i < 2; i++)
            {
                var file = Read(saved);
                Assert.Equal(elevationOmitted ? null : 3.0, Assert.Single(file.OfType("IFCBUILDINGSTOREY")).GetReal(9));
                AssertPoint(new IfcVector3(40, 0, 3), PlacementOrigin(file, "IFCBUILDINGSTOREY"));
                var reopened = Open(saved);
                Assert.Equal(3, reopened.AllElements.Count());
                Assert.All(reopened.AllElements, element => AssertPoint(Bounds(real).Max, element.GetEffectiveMesh()!.BoundingBox.Max));
                saved = reopened.ToStepString();
            }
        }
    }

    [Fact]
    public void Merge_AStoreylessFileDoesNotJoinStoreysOfDifferentPlacements()
    {
        var model = LocalModel();
        var storeyless = Open(WithoutStorey(model.ToStepString()));
        Assert.Single(model.Storeys).Name = "Level 1";
        IfcModel Real(double x) => Open(MakeWallPlacementAbsolute(WithLocalDatum(model.ToStepString(), "IFCBUILDINGSTOREY", x)));

        Assert.Equal(2, IfcPatch.Merge([storeyless, Real(40), Real(80)]).Storeys.Count);
    }

    [Fact]
    public void Merge_CoalescesStoreysWhoseSameFrameIsSplitDifferently()
    {
        string step = LocalModel().ToStepString();
        string split = WithLocalDatum(step, "IFCSITE", 0.1).Replace("#905", "#906", StringComparison.Ordinal);
        var first = Open(MakeWallPlacementAbsolute(WithLocalDatum(split, "IFCBUILDINGSTOREY", 0.2)));
        var second = Open(MakeWallPlacementAbsolute(WithLocalDatum(step, "IFCSITE", 0.3)));

        Assert.Single(IfcPatch.Merge([first, second]).Storeys);
        Assert.Single(IfcPatch.Merge([second, first]).Storeys);
    }

    [Fact]
    public void Save_AcceptsARotatedSiteAtAZonePrefixedEasting()
    {
        var model = LocalModel();
        model.MapConversion!.Eastings = model.MapConversion.Northings = model.MapConversion.OrthogonalHeight = 0;
        string step = model.ToStepString();
        for (int i = 0; i < 200; i++)
        {
            var imported = Open(MakeWallPlacementAbsolute(
                WithLocalDatum(step, "IFCSITE", 32_500_000 + i * 1373.137, 5_500_000 + i * 731.773, yaw: true)));
            var expected = Bounds(imported).Max;
            var actual = Bounds(Open(imported.ToStepString())).Max;
            Assert.True((expected - actual).Length < 1e-6, $"site {i} moved the wall from {expected} to {actual}");
        }
    }

    private static IfcModel LocalModel()
    {
        var model = Georeferenced();
        model.LengthUnit = IfcLengthUnit.Metre;
        model.MapConversion!.Eastings = 458000;
        model.MapConversion.XAxisAbscissa = model.MapConversion.XAxisOrdinate = model.MapConversion.Scale = null;
        return model;
    }

    private static string WithoutStorey(string step)
    {
        var file = Read(step);
        int storey = Assert.Single(file.OfType("IFCBUILDINGSTOREY")).Id;
        foreach (var relation in file.OfType("IFCRELAGGREGATES").Where(rel => rel.GetRefList(5).Contains(storey))
            .Concat(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE")).Concat(file.OfType("IFCBUILDINGSTOREY")).ToArray())
        {
            string line = $"#{relation.Id}={relation.Type}({relation.RawArgs});";
            Assert.Contains(line, step, StringComparison.Ordinal);
            step = step.Replace(line, "", StringComparison.Ordinal);
        }
        return step;
    }

    private static string Append(string step, string records) =>
        step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), records + "\n");

    private static string ReplaceEntity(string step, StepEntity entity, string[] args) =>
        step.Replace($"#{entity.Id}={entity.Type}({entity.RawArgs});",
            $"#{entity.Id}={entity.Type}({string.Join(',', args)});", StringComparison.Ordinal);

    private static IfcVector3 Centre(IfcModel model)
    {
        var bounds = Bounds(model);
        return (bounds.Min + bounds.Max) * 0.5;
    }

    private static IfcBoundingBox Bounds(IfcModel model) =>
        Assert.Single(model.AllElements).GetEffectiveMesh()!.BoundingBox;

    private static void AssertPoint(IfcVector3 expected, IfcVector3 actual)
    {
        Assert.Equal(expected.X, actual.X, 8);
        Assert.Equal(expected.Y, actual.Y, 8);
        Assert.Equal(expected.Z, actual.Z, 8);
    }

    private static IfcVector3 SpatialDatum(string step, string type)
    {
        var file = Read(step);
        return MapPlacementPoint(file, PlacementOrigin(file, type));
    }

    private static IfcVector3 PlacementOrigin(StepFile file, string type) =>
        PlacementOrigin(file, Assert.Single(file.OfType(type), entity => entity.GetString(2) != "Unplaced port"));

    private static IfcVector3 PlacementOrigin(StepFile file, StepEntity spatial)
    {
        var point = IfcVector3.Zero;
        for (int? id = spatial.GetRef(5); id.HasValue;)
        {
            var placement = file.Find(id)!;
            var frame = ReadFrame(file, placement.GetRef(1));
            point = frame.Origin + frame.X * point.X + frame.Y * point.Y + frame.Z * point.Z;
            id = placement.GetRef(0);
        }
        return point;
    }

    private static IfcTransform ReadFrame(StepFile file, int? id)
    {
        var axis = file.Find(id)!;
        IfcVector3 Vector(int? vectorId, IfcVector3 fallback)
        {
            if (file.Find(vectorId) is not { } entity) return fallback;
            var v = StepEntity.ParseArguments(entity.Arguments[0][1..^1]);
            return new IfcVector3(double.Parse(v[0], System.Globalization.CultureInfo.InvariantCulture),
                double.Parse(v[1], System.Globalization.CultureInfo.InvariantCulture),
                double.Parse(v[2], System.Globalization.CultureInfo.InvariantCulture));
        }
        var x = Vector(axis.GetRef(2), IfcVector3.UnitX).Normalized();
        var z = Vector(axis.GetRef(1), IfcVector3.UnitZ).Normalized();
        return new IfcTransform(x, IfcVector3.Cross(z, x), z, Vector(axis.GetRef(0), IfcVector3.Zero));
    }

    // Use the geometry convention only to recover the point in IFC placement coordinates.
    private static IfcVector3 MapPoint(string step, IfcVector3 world)
    {
        var file = Read(step);
        var frame = OperationFrame(file, Assert.Single(file.OfType("IFCMAPCONVERSION")));
        return MapPlacementPoint(file, RelativePoint(frame, world));
    }

    // A point resolved from STEP placements is still relative to the project origin, not the WCS.
    private static IfcVector3 MapPlacementPoint(StepFile file, IfcVector3 point)
    {
        var op = Assert.Single(file.OfType("IFCMAPCONVERSION"));
        return ApplyMap(op, RelativePoint(OperationFrame(file, op), point));
    }

    private static IfcTransform OperationFrame(StepFile file, StepEntity op)
    {
        var context = file.Find(op.GetRef(0))!;
        return ReadFrame(file, context.GetRef(4));
    }

    private static IfcVector3 RelativePoint(IfcTransform frame, IfcVector3 point)
    {
        var translated = point - frame.Origin;
        return new IfcVector3(IfcVector3.Dot(translated, frame.X),
            IfcVector3.Dot(translated, frame.Y), IfcVector3.Dot(translated, frame.Z));
    }

    private static IfcVector3 ApplyMap(StepEntity op, IfcVector3 local)
    {
        double scale = op.GetReal(7) ?? 1;
        var (x, y, z) = (scale * local.X, scale * local.Y, scale * local.Z);
        double? ordinate = op.GetReal(6);
        var direction = new IfcVector3(op.GetReal(5) ?? (ordinate is null ? 1 : 0), ordinate ?? 0, 0).Normalized();
        return new IfcVector3(op.GetReal(2)!.Value + direction.X * x - direction.Y * y,
            op.GetReal(3)!.Value + direction.Y * x + direction.X * y, op.GetReal(4)!.Value + z);
    }
}
