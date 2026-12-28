using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    /// <summary>GlobalId of the IfcProject, kept from the file that was opened; a new one is written when unset or invalid.</summary>
    public string? ProjectGlobalId { get; set; }

    /// <summary>IfcProject.Description.</summary>
    public string? ProjectDescription { get; set; }

    /// <summary>IfcProject.LongName.</summary>
    public string? ProjectLongName { get; set; }

    /// <summary>IfcProject.Phase, the current phase of the project.</summary>
    public string? ProjectPhase { get; set; }

    /// <summary>Name of the IfcSite.</summary>
    public string SiteName { get; set; } = "Site";

    /// <summary>GlobalId of the IfcSite, kept from the file that was opened; a new one is written when unset or invalid.</summary>
    public string? SiteGlobalId { get; set; }

    /// <summary>IfcSite.Description.</summary>
    public string? SiteDescription { get; set; }

    /// <summary>IfcSite.LongName.</summary>
    public string? SiteLongName { get; set; }

    /// <summary>
    /// IfcSite.RefLatitude as degrees, minutes, seconds and optionally millionths of a second, all with the same sign.
    /// A value that IfcCompoundPlaneAngleMeasure does not allow is not written.
    /// </summary>
    public IReadOnlyList<int>? SiteRefLatitude { get; set; }

    /// <summary>IfcSite.RefLongitude, in the form of <see cref="SiteRefLatitude"/>.</summary>
    public IReadOnlyList<int>? SiteRefLongitude { get; set; }

    /// <summary>IfcSite.RefElevation, the site's height above sea level, in <see cref="LengthUnit"/>.</summary>
    public double? SiteRefElevation { get; set; }

    /// <summary>IfcSite.LandTitleNumber.</summary>
    public string? SiteLandTitleNumber { get; set; }

    /// <summary>GlobalId of the IfcBuilding, kept from the file that was opened; a new one is written when unset or invalid.</summary>
    public string? BuildingGlobalId { get; set; }

    /// <summary>IfcBuilding.Description.</summary>
    public string? BuildingDescription { get; set; }

    /// <summary>IfcBuilding.LongName.</summary>
    public string? BuildingLongName { get; set; }

    /// <summary>IfcBuilding.ElevationOfRefHeight, in <see cref="LengthUnit"/>.</summary>
    public double? BuildingElevationOfRefHeight { get; set; }

    /// <summary>IfcBuilding.ElevationOfTerrain, in <see cref="LengthUnit"/>.</summary>
    public double? BuildingElevationOfTerrain { get; set; }

    // Null means the source site frame cannot be written without changing its geographic reference.
    internal IfcVector3? SiteOrigin { get; set; } = IfcVector3.Zero;

    // Reads the first project, site and building of the file. Elevations are converted to the model's length unit as
    // storey elevations are.
    private static void ReadSpatialContext(IfcModel model, StepFile step, StepEntity? project, double geometryScale)
    {
        if (project is not null)
        {
            model.ProjectGlobalId = project.GetString(0);
            model.ProjectDescription = project.GetString(3);
            model.ProjectLongName = project.GetString(5);
            model.ProjectPhase = project.GetString(6);
        }

        if (step.IndexedOfType("IFCSITE").FirstOrDefault() is { } site)
        {
            model.SiteOrigin = ReadSiteOrigin(step, site, geometryScale);
            model.SiteGlobalId = site.GetString(0);
            model.SiteName = site.GetString(2) ?? model.SiteName;
            model.SiteDescription = site.GetString(3);
            model.SiteLongName = site.GetString(7);
            model.SiteRefLatitude = ReadCompoundPlaneAngle(site.GetRaw(9));
            model.SiteRefLongitude = ReadCompoundPlaneAngle(site.GetRaw(10));
            model.SiteRefElevation = site.GetReal(11) * geometryScale;
            model.SiteLandTitleNumber = site.GetString(12);
        }

        if (step.IndexedOfType("IFCBUILDING").FirstOrDefault() is { } building)
        {
            model.BuildingGlobalId = building.GetString(0);
            model.BuildingDescription = building.GetString(3);
            model.BuildingLongName = building.GetString(7);
            model.BuildingElevationOfRefHeight = building.GetReal(9) * geometryScale;
            model.BuildingElevationOfTerrain = building.GetReal(10) * geometryScale;
        }
    }

    private static IfcVector3? ReadSiteOrigin(StepFile step, StepEntity site, double geometryScale)
    {
        // The geometry writer uses a world-aligned frame. Preserve a translation by putting the
        // inverse translation on the building, without moving any of the already placed bodies.
        if (FindModelGeometricContext(step) is { } context && ReadTranslation(context.GetRef(4)) != IfcVector3.Zero)
            return null;
        if (site.GetToken(5).SequenceEqual("$")) return IfcVector3.Zero;
        if (step.Find(site.GetRef(5)) is not { Type: "IFCLOCALPLACEMENT" } placement || !placement.GetToken(0).SequenceEqual("$"))
            return null;
        if (ReadTranslation(placement.GetRef(1)) is not { } translation) return null;
        var origin = translation * geometryScale;
        return double.IsFinite(origin.X) && double.IsFinite(origin.Y) && double.IsFinite(origin.Z) ? origin : null;

        IfcVector3? ReadTranslation(int? axisId)
        {
            if (step.Find(axisId) is not { Type: "IFCAXIS2PLACEMENT3D" } axis ||
                !HasDefaultDirection(axis, 1, IfcVector3.UnitZ) || !HasDefaultDirection(axis, 2, IfcVector3.UnitX)) return null;
            return ReadTriple(axis.GetRef(0), "IFCCARTESIANPOINT");
        }

        bool HasDefaultDirection(StepEntity axis, int slot, IfcVector3 expected) => axis.GetToken(slot).SequenceEqual("$") ||
            (ReadTriple(axis.GetRef(slot), "IFCDIRECTION") is { } direction && NormalizeDirection(direction) == expected);

        IfcVector3? ReadTriple(int? id, string type)
        {
            if (step.Find(id) is not { } entity || entity.Type != type ||
                entity.GetRaw(0) is not { Length: >= 2 } raw || raw[0] != '(' || raw[^1] != ')') return null;
            var parts = StepEntity.ParseArguments(raw[1..^1]);
            return parts.Count == 3 && TryFiniteReal(parts[0], out double x) && TryFiniteReal(parts[1], out double y) &&
                TryFiniteReal(parts[2], out double z) ? new IfcVector3(x, y, z) : null;
        }
    }

    private static bool TryFiniteReal(ReadOnlySpan<char> token, out double value) =>
        double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static System.Collections.ObjectModel.ReadOnlyCollection<int>? ReadCompoundPlaneAngle(string? raw)
    {
        if (raw is not { Length: >= 2 } || raw[0] != '(' || raw[^1] != ')') return null;
        var parts = StepEntity.ParseArguments(raw[1..^1]);
        var values = new List<int>(parts.Count);
        foreach (string part in parts)
        {
            if (!int.TryParse(StepWriter.TrimSeparators(part), System.Globalization.NumberStyles.AllowLeadingSign,
                    System.Globalization.CultureInfo.InvariantCulture, out int value)) return null;
            values.Add(value);
        }
        return IsCompoundPlaneAngle(values) ? values.AsReadOnly() : null;
    }

    // IfcCompoundPlaneAngleMeasure in IFC2X3 and IFC4: three or four components with one sign, minutes and seconds
    // below 60, millionths of a second below a million, and degrees within ±360 (IFC2X3 WR1)
    private static bool IsCompoundPlaneAngle(IReadOnlyList<int>? value) =>
        value is { Count: 3 or 4 }
        && Math.Abs((long)value[0]) <= 360 && Math.Abs((long)value[1]) < 60 && Math.Abs((long)value[2]) < 60
        && (value.Count == 3 || Math.Abs((long)value[3]) < 1_000_000)
        && (value.All(component => component >= 0) || value.All(component => component <= 0));

    private static string WriteCompoundPlaneAngle(IReadOnlyList<int>? value) =>
        IsCompoundPlaneAngle(value)
            ? StepWriter.List(value!.Select(component => component.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            : "$";

    private static string WriteOptionalLength(double? value) =>
        value is double length && double.IsFinite(length) ? StepWriter.Real(length) : "$";

    // The GlobalIds of the project, site and building, each kept when it is a valid IFC GUID unlike the ones before it
    private (string Project, string Site, string Building) SpatialContextGuids()
    {
        string Pick(string? kept, params string[] taken) =>
            kept is not null && IfcGuid.Parse(kept) is not null && !taken.Contains(kept, StringComparer.Ordinal) ? kept : IfcGuid.NewGuid();
        string project = Pick(ProjectGlobalId);
        string site = Pick(SiteGlobalId, project);
        return (project, site, Pick(BuildingGlobalId, project, site));
    }
}
