using System.Globalization;
using System.Text;
using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

/// <summary>Builds the entity lines of a synthetic STEP body, numbering them from #100.</summary>
internal sealed class StepBody
{
    private readonly StringBuilder _text = new();
    private int _next = 100;

    public int Add(string entity)
    {
        int id = _next++;
        _text.Append('#').Append(id).Append('=').Append(entity).Append(";\n");
        return id;
    }

    public int Point(double x, double y, double z) => Add($"IFCCARTESIANPOINT(({Real(x)},{Real(y)},{Real(z)}))");

    public int Point(double x, double y) => Add($"IFCCARTESIANPOINT(({Real(x)},{Real(y)}))");

    public int Direction(double x, double y, double z) => Add($"IFCDIRECTION(({Real(x)},{Real(y)},{Real(z)}))");

    /// <summary>An IfcAxis2Placement3D at <paramref name="origin"/> with the given axis and a valid reference direction.</summary>
    public int Axis(IfcVector3 origin, IfcVector3 axis)
    {
        var reference = Math.Abs(axis.X) > 0.9 ? IfcVector3.UnitY : IfcVector3.UnitX;
        return Add($"IFCAXIS2PLACEMENT3D(#{Point(origin.X, origin.Y, origin.Z)},#{Direction(axis.X, axis.Y, axis.Z)},#{Direction(reference.X, reference.Y, reference.Z)})");
    }

    public override string ToString() => _text.ToString();

    public static string Real(double value)
    {
        string text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.AsSpan().IndexOfAny('.', 'E') >= 0 ? text : text + ".";
    }
}

/// <summary>Opens a one-element IFC file whose body representation holds the given items.</summary>
internal static class GeometryItemFile
{
    public static IfcModel Open(string schema, StepBody body, string representationType, params int[] items) =>
        OpenWithFallback(schema, body, representationType, null, items);

    public static IfcModel OpenWithFallback(string schema, StepBody body, string representationType, int? fallback, params int[] items)
        => OpenCore(schema, body, representationType, fallback, 6, items);

    public static IfcModel OpenPlaced(string schema, StepBody body, string representationType, int placement, params int[] items)
        => OpenCore(schema, body, representationType, null, placement, items);

    /// <summary>Opens the item with a product placement that is itself an IfcLocalPlacement chain in <paramref name="body"/>.</summary>
    public static IfcModel OpenWithPlacementChain(string schema, StepBody body, string representationType, int localPlacement, params int[] items)
        => OpenCore(schema, body, representationType, null, 6, items, localPlacement: localPlacement);

    public static IfcModel OpenWithDegreeUnit(string schema, StepBody body, string representationType, params int[] items)
        => OpenCore(schema, body, representationType, null, 6, items, useDegrees: true);

    private static IfcModel OpenCore(string schema, StepBody body, string representationType, int? fallback, int placement, int[] items, bool useDegrees = false, int? localPlacement = null)
    {
        string angleUnits = useDegrees ? """
            #12=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #13=IFCMEASUREWITHUNIT(IFCPLANEANGLEMEASURE(0.017453292519943295),#4);
            #14=IFCCONVERSIONBASEDUNIT(#12,.PLANEANGLEUNIT.,'DEGREE',#13);
            """ : "";
        string ifc = $$"""
            ISO-10303-21;
            HEADER;
            FILE_SCHEMA(('{{schema}}'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Geometry items',$,$,$,$,(#7),#2);
            #2=IFCUNITASSIGNMENT((#3,#{{(useDegrees ? 14 : 4)}}));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);
            #5=IFCCARTESIANPOINT((0.,0.,0.));
            #6=IFCAXIS2PLACEMENT3D(#5,$,$);
            #7=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#6,$);
            #8=IFCLOCALPLACEMENT($,#{{placement}});
            #9=IFCSHAPEREPRESENTATION(#7,'Body','{{representationType}}',({{string.Join(",", items.Select(id => "#" + id))}}));
            #10=IFCPRODUCTDEFINITIONSHAPE($,$,(#9{{(fallback is int id ? $",#{id}" : "")}}));
            #11=IFCBUILDINGELEMENTPROXY('1YvctVUKr0kugbFTf53O9L',$,'Item',$,$,#{{(localPlacement ?? 8)}},#10,$,$);
            {{angleUnits}}
            {{body}}
            ENDSEC;
            END-ISO-10303-21;
            """;
        return IfcModel.Open(new StringReader(ifc));
    }

    public static IfcMesh? Mesh(IfcModel model) => Assert.Single(model.AllElements).Mesh;

    public static double Volume(IfcMesh mesh) => IfcQuantityCalculator.ComputeMeshVolume(mesh);

    /// <summary>Signed volume of the triangles whose centroid satisfies <paramref name="include"/>; positive for outward normals.</summary>
    public static double SignedVolume(IfcMesh mesh, Func<IfcVector3, bool>? include = null)
    {
        double sum = 0;
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            if (include is null || include((a + b + c) * (1.0 / 3.0))) sum += IfcVector3.Dot(a, IfcVector3.Cross(b, c)) / 6.0;
        }
        return sum;
    }

    /// <summary>Every edge is shared by exactly two triangles that traverse it in opposite directions.</summary>
    public static void AssertClosed(IfcMesh mesh)
    {
        var edges = new Dictionary<(int, int), (int Count, int Balance)>();
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
            Add(a, b);
            Add(b, c);
            Add(c, a);
        }
        Assert.All(edges.Values, edge => Assert.Equal((2, 0), edge));

        void Add(int a, int b)
        {
            var key = a < b ? (a, b) : (b, a);
            var (count, balance) = edges.GetValueOrDefault(key);
            edges[key] = (count + 1, balance + (a < b ? 1 : -1));
        }
    }

    public static void AssertBox(IfcMesh mesh, IfcVector3 min, IfcVector3 max, double tolerance = 1e-9)
    {
        Assert.True((mesh.BoundingBox.Min - min).Length < tolerance, $"Min: {mesh.BoundingBox.Min}, expected {min}");
        Assert.True((mesh.BoundingBox.Max - max).Length < tolerance, $"Max: {mesh.BoundingBox.Max}, expected {max}");
    }
}
