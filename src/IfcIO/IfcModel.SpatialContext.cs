using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;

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

    private const string DefaultSiteName = "Site";

    /// <summary>Name of the IfcSite.</summary>
    public string SiteName { get; set; } = DefaultSiteName;

    /// <summary>GlobalId of the IfcSite, kept from the file that was opened; a new one is written when unset or invalid.</summary>
    public string? SiteGlobalId { get; set; }

    /// <summary>IfcSite.Description.</summary>
    public string? SiteDescription { get; set; }

    /// <summary>IfcSite.LongName.</summary>
    public string? SiteLongName { get; set; }

    private (IReadOnlyList<int>? Value, IfcSchema Schema) _siteLatitude;
    private (IReadOnlyList<int>? Value, IfcSchema Schema) _siteLongitude;

    /// <summary>
    /// IfcSite.RefLatitude as degrees, minutes, seconds and optionally millionths of a second.
    /// The value uses the schema active when it was read or set, and is converted when writing another schema.
    /// </summary>
    public IReadOnlyList<int>? SiteRefLatitude
    {
        get => _siteLatitude.Value;
        set => _siteLatitude = (value, Schema);
    }

    /// <summary>IfcSite.RefLongitude, as in <see cref="SiteRefLatitude"/>; positive is west in IFC2x3 and east in IFC4.</summary>
    public IReadOnlyList<int>? SiteRefLongitude
    {
        get => _siteLongitude.Value;
        set => _siteLongitude = (value, Schema);
    }

    internal void CopySiteAnglesFrom(IfcModel source)
    {
        _siteLatitude = source._siteLatitude;
        _siteLongitude = source._siteLongitude;
    }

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
    internal IfcVector3? ModelTrueNorth { get; set; }
    internal bool ModelTrueNorthUnavailable { get; set; }
    internal bool HasModelMapConversion { get; set; }
    internal bool IncompatibleMergedGeography { get; set; }
    internal bool BuildingDatumAtZero { get; set; } = true;
    // No site is above the building in the opened file.
    internal bool BuildingOutsideSite { get; set; }
    internal bool SiteOmitted { get; set; }

    private IfcElement? _siteTerrain;
    private HashSet<IfcElement>? _siteContents;
    private HashSet<IfcElement>? _buildingContents;
    // Only members with no direct container are linked to their host.
    private Dictionary<IfcElement, IfcElement>? _containmentParents;

    internal bool WritesSite => !SiteOmitted || SiteGlobalId is not null || SiteName != DefaultSiteName ||
        SiteDescription is not null || SiteLongName is not null || SiteLandTitleNumber is not null ||
        SiteRefLatitude is not null || SiteRefLongitude is not null || SiteRefElevation.HasValue || _siteContents is { Count: > 0 };

    private bool SharesSiteIdentity(IfcElement element) => ReferenceEquals(element, _siteTerrain) &&
        element.GlobalId is { } guid && guid == SiteGlobalId && IfcGuid.Parse(guid) is not null;

    internal void SetImportedFallbackContainment(IfcElement element)
    {
        element.HasImportedFallbackContainment = true;
        element.ImportedContainmentModel = this;
    }

    internal void CopySiteMembership(IfcModel source, IfcElement original, IfcElement clone, bool retainTerrainIdentity = true)
    {
        if (retainTerrainIdentity && ReferenceEquals(original, source._siteTerrain)) _siteTerrain = clone;
        if (source._siteContents?.Contains(original) == true && WritesSite) AddSiteContent(clone);
        if (source._buildingContents?.Contains(original) == true) AddBuildingContent(clone);
    }

    private void AddSiteContent(IfcElement element)
    {
        (_siteContents ??= new HashSet<IfcElement>(ReferenceEqualityComparer.Instance)).Add(element);
        element.ImportedContainmentModel = this;
    }

    private void AddBuildingContent(IfcElement element)
    {
        (_buildingContents ??= new HashSet<IfcElement>(ReferenceEqualityComparer.Instance)).Add(element);
        element.ImportedContainmentModel = this;
    }

    private void AddInheritedContainment(IfcElement child, IfcElement parent)
    {
        if (!(_containmentParents ??= new Dictionary<IfcElement, IfcElement>(ReferenceEqualityComparer.Instance)).TryAdd(child, parent)) return;
        child.ImportedContainmentModel = this;
        parent.ImportedContainmentModel = this;
    }

    internal void CopyInheritedContainment(IfcModel source, Dictionary<IfcElement, IfcElement> copies)
    {
        if (source._containmentParents is null) return;
        foreach (var (child, parent) in source._containmentParents)
            if (copies.TryGetValue(child, out var childCopy) && copies.TryGetValue(parent, out var parentCopy))
                AddInheritedContainment(childCopy, parentCopy);
    }

    internal void RehomeSpatialFallback()
    {
        if (!(_siteContents is { Count: > 0 } || _buildingContents is { Count: > 0 })) return;
        var first = Storeys[0];
        foreach (var storey in Storeys.Skip(1))
            storey.Elements.RemoveAll(element =>
            {
                if (_siteContents?.Contains(element) != true && _buildingContents?.Contains(element) != true) return false;
                first.AddExistingElement(element);
                return true;
            });
    }

    internal bool TryMoveImportedElement(IfcBuildingStorey destination, IfcElement element)
    {
        if (!ReferenceEquals(element.ImportedContainmentModel, this) || !Storeys.Contains(destination)) return false;
        // Explicit assignment breaks inheritance from the parent; unassigned children follow this occurrence.
        element.HasImportedFallbackContainment = false;
        _containmentParents?.Remove(element);
        var moving = new HashSet<IfcElement>(ReferenceEqualityComparer.Instance) { element };
        if (_containmentParents is { Count: > 0 } parents)
        {
            var children = parents.ToLookup(pair => pair.Value, pair => pair.Key, ReferenceEqualityComparer.Instance);
            var pending = new Queue<IfcElement>();
            pending.Enqueue(element);
            while (pending.TryDequeue(out var parent))
                foreach (var child in children[parent])
                    if (moving.Add(child)) pending.Enqueue(child);
        }
        _siteContents?.ExceptWith(moving);
        _buildingContents?.ExceptWith(moving);
        var additions = new HashSet<IfcElement>(ReferenceEqualityComparer.Instance) { element };
        foreach (var storey in Storeys)
            if (!ReferenceEquals(storey, destination))
                storey.Elements.RemoveAll(candidate =>
                {
                    if (!moving.Contains(candidate)) return false;
                    additions.Add(candidate);
                    return true;
                });
        additions.ExceptWith(destination.Elements);
        AttachStorey(destination);
        foreach (var candidate in additions) destination.AddExistingElement(candidate);
        return true;
    }

    internal bool HasGeographicReference => SiteRefLatitude is not null || SiteRefLongitude is not null ||
        SiteRefElevation.HasValue || ModelTrueNorth.HasValue || ModelTrueNorthUnavailable || HasModelMapConversion;

    internal bool SharesGeographicFrame(IfcModel other) =>
        // Do not assert a common geographic frame for geometry merged across different length units.
        LengthUnit == other.LengthUnit && SiteOrigin is { } origin && other.SiteOrigin == origin &&
        !ModelTrueNorthUnavailable && !other.ModelTrueNorthUnavailable &&
        !HasModelMapConversion && !other.HasModelMapConversion &&
        NorthDirection(ModelTrueNorth) == NorthDirection(other.ModelTrueNorth) &&
        SiteRefElevation == other.SiteRefElevation &&
        SiteAngleMillionths(_siteLatitude, longitude: false) == SiteAngleMillionths(other._siteLatitude, longitude: false) &&
        SiteAngleMillionths(_siteLongitude, longitude: true) == SiteAngleMillionths(other._siteLongitude, longitude: true);

    private static IfcVector3? NorthDirection(IfcVector3? direction) =>
        direction is { } north ? NormalizeDirection(north) : IfcVector3.UnitY;

    // Reads the first project, site and building of the file. Elevations are converted to the model's length unit as
    // storey elevations are.
    private static (int? Site, int? Building) ReadSpatialContext(
        IfcModel model, StepFile step, StepEntity? project, StepEntity? context, double geometryScale)
    {
        static string? Text(StepEntity entity, int slot)
        {
            var token = entity.GetToken(slot);
            return token.IsEmpty ? null : StepEntity.DecodeString(token, entity.Revision);
        }

        double? Elevation(StepEntity entity, int slot) =>
            TryFiniteReal(entity.GetToken(slot), out double value) && double.IsFinite(value * geometryScale)
                ? value * geometryScale : null;

        if (project is not null)
        {
            model.ProjectGlobalId = Text(project, 0);
            model.ProjectName = Text(project, 2) ?? model.ProjectName;
            model.ProjectDescription = Text(project, 3);
            model.ProjectLongName = Text(project, 5);
            model.ProjectPhase = Text(project, 6);
        }

        int? worldAxis = context is null ? null : ReadPlacementRef(context, 4);
        var worldOrigin = context is null ? IfcVector3.Zero : ReadAlignedTranslation(step, worldAxis);
        model.HasModelMapConversion = context is not null && step.IndexedOfType("IFCMAPCONVERSION")
            .Any(conversion => ReadPlacementRef(conversion, 0) == context.Id);
        // With a coordinate operation, TrueNorth is informational. Grid north alone cannot establish
        // a geographic fallback bearing without knowing the projection and convergence at the site.
        if (context is not null && !model.HasModelMapConversion && !context.GetToken(5).SequenceEqual("$"))
        {
            // Some exporters write the 2D direction with a zero third ratio.
            int? northId = ReadPlacementRef(context, 5);
            var north = ReadSpatialRatios(step, northId, "IFCDIRECTION", 2) ??
                (ReadSpatialRatios(step, northId, "IFCDIRECTION", 3) is [_, _, 0.0] flat ? flat : null);
            if (worldOrigin.HasValue && north is not null && (north[0] != 0 || north[1] != 0))
                model.ModelTrueNorth = new IfcVector3(north[0], north[1], 0);
            else
                model.ModelTrueNorthUnavailable = true;
        }
        var building = step.IndexedOfType("IFCBUILDING").FirstOrDefault();
        var (site, buildingOutsideSite) = FindSpatialSite(step, building);
        model.BuildingOutsideSite = buildingOutsideSite;
        model.SiteOmitted = site is null && buildingOutsideSite;
        if (site is not null)
        {
            var scaled = worldOrigin is { } world ? ReadSiteOrigin(step, site, world, geometryScale) : null;
            model.SiteOrigin = scaled is { } origin && double.IsFinite(origin.X) && double.IsFinite(origin.Y) &&
                double.IsFinite(origin.Z) ? origin : null;
            model.SiteGlobalId = Text(site, 0);
            model.SiteName = Text(site, 2) ?? model.SiteName;
            model.SiteDescription = Text(site, 3);
            model.SiteLongName = Text(site, 7);
            model.SiteRefLatitude = ReadCompoundPlaneAngle(site.GetToken(9), model.Schema);
            model.SiteRefLongitude = ReadCompoundPlaneAngle(site.GetToken(10), model.Schema);
            model.SiteRefElevation = Elevation(site, 11);
            model.SiteLandTitleNumber = Text(site, 12);
        }

        if (building is not null)
        {
            model.BuildingDatumAtZero = worldOrigin is { } world &&
                HasDatumAtZero(step, building, worldAxis, world.Z, geometryScale, model.LengthUnit.MetresPerUnit());
            model.BuildingGlobalId = Text(building, 0);
            model.BuildingName = Text(building, 2) ?? model.BuildingName;
            model.BuildingDescription = Text(building, 3);
            model.BuildingLongName = Text(building, 7);
            model.BuildingElevationOfRefHeight = Elevation(building, 9);
            model.BuildingElevationOfTerrain = Elevation(building, 10);
        }
        return (site?.Id, building?.Id);
    }

    // The first site, unless the first building belongs to another one: then the outermost site above that building.
    private static (StepEntity? Site, bool BuildingOutsideSite) FindSpatialSite(StepFile step, StepEntity? building)
    {
        var sites = step.IndexedOfType("IFCSITE").ToList();
        if (building is null) return (sites.FirstOrDefault(), false);
        if (sites.Count == 0) return (null, true);

        var parents = new Dictionary<int, int>();
        foreach (var relation in step.IndexedOfType("IFCRELAGGREGATES"))
            if (ReadPlacementRef(relation, 4) is int parent)
                foreach (int child in relation.GetTokenRefList(5))
                    parents.TryAdd(child, parent);

        StepEntity? outermost = null;
        // Each step removes its link, so a cycle ends.
        for (int id = building.Id; parents.Remove(id, out int parentId); id = parentId)
        {
            if (parentId == sites[0].Id) return (sites[0], false);
            if (sites.Find(candidate => candidate.Id == parentId) is { } site) outermost = site;
        }
        return (outermost ?? sites[0], outermost is null);
    }

    private static IfcVector3? ReadSiteOrigin(StepFile step, StepEntity site, IfcVector3 world, double geometryScale)
    {
        // The writer uses world-aligned axes, so only upright frames can retain the geographic datum.
        // Compose in the geometry reader's parent-first order: a parent's yaw also rotates the child offset.
        var frame = IfcTransform.Scale(geometryScale).Multiply(IfcTransform.Translation(world));
        var chain = new List<IfcTransform>();
        var visited = new HashSet<int>();
        var placementToken = site.GetToken(5);
        while (!placementToken.SequenceEqual("$"))
        {
            if (step.Find(StepEntity.ParseRef(placementToken)) is not { Type: "IFCLOCALPLACEMENT" } placement ||
                !visited.Add(placement.Id) || ReadPlacementRef(placement, 1) is not int axisId ||
                ReadAlignedTranslation(step, axisId, turnedAboutZ: true) is null) return null;
            chain.Add(ParseAxis2Placement(step, axisId, preserveExplicitReference: true));
            placementToken = placement.GetToken(0);
        }
        for (int i = chain.Count - 1; i >= 0; i--)
            frame = frame.Multiply(chain[i]);
        return frame.Origin;
    }

    private static bool HasDatumAtZero(StepFile step, StepEntity building, int? worldAxis, double worldHeight,
        double geometryScale, double metresPerUnit)
    {
        // In upright frames the vertical coordinates simply add. Use their STEP decimals:
        // binary64 can both leave a false residual and round away a real difference.
        PropertyDecimal? exactWorld = worldAxis is int axis ? ExactPlacementHeight(step, axis) : default(PropertyDecimal);
        if (exactWorld is not { } height) return false;
        var offsets = new List<double>();
        var visited = new HashSet<int>();
        for (int? id = ReadPlacementRef(building, 5);;)
        {
            if (step.Find(id) is not { Type: "IFCLOCALPLACEMENT" } placement || !visited.Add(placement.Id) ||
                ReadPlacementRef(placement, 1) is not int axisId ||
                ReadAlignedTranslation(step, axisId, turnedAboutZ: true) is not { } offset ||
                ExactPlacementHeight(step, axisId) is not { } exactOffset || height.Add(exactOffset) is not { } sum) return false;
            height = sum;
            offsets.Add(offset.Z);
            if (placement.GetToken(0).SequenceEqual("$")) break;
            id = ReadPlacementRef(placement, 0);
        }

        if (!height.Significand.IsZero) return false;
        // Check where the reader actually placed the geometry. Allow sub-nanometre roundoff at zero,
        // but do not scale the tolerance by offsets that may individually be enormous.
        double modelHeight = worldHeight * geometryScale;
        for (int i = offsets.Count - 1; i >= 0; i--)
            modelHeight += offsets[i] * geometryScale;
        return Math.Abs(modelHeight * metresPerUnit) <= 1e-9;
    }

    private static PropertyDecimal? ExactPlacementHeight(StepFile step, int axisId)
    {
        // The placement and point have already been validated by ReadAlignedTranslation.
        var point = step.Find(ReadPlacementRef(step.Find(axisId)!, 0))!;
        var coordinates = StepEntity.ParseArguments(point.GetToken(0)[1..^1].ToString());
        var token = StepWriter.TrimSeparators(coordinates[2]);
        return IsPropertyReal(token, out _) || IsPropertyInteger(token) ? PropertyDecimal.Parse(token) : null;
    }

    private static IfcVector3? ReadAlignedTranslation(StepFile step, int? axisId, bool turnedAboutZ = false)
    {
        if (step.Find(axisId) is not { Type: "IFCAXIS2PLACEMENT3D" } axis) return null;
        if (!axis.GetToken(1).SequenceEqual("$") &&
            ReadTriple(ReadPlacementRef(axis, 1), "IFCDIRECTION") is not { X: 0, Y: 0, Z: > 0 }) return null;
        // With +Z established, IfcFirstProjAxis discards the reference direction's Z component.
        if (!axis.GetToken(2).SequenceEqual("$"))
        {
            if (ReadTriple(ReadPlacementRef(axis, 2), "IFCDIRECTION") is not { } reference) return null;
            if (turnedAboutZ ? reference.X == 0 && reference.Y == 0 : !(reference.X > 0 && reference.Y == 0)) return null;
        }
        return ReadTriple(ReadPlacementRef(axis, 0), "IFCCARTESIANPOINT");

        IfcVector3? ReadTriple(int? id, string type) => ReadSpatialRatios(step, id, type, 3) is { } ratios
            ? new IfcVector3(ratios[0], ratios[1], ratios[2]) : null;
    }

    private static double[]? ReadSpatialRatios(StepFile step, int? id, string type, int count)
    {
        if (step.Find(id) is not { } entity || entity.Type != type) return null;
        var raw = entity.GetToken(0);
        if (raw.Length < 2 || raw[0] != '(' || raw[^1] != ')') return null;
        var parts = StepEntity.ParseArguments(raw[1..^1].ToString());
        if (parts.Count != count) return null;
        var ratios = new double[count];
        for (int i = 0; i < count; i++)
            if (!TryFiniteReal(StepWriter.TrimSeparators(parts[i]), out ratios[i])) return null;
        return ratios;
    }

    private static int? ReadPlacementRef(StepEntity entity, int slot) => StepEntity.ParseRef(entity.GetToken(slot));

    private static bool TryFiniteReal(ReadOnlySpan<char> token, out double value) =>
        double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static System.Collections.ObjectModel.ReadOnlyCollection<int>? ReadCompoundPlaneAngle(ReadOnlySpan<char> raw, IfcSchema schema)
    {
        if (raw is not { Length: >= 2 } || raw[0] != '(' || raw[^1] != ')') return null;
        var parts = StepEntity.ParseArguments(raw[1..^1].ToString());
        var values = new List<int>(parts.Count);
        foreach (string part in parts)
        {
            if (!int.TryParse(StepWriter.TrimSeparators(part), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out int value)) return null;
            values.Add(value);
        }
        return IsCompoundPlaneAngle(values, schema) ? values.AsReadOnly() : null;
    }

    // IFC2X3 TC1 WR1–WR4 constrain only the first three components. IFC4 removes the degree
    // bound, excludes both minute and second endpoints, and includes the fourth in its rules.
    private static bool IsCompoundPlaneAngle(IReadOnlyList<int>? value, IfcSchema schema)
    {
        if (value is not { Count: 3 or 4 }) return false;
        bool legacy = schema == IfcSchema.Ifc2x3;
        int minimum = legacy ? -60 : -59;
        if ((legacy && value[0] is < -360 or >= 360) ||
            value[1] < minimum || value[1] >= 60 || value[2] < minimum || value[2] >= 60) return false;
        if (!legacy && value.Count == 4 && value[3] is <= -1_000_000 or >= 1_000_000) return false;
        var signed = legacy ? value.Take(3) : value;
        return signed.All(component => component >= 0) || signed.All(component => component <= 0);
    }

    private const long ArcSecond = 1_000_000;
    private const long ArcMinute = 60 * ArcSecond;
    private const long ArcDegree = 60 * ArcMinute;

    private static long? SiteAngleMillionths((IReadOnlyList<int>? Value, IfcSchema Schema) angle, bool longitude)
    {
        var (components, sourceSchema) = angle;
        if (components is null || !IsCompoundPlaneAngle(components, sourceSchema)) return null;
        // A common east-positive convention, with integer millionths so equivalent spellings agree exactly.
        long total = components[0] * ArcDegree + components[1] * ArcMinute + components[2] * ArcSecond;
        if (components.Count == 4) total += components[3];
        return longitude && sourceSchema == IfcSchema.Ifc2x3 ? -total : total;
    }

    private string WriteSiteAngle((IReadOnlyList<int>? Value, IfcSchema Schema) angle, bool longitude, List<string> saveWarnings)
    {
        var (components, sourceSchema) = angle;
        if (components is null || SiteAngleMillionths(angle, longitude) is not long total) return "$";
        if (sourceSchema != Schema)
        {
            if (longitude && Schema == IfcSchema.Ifc2x3) total = -total;

            long degrees = total / ArcDegree;
            if (degrees is >= int.MinValue and <= int.MaxValue)
            {
                int minutes = (int)(total % ArcDegree / ArcMinute);
                int seconds = (int)(total % ArcMinute / ArcSecond);
                components = components.Count == 4
                    ? [(int)degrees, minutes, seconds, (int)(total % ArcSecond)]
                    : [(int)degrees, minutes, seconds];
            }
            if (degrees is < int.MinValue or > int.MaxValue || !IsCompoundPlaneAngle(components, Schema))
            {
                saveWarnings.Add($"Omitted IfcSite.{(longitude ? "RefLongitude" : "RefLatitude")} because it cannot be represented in {Schema}.");
                return "$";
            }
        }
        return StepWriter.List(components.Select(component => component.ToString(CultureInfo.InvariantCulture)));
    }

    private static string WriteOptionalLength(double? value) =>
        value is double length && double.IsFinite(length) ? StepWriter.RealRoundTrip(length) : "$";

    // Keep authored spatial IDs in hierarchy order, after all explicitly assigned non-spatial IDs.
    private (string Project, string? Site, string Building) SpatialContextGuids(
        HashSet<string> used, HashSet<string> authoredTypes, List<string> saveWarnings, bool writeSite)
    {
        string Pick(string? authored, string entity)
        {
            if (authored is not null && IfcGuid.Parse(authored) is not null)
            {
                if (!authoredTypes.Contains(authored) && used.Add(authored)) return authored;
                saveWarnings.Add($"{entity}: written with a new GlobalId because another object has '{authored}'.");
            }
            string generated;
            do { generated = IfcGuid.NewGuid(); }
            while (generated == ProjectGlobalId || generated == SiteGlobalId || generated == BuildingGlobalId ||
                authoredTypes.Contains(generated) || !used.Add(generated));
            return generated;
        }

        return (Pick(ProjectGlobalId, "IfcProject"), writeSite ? Pick(SiteGlobalId, "IfcSite") : null, Pick(BuildingGlobalId, "IfcBuilding"));
    }
}
