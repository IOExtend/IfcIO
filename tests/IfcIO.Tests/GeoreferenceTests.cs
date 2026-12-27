using IfcIO.Core;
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
        string step = Georeferenced(IfcSchema.Ifc2x3).ToStepString();
        Assert.DoesNotContain("IFCMAPCONVERSION", step, StringComparison.Ordinal);
        Assert.DoesNotContain("IFCPROJECTEDCRS", step, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(double.NaN, 0.99, 0.01, 1.0)]
    [InlineData(458000.0, 0.0, 0.0, 1.0)]
    [InlineData(458000.0, 0.99, 0.01, 0.0)]
    [InlineData(458000.0, double.PositiveInfinity, 0.01, 1.0)]
    public void Save_LeavesOutAMapConversionThatCannotBeWritten(double eastings, double abscissa, double ordinate, double scale)
    {
        var model = Georeferenced();
        model.MapConversion!.Eastings = eastings;
        model.MapConversion.XAxisAbscissa = abscissa;
        model.MapConversion.XAxisOrdinate = ordinate;
        model.MapConversion.Scale = scale;
        Assert.DoesNotContain("IFCMAPCONVERSION", model.ToStepString(), StringComparison.Ordinal);
    }

    // A map unit that IfcIO has no IfcLengthUnit for is converted to metres; map coordinates without a map unit are in the
    // project unit, and follow it when it is converted to metres
    [Theory]
    [InlineData(true, false, 4580.00125, IfcLengthUnit.Metre)]
    [InlineData(false, true, 4580.00125, null)]
    [InlineData(false, false, 458000.125, null)]
    public void Open_ConvertsMapCoordinatesInOtherUnits(bool centimetreMapUnit, bool centimetreProject, double eastings, IfcLengthUnit? mapUnit)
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
        Assert.Equal(eastings, conversion.Eastings, 9);
        Assert.Equal(mapUnit, conversion.TargetCrs.MapUnit);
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

    [Fact]
    public void ExtractAndMerge_KeepTheMapConversionOfTheSourceOrFirstModel()
    {
        var source = Open(Georeferenced().ToStepString());
        AssertSame(source.MapConversion!, Open(IfcPatch.Extract(source, _ => true).ToStepString()).MapConversion);
        AssertSame(source.MapConversion!, Open(IfcPatch.Merge([source, IfcModel.Create("Other")]).ToStepString()).MapConversion);
        Assert.Null(IfcPatch.Merge([IfcModel.Create("Other"), source]).MapConversion);
    }
}
