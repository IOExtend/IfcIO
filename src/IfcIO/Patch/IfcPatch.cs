using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Query;
using IfcIO.Schema;

namespace IfcIO.Patch;

/// <summary>
/// Statistics report returned after running <see cref="IfcPatch.Purge"/>.
/// </summary>
public sealed record IfcPurgeStats
{
    public int RemovedPropertySets { get; init; }
    public int RemovedQuantitySets { get; init; }
    public int RemovedEmptyStoreys { get; init; }
}

/// <summary>
/// Provides powerful model repair, cleanup, coordinate shifting, extraction, and merging recipes
/// for Industry Foundation Classes (IFC) models, conforming to the IfcOpenShell `ifcpatch` recipe architecture.
/// </summary>
public static partial class IfcPatch
{
    /// <summary>
    /// Purges unreferenced, empty, or duplicate property sets, quantity sets, and empty building storeys.
    /// </summary>
    public static IfcPurgeStats Purge(IfcModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        int removedPsets = 0;
        int removedQtos = 0;
        int removedStoreys = 0;

        foreach (var element in model.AllElements)
        {
            // 1. Remove empty and duplicate property sets
            var seenPsets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = element.PropertySets.Count - 1; i >= 0; i--)
            {
                var pset = element.PropertySets[i];
                if (pset.Properties.Count == 0 || !seenPsets.Add(pset.Name))
                {
                    element.PropertySets.RemoveAt(i);
                    removedPsets++;
                }
            }

            // 2. Remove empty and duplicate quantity sets
            var seenQtos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = element.QuantitySets.Count - 1; i >= 0; i--)
            {
                var qto = element.QuantitySets[i];
                if (qto.Quantities.Count == 0 || !seenQtos.Add(qto.Name))
                {
                    element.QuantitySets.RemoveAt(i);
                    removedQtos++;
                }
            }
        }

        // 3. Remove storeys that have neither elements nor spaces
        for (int s = model.Storeys.Count - 1; s >= 0; s--)
        {
            var storey = model.Storeys[s];
            if (storey.Elements.Count == 0 && storey.Spaces.Count == 0)
            {
                model.Storeys.RemoveAt(s);
                removedStoreys++;
            }
        }

        return new IfcPurgeStats
        {
            RemovedPropertySets = removedPsets,
            RemovedQuantitySets = removedQtos,
            RemovedEmptyStoreys = removedStoreys,
        };
    }

    /// <summary>
    /// Offsets the bodies of all elements, spaces, openings and their fillings by a specified translation vector:
    /// their meshes and the extrusions, revolutions and Boolean operands that saving writes.
    /// The map conversion is unchanged, so georeferenced bodies also move on the map.
    /// </summary>
    /// <remarks>When a sweep cannot retain its geometry after translation, its body is moved as a mesh.</remarks>
    /// <exception cref="InvalidDataException">An extrusion, revolution or Boolean body cannot be moved without losing geometry. The model is left unchanged.</exception>
    public static void OffsetCoordinates(IfcModel model, IfcVector3 offset)
    {
        ArgumentNullException.ThrowIfNull(model);
        MoveBodies(model, offset, remeshRetainedBodies: false);
    }

    // Reset rebuilds stale displays from the moved bodies, not from their former placement.
    private static bool MoveBodies(IfcModel model, IfcVector3 offset, bool remeshRetainedBodies)
    {
        if (Math.Abs(offset.X) < 1e-9 && Math.Abs(offset.Y) < 1e-9 && Math.Abs(offset.Z) < 1e-9)
        {
            return false;
        }

        var translation = IfcTransform.Translation(offset);
        var bodies = new List<(IfcElement Element, IfcMesh? Mesh, IfcExtrudedAreaSolid? Solid,
            IfcRevolvedAreaSolid? Revolution, IfcBooleanResult? Boolean, IfcBooleanMeshFallback Fallback,
            bool CurrentDisplay, string? Warning)>();
        foreach (var element in ElementsWithBodies(model))
        {
            var mesh = element.Mesh;
            var solid = element.Solid?.Translated(offset);
            var revolution = element.RevolvedSolid?.Translated(offset);
            var boolean = element.BooleanResult?.Translated(offset);
            var fallback = element.BooleanMeshFallback;
            if (element.Solid is { } extrusion)
            {
                int segments = element.TakesPartInCut ? IfcGeometryScaling.BaseProfileSegments : IfcGeometryScaling.ConvertedSweepSegments;
                if (!IfcGeometryScaling.PreservesTranslatedExtrusion(extrusion, solid!, translation, segments, out var movedMesh))
                {
                    if (!IfcGeometryScaling.PreservesMovedShape(extrusion.ToMesh(segments), movedMesh))
                        throw new InvalidDataException($"Element '{element.Name}' has an extrusion that cannot be moved without losing geometry.");
                    // A lower-priority representation must not replace the moved mesh on save.
                    bodies.Add((element, movedMesh, null, null, null, fallback, false, null));
                    continue;
                }
            }
            else if (element.RevolvedSolid is { } sweep && IfcModel.CanWriteRevolution(sweep))
            {
                bool refineSweep = !element.TakesPartInCut;
                if (!IfcGeometryScaling.PreservesTranslatedRevolution(sweep, revolution!, offset, refineSweep))
                {
                    const int segments = IfcGeometryScaling.ConvertedSweepSegments;
                    var original = refineSweep ? sweep.ToMesh(segments, segments) : sweep.ToMesh();
                    var movedMesh = translation.ApplyTo(original);
                    if (!IfcGeometryScaling.PreservesTranslatedSolidMesh(original, movedMesh, offset))
                        throw new InvalidDataException($"Element '{element.Name}' has a revolution that cannot be moved without losing geometry.");
                    bodies.Add((element, movedMesh, null, null, null, fallback, false, null));
                    continue;
                }
            }
            else if (element.BooleanResult is { } tree && boolean is null)
            {
                // Evaluate before moving the operands. Moving a stationary edge off its axis can
                // change the topology even though the finished mesh can still be translated safely.
                if (tree.LostOperandsOnImport || !tree.HasRequiredOperands()) throw CannotMoveBoolean(element);
                string? unevaluated = null;
                mesh = tree.EvaluateForOffset(element.Name, reason => unevaluated ??= reason);
                if (mesh is null || unevaluated is not null) throw CannotMoveBoolean(element);
                var movedMesh = translation.ApplyTo(mesh);
                if (mesh.TriangleCount > 0)
                {
                    if (!IfcGeometryScaling.PreservesTranslatedSolidMesh(mesh, movedMesh, offset) ||
                        IfcMeshTopology.GetParts(mesh.Vertices.Count, mesh.Indices).Any(part => !part.Closed))
                        throw CannotMoveBoolean(element);
                    var shells = IfcModel.CheckScaledShells(mesh, movedMesh);
                    if (shells == IfcModel.BooleanSeparation.BudgetExceeded)
                        throw new InvalidDataException($"Element '{element.Name}' cannot be moved: " +
                            "checking that its voids stay clear of their shells exceeds the work limit.");
                    if (shells != IfcModel.BooleanSeparation.Preserved) throw CannotMoveBoolean(element);
                }

                // A later unit conversion must not confuse a baked curved cut with planar operands.
                fallback = tree.HasCurvedOperand ? IfcBooleanMeshFallback.PreviewOnly : IfcBooleanMeshFallback.None;
                bodies.Add((element, movedMesh, null, null, null, fallback, false, null));
                continue;
            }
            var moved = mesh is null ? null : translation.ApplyTo(mesh);
            bool booleanBody = boolean is not null && solid is null &&
                (revolution is null || !IfcModel.CanWriteRevolution(revolution));
            bool currentDisplay = booleanBody && element.HasCurrentBooleanDisplay;
            string? warning = booleanBody && (!remeshRetainedBodies || currentDisplay) ? element.BooleanPreviewWarning : null;
            if (remeshRetainedBodies && currentDisplay)
            {
                // Even a successful coarse Boolean evaluation can silently miss a curved cut.
                if (!moved!.Vertices.All(IsFinite) || !IfcGeometryScaling.PreservesMovedShape(mesh!, moved))
                    throw CannotMoveBoolean(element);
            }
            else if (remeshRetainedBodies && moved is not null &&
                RetainedBodyMesh(element.Name, element.TakesPartInCut, solid, revolution, boolean, Warn) is { } body)
            {
                moved = IfcMesh.Create(moved.Id, moved.Name, body.Vertices, body.Indices);
                currentDisplay = booleanBody;
            }
            bodies.Add((element, moved, solid, revolution, boolean, fallback, currentDisplay, warning));

            void Warn(string reason) => warning = reason;
        }
        foreach (var (element, mesh, solid, revolution, boolean, fallback, currentDisplay, warning) in bodies)
        {
            element.SetBooleanDisplay(boolean, mesh, currentDisplay, warning);
            element.Solid = solid;
            element.RevolvedSolid = revolution;
            element.BooleanMeshFallback = fallback;
        }
        return true;

        static InvalidDataException CannotMoveBoolean(IfcElement element) =>
            new($"Element '{element.Name}' has a Boolean body that cannot be moved without losing geometry.");
    }

    // AllElements lists neither the spaces nor the openings and their fillings. Each element is returned once.
    private static HashSet<IfcElement> ElementsWithBodies(IfcModel model)
    {
        var found = new HashSet<IfcElement>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<IfcElement>(model.AllElements.Concat(model.AllSpaces));
        while (pending.TryPop(out var element))
        {
            if (!found.Add(element)) continue;
            foreach (var opening in element.Openings) pending.Push(opening);
            if (element is IfcOpeningElement { Filling: { } filling }) pending.Push(filling);
        }
        return found;
    }

    /// <summary>
    /// Detects large absolute coordinate offsets (e.g. Revit/Civil UTM coordinates exceeding <paramref name="thresholdDistance"/> meters)
    /// and shifts model geometry back to the local origin (0, 0, 0) to eliminate 32-bit/64-bit floating point precision jitter.
    /// Bounds include the bodies of spaces, openings and fillings as well as other elements.
    /// Moves placed ports and the retained site origin by the same horizontal offset, without changing the site's geographic reference values.
    /// Leaves the model unchanged if the translated site or a placed port would be non-finite, or if a body
    /// vertex or port would materially change position relative to the retained site in an unmapped model.
    /// Shifts retained IFC4 spatial frames even if a map conversion is assigned only after recentering.
    /// Adjusts an existing IFC4 map conversion to keep projected positions.
    /// </summary>
    /// <param name="model">The IFC model to check and recenter.</param>
    /// <param name="offset">Output parameter receiving the negative offset vector in model length units.</param>
    /// <param name="thresholdDistance">Distance from origin above which coordinates are recentered (default: 10,000 meters).</param>
    /// <returns>True if coordinates were recentered; otherwise false.</returns>
    public static bool ResetCoordinates(IfcModel model, out IfcVector3 offset, double thresholdDistance = 10000.0)
    {
        ArgumentNullException.ThrowIfNull(model);

        offset = IfcVector3.Zero;
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        int vertexCount = 0;

        var siteOrigin = model.HasRetainedSiteDatum ? model.SiteOrigin : null;
        // Keep the meshes used for bounds until the shift is known, rather than evaluating retained bodies twice.
        List<IfcMesh>? siteBodies = siteOrigin.HasValue && !model.HasWritableMapConversion ? [] : null;
        foreach (var element in ElementsWithBodies(model))
        {
            var mesh = MeshForReset(element);
            if (mesh is null) continue;
            siteBodies?.Add(mesh);
            foreach (var v in mesh.Vertices)
            {
                if (v.X < minX) minX = v.X;
                if (v.Y < minY) minY = v.Y;
                if (v.Z < minZ) minZ = v.Z;
                if (v.X > maxX) maxX = v.X;
                if (v.Y > maxY) maxY = v.Y;
                if (v.Z > maxZ) maxZ = v.Z;
                vertexCount++;
            }
        }

        if (vertexCount == 0) return false;

        var center = new IfcVector3(
            (minX + maxX) * 0.5,
            (minY + maxY) * 0.5,
            (minZ + maxZ) * 0.5);

        double metresPerUnit = model.LengthUnit.MetresPerUnit();
        double distanceInMetres = double.Hypot(center.X * metresPerUnit, center.Y * metresPerUnit);
        if (distanceInMetres < thresholdDistance)
        {
            return false;
        }

        // Shift X and Y towards local origin (preserve Z elevation)
        var shift = new IfcVector3(-center.X, -center.Y, 0.0);
        var movedMap = model.MapConversionAfterRecentering(shift, out var spatialOffset);
        var movedSite = siteOrigin + shift;
        if (movedSite is { } moved && !IsFinite(moved)) return false;
        if (siteBodies is not null)
        {
            foreach (var body in siteBodies)
                foreach (var vertex in body.Vertices)
                    if (!KeepsSitePosition(vertex, vertex + shift)) return false;
            siteBodies.Clear();
        }
        var placedPorts = model.AllPorts.Where(port => port.HasPlacement).Distinct().ToArray();
        if (movedMap is null)
            foreach (var port in placedPorts)
            {
                var position = port.Position;
                var movedPort = position + shift;
                if (!IsFinite(movedPort) || !KeepsSitePosition(position, movedPort)) return false;
            }

        if (MoveBodies(model, shift, remeshRetainedBodies: true))
        {
            foreach (var port in placedPorts)
                port.Position += shift;

            // This is a change of local coordinates, not a change to the real-world location.
            if (movedSite.HasValue) model.SiteOrigin = movedSite;
            model.MapSpatialOffset = spatialOffset;
            if (movedMap is not null) model.MapConversion = movedMap;
        }
        offset = shift;
        return true;

        bool KeepsSitePosition(IfcVector3 before, IfcVector3 after) =>
            siteOrigin is not { } site || movedSite is not { } anchor ||
            ((shift.X == 0 || KeepsSeparation(before.X - site.X, after.X - anchor.X)) &&
             (shift.Y == 0 || KeepsSeparation(before.Y - site.Y, after.Y - anchor.Y)));

        // Allow ordinary roundoff, but cap it at a thousandth of each horizontal separation.
        // An unchanged vertical or other horizontal component cannot mask a lost separation.
        static bool KeepsSeparation(double before, double after) =>
            double.IsFinite(before) && Math.Abs(after - before) <= Math.Abs(before) * 1e-3;
    }

    private static IfcMesh? MeshForReset(IfcElement element) =>
        element.Solid is null && (element.RevolvedSolid is null || !IfcModel.CanWriteRevolution(element.RevolvedSolid)) &&
        element.HasCurrentBooleanDisplay ? element.Mesh :
        RetainedBodyMesh(element.Name, element.TakesPartInCut, element.Solid, element.RevolvedSolid, element.BooleanResult)
        ?? element.Mesh ?? element.RevolvedSolid?.ToMesh();

    // Match WriteElementShape's precedence; the display mesh can predate edits to a retained body.
    private static IfcMesh? RetainedBodyMesh(string name, bool takesPartInCut, IfcExtrudedAreaSolid? solid,
        IfcRevolvedAreaSolid? revolution, IfcBooleanResult? boolean, Action<string>? warn = null)
    {
        int segments = takesPartInCut ? IfcGeometryScaling.BaseProfileSegments : IfcGeometryScaling.ConvertedSweepSegments;
        if (solid is not null) return IfcGeometryScaling.ReopenExtrusionMesh(solid, segments);
        if (revolution is not null && IfcModel.CanWriteRevolution(revolution))
        {
            int radialSegments = takesPartInCut ? IfcGeometryScaling.BaseRevolutionSegments : segments;
            return IfcGeometryScaling.ReopenRevolution(revolution).ToMesh(segments, radialSegments);
        }
        return boolean?.ToMesh(name, null, warn, consumeEvaluationMeshes: false, useWrittenOperands: true);
    }

    /// <summary>
    /// Extracts a subset of elements and spaces matching an <see cref="IfcSelector"/> query string into a new, self-contained IFC model.
    /// </summary>
    /// <remarks>What goes with them is the same as in <see cref="Extract(IfcModel, Func{IfcElement, bool}, string)"/>.</remarks>
    public static IfcModel Extract(IfcModel source, string query, string? newProjectName = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(query);

        var selector = IfcSelector.Parse(query);
        return Extract(source, e => selector.Matches(e, source), newProjectName);
    }

    /// <summary>
    /// Extracts a subset of elements and spaces matching a predicate function into a new, self-contained IFC model.
    /// Preserves spatial storeys, project units, materials, and property sets of extracted elements.
    /// </summary>
    /// <remarks>
    /// The predicate is called for the elements and the spaces of each storey. Openings go with their host, with the
    /// filling unless a storey lists it and the predicate rejects it. Groups, systems and zones are kept when one of
    /// their members is. Missing, empty, and repeated GlobalIds are replaced in the extracted model.
    /// </remarks>
    public static IfcModel Extract(IfcModel source, Func<IfcElement, bool> predicate, string? newProjectName = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(predicate);

        var target = new IfcModel
        {
            ProjectName = newProjectName ?? $"{source.ProjectName} (Extracted)",
            BuildingName = source.BuildingName,
            Author = source.Author,
            Organization = source.Organization,
            Application = source.Application,
            LengthUnit = source.LengthUnit,
            AngleUnit = source.AngleUnit,
            Schema = source.Schema,
            SourceSchemaIdentifier = source.SourceSchemaIdentifier,
            UnsupportedPlacementCount = source.UnsupportedPlacementCount,
            BooleanImportWarnings = source.BooleanImportWarnings,
            GeometryImportWarnings = source.GeometryImportWarnings,
            OmittedMapOperations = source.OmittedMapOperations,
            RepresentationImportWarnings = source.RepresentationImportWarnings,
            SkippedRepresentationItems = source.SkippedRepresentationItems,
            RepresentationImportSummary = source.RepresentationImportSummary,
        };
        target.CopyMapConversionFrom(source);
        target.Storeys.Clear();
        CopySiteAndBuilding(source, target);

        var output = new CopyOutput();
        var copy = new ModelCopy(source, output, target.Schema);
        var inherited = source.ResolveInheritedContainment();
        foreach (var srcStorey in source.Storeys)
        {
            var matchedElements = IfcModel.ElementsForSave(srcStorey, inherited).Where(entry => predicate(entry.Element)).ToList();
            var matchedSpaces = srcStorey.Spaces.Where(predicate).Distinct().Where(space => !copy.Elements.ContainsKey(space)).ToList();
            if (matchedElements.Count == 0 && matchedSpaces.Count == 0) continue;

            var targetStorey = new IfcBuildingStorey
            {
                Name = srcStorey.Name,
                Elevation = srcStorey.Elevation,
                ElevationOmitted = srcStorey.ElevationOmitted,
                ImportedMapPlacement = srcStorey.ImportedMapPlacement,
                IsSyntheticImportFallback = srcStorey.IsSyntheticImportFallback,
            };

            foreach (var entry in matchedElements)
            {
                var clone = copy.Copy(entry.Element, keepSiteIdentity: true);
                KeepSpatialContainer(entry, clone, targetStorey);
                targetStorey.Elements.Add(clone);
                target.CopySiteTerrain(source, entry.Element, clone);
            }
            targetStorey.Spaces.AddRange(matchedSpaces.Select(space => (IfcSpace)copy.Copy(space)));

            target.RegisterStorey(targetStorey);
        }

        inherited?.CopyTo(target, copy.Elements);
        FinishCopies([copy], [source], target, output, keepEmptyGroups: false);
        return target;
    }

    /// <summary>
    /// Merges multiple IFC models into a single coordinated model, reconciling storeys by name/elevation
    /// and assigning unique, non-colliding entity IDs.
    /// </summary>
    /// <remarks>
    /// The merged model has every model's elements, spaces, openings with their fillings, groups, systems and zones.
    /// It has the first model's length unit. Elements of a model in another length unit are converted to
    /// it: their geometry, their ports' positions, their storeys' elevations and their length quantities. Extrusions and revolutions stay
    /// parametric when their geometry can be preserved and their profiles can be written in the merged schema; otherwise
    /// they become meshes with 64 segments around a full turn. A Boolean result keeps its converted operands. A complete
    /// mesh from a multi-item Boolean body can also be converted. A body that would lose operands or its shape, or a
    /// conversion that produces a non-finite elevation, port position or length quantity, is rejected.
    /// With multiple inputs, the first element with a given GlobalId keeps it. Later duplicates and elements with a
    /// missing or empty GlobalId get new IDs in the merged model before saving.
    /// Mapped storeys with different effective placements are kept separate even if their names or elevations agree.
    /// With one input, returns the original model unchanged, without repairing GlobalIds.
    /// Site latitude, longitude, elevation and true north are omitted with a save warning when the retained
    /// geographic reference is incompatible with another input contributing elements or spaces.
    /// The merged model has one building, and one site if the first input's model writes one. Elements that an input
    /// contains directly in the site or building it writes are contained in those of the merged model, whatever the
    /// names of the inputs' buildings. Without a merged site, elements of another input's site are saved in their
    /// storeys with a save warning.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Inputs mix different map frames, or mix inputs with and without a map frame.</exception>
    /// <exception cref="InvalidDataException">A layer or profile assignment cannot be converted to the target length unit.</exception>
    public static IfcModel Merge(IEnumerable<IfcModel> models, string mergedProjectName = "Merged Project")
    {
        ArgumentNullException.ThrowIfNull(models);

        var modelList = models.ToList();
        if (modelList.Count == 0)
        {
            throw new ArgumentException("At least one model must be provided for merge.", nameof(models));
        }

        if (modelList.Count == 1)
        {
            return modelList[0];
        }

        if (modelList.Any(model => model.IsIfc4x3Subset))
            throw new NotSupportedException("Merging IFC4X3 models is not supported because their import is limited to a subset.");

        var baseModel = modelList[0];
        if (modelList.Skip(1).Any(model => !baseModel.HasSameMapFrame(model)))
            throw new InvalidOperationException("Cannot merge models with different or missing map frames. Align the inputs first.");

        var merged = new IfcModel
        {
            ProjectName = mergedProjectName,
            BuildingName = baseModel.BuildingName,
            Author = baseModel.Author,
            Organization = baseModel.Organization,
            Application = baseModel.Application,
            LengthUnit = baseModel.LengthUnit,
            AngleUnit = baseModel.AngleUnit,
            Schema = modelList.Any(m => m.Schema == Schema.IfcSchema.Ifc4) ? Schema.IfcSchema.Ifc4 : Schema.IfcSchema.Ifc2x3,
            UnsupportedPortNestingId = modelList.Select(m => m.UnsupportedPortNestingId).FirstOrDefault(id => id.HasValue),
            UnimportedPortWarnings = modelList.SelectMany(m => m.UnimportedPortWarnings).ToArray(),
            BooleanImportWarnings = modelList.SelectMany(m => m.BooleanImportWarnings).ToArray(),
            GeometryImportWarnings = modelList.SelectMany(m => m.GeometryImportWarnings).ToArray(),
            OmittedMapOperations = modelList.SelectMany(m => m.OmittedMapOperations).ToArray(),
            RepresentationImportWarnings = Array.AsReadOnly(modelList.SelectMany(m => m.RepresentationImportWarnings).ToArray()),
            SkippedRepresentationItems = Array.AsReadOnly(modelList.SelectMany(m => m.SkippedRepresentationItems).ToArray()),
            RepresentationImportSummary = IfcRepresentationImportSummary.Combine(modelList.Select(m => m.RepresentationImportSummary)),
        };
        merged.CopyMapConversionFrom(baseModel);
        merged.Storeys.Clear();
        CopySiteAndBuilding(baseModel, merged);
        if (modelList.Skip(1).Any(model => model.Storeys.Any(s => s.Elements.Count != 0 || s.Spaces.Count != 0) &&
            (baseModel.HasGeographicReference || model.HasGeographicReference) && !baseModel.SharesGeographicFrame(model)))
        {
            merged.IncompatibleMergedGeography = true;
            merged.SiteRefLatitude = null;
            merged.SiteRefLongitude = null;
            merged.SiteRefElevation = null;
            merged.ModelTrueNorth = null;
        }

        var output = new CopyOutput();

        double metresPerMergedUnit = merged.LengthUnit.MetresPerUnit();
        double tolerance = 0.05 / metresPerMergedUnit;

        // Names of the input storeys put on each merged storey, so that later inputs find it by any of them.
        var storeyNames = new Dictionary<IfcBuildingStorey, HashSet<string>>(ReferenceEqualityComparer.Instance);

        var copies = new List<ModelCopy>();
        for (int modelIndex = 0; modelIndex < modelList.Count; modelIndex++)
        {
            var model = modelList[modelIndex];
            var inherited = model.ResolveInheritedContainment();
            // Lengths of this model in the merged model's unit
            double scale = model.LengthUnit == merged.LengthUnit ? 1 : model.LengthUnit.MetresPerUnit() / metresPerMergedUnit;
            var copy = new ModelCopy(model, output, merged.Schema, scale,
                retainedSiteId: modelIndex == 0 ? null : merged.SiteGlobalId);
            copies.Add(copy);
            merged.TypeProducts.AddRange(model.TypeProducts.Select(copy.ConvertType));
            if (model.ScaledWithoutMaterialLengths && model.TypeProducts.Any(HasMaterialLengths))
                merged.ScaledWithoutMaterialLengths = true;
            var elevations = model.Storeys.Select(storey =>
            {
                double elevation = storey.Elevation * scale;
                if (scale != 1 && !storey.ElevationOmitted && !double.IsFinite(elevation))
                    throw new InvalidDataException($"Converting storey '{storey.Name}' produces a non-finite elevation.");
                return elevation;
            }).ToArray();
            var mapPlacements = merged.MapConversion is null ? null
                : model.Storeys.Select(storey => merged.MapStoreyPlacementFrom(model, storey)).ToArray();
            // Compare frames in the merged context, with inherited placements and spatial offsets resolved.
            bool SamePlacement(int index, IfcBuildingStorey target) => mapPlacements is null
                || merged.IsSameMapPlacement(mapPlacements[index], target.ImportedMapPlacement);

            // The merged storey found for each storey of this input, and the input's storey name that has taken
            // each one: no other name of the same input joins it by elevation.
            var targets = new IfcBuildingStorey?[model.Storeys.Count];
            var taken = new Dictionary<IfcBuildingStorey, string>(ReferenceEqualityComparer.Instance);

            bool Free(IfcBuildingStorey target, string name) =>
                !taken.TryGetValue(target, out var other) || other.Equals(name, StringComparison.OrdinalIgnoreCase);

            void AdoptStoreyDatum(int index, IfcBuildingStorey target)
            {
                var source = model.Storeys[index];
                if (target.IsSyntheticImportFallback && !source.IsSyntheticImportFallback)
                {
                    target.Elevation = elevations[index];
                    target.ElevationOmitted = source.ElevationOmitted;
                    target.IsSyntheticImportFallback = false;
                }
                target.ImportedMapPlacement ??= mapPlacements?[index];
            }

            void Assign(int index, IfcBuildingStorey target)
            {
                targets[index] = target;
                taken[target] = model.Storeys[index].Name;
                storeyNames[target].Add(model.Storeys[index].Name);
                AdoptStoreyDatum(index, target);
            }

            // A merged storey of the same name and placement matches, whatever its elevation.
            for (int i = 0; i < targets.Length; i++)
            {
                var name = model.Storeys[i].Name;
                if (merged.Storeys.Find(s => SamePlacement(i, s) && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } named)
                    Assign(i, named);
            }

            // Then a name that an earlier input gave to a storey matched by elevation.
            for (int i = 0; i < targets.Length; i++)
            {
                var name = model.Storeys[i].Name;
                if (targets[i] is null &&
                    merged.Storeys.Find(s => SamePlacement(i, s) && Free(s, name) && storeyNames[s].Contains(name)) is { } known)
                    Assign(i, known);
            }

            // Then recorded elevations within 50 mm, nearest first, compared in the merged model's unit.
            var nearby =
                from i in Enumerable.Range(0, targets.Length)
                let storey = model.Storeys[i]
                where targets[i] is null && !storey.ElevationOmitted
                from target in merged.Storeys
                where !target.ElevationOmitted && SamePlacement(i, target)
                let distance = Math.Abs(target.Elevation - elevations[i])
                where distance < tolerance
                orderby distance
                select (Index: i, Target: target);
            foreach (var (i, target) in nearby)
            {
                if (targets[i] is null && Free(target, model.Storeys[i].Name) && SamePlacement(i, target))
                    Assign(i, target);
            }

            for (int i = 0; i < targets.Length; i++)
            {
                var storey = model.Storeys[i];
                // A namesake earlier in this input may just have created the storey.
                var targetStorey = targets[i] ??
                    merged.Storeys.Find(s => SamePlacement(i, s) && s.Name.Equals(storey.Name, StringComparison.OrdinalIgnoreCase));

                if (targetStorey is null)
                {
                    targetStorey = new IfcBuildingStorey
                    {
                        Name = storey.Name,
                        Elevation = elevations[i],
                        ElevationOmitted = storey.ElevationOmitted,
                        IsSyntheticImportFallback = storey.IsSyntheticImportFallback,
                    };
                    merged.RegisterStorey(targetStorey);
                    storeyNames[targetStorey] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { storey.Name };
                }
                AdoptStoreyDatum(i, targetStorey);

                foreach (var entry in IfcModel.ElementsForSave(storey, inherited))
                {
                    var clone = copy.Copy(entry.Element, keepSiteIdentity: modelIndex == 0);
                    merged.AddElement(clone, targetStorey);
                    KeepSpatialContainer(entry, clone, targetStorey);
                    if (modelIndex == 0) merged.CopySiteTerrain(model, entry.Element, clone);
                    // A site-free first input leaves no site to contain another input's site elements in.
                    if (!merged.WritesSite && clone.ImportedContainer == ImportedSpatialContainer.Site)
                        clone.ImportedContainerIsWritten = false;
                }
                foreach (var space in storey.Spaces)
                    if (!copy.Elements.ContainsKey(space)) targetStorey.AddExistingSpace((IfcSpace)copy.Copy(space));
            }
            inherited?.CopyTo(merged, copy.Elements);
        }

        // Sort storeys by elevation ascending
        merged.Storeys.Sort((a, b) => a.Elevation.CompareTo(b.Elevation));
        if (merged.Storeys.Count > 1)
        {
            // A restored site/building member is listed in the first written storey when reopened.
            var first = merged.Storeys[0];
            for (int i = 1; i < merged.Storeys.Count; i++)
                merged.Storeys[i].Elements.RemoveAll(element =>
                {
                    if (!element.ImportedContainerIsWritten) return false;
                    first.Elements.Add(element);
                    element.ImportedContainerStorey = first;
                    return true;
                });
        }
        // The clones still have their containers here. Putting a filling into its copied opening takes that back.
        FinishCopies(copies, modelList, merged, output, keepEmptyGroups: true);
        return merged;
    }

    private static IfcMaterialLayerSetUsage ScaleMaterialLayerUsage(
        IfcMaterialLayerSetUsage usage, IfcMaterialLayerSet set, double scale) =>
        new(set, ScaleMaterialLength(usage.OffsetFromReferenceLine, scale, "layer offset"),
            usage.LayerSetDirection, usage.DirectionSense)
        {
            IsBareSet = usage.IsBareSet,
            ReferenceExtent = usage.ReferenceExtent is double extent ? ScaleMaterialLength(extent, scale, "layer reference extent") : null,
            LengthNormalizationWarning = usage.LengthNormalizationWarning,
        };

    private static void ReplaceScaledLayerUsage(IfcElement element, IfcMaterialLayerSetUsage previous, IfcMaterialLayerSetUsage scaled)
    {
        if (ReferenceEquals(element.LayerUsageWithLostPlanes, previous)) element.LayerUsageWithLostPlanes = scaled;
        element.MaterialLayerSet = scaled;
    }

    private static IfcMaterialLayerSet ScaleMaterialLayerSet(IfcMaterialLayerSet source, double scale) =>
        new(source.LayerSetName, source.Layers.Select(layer =>
            new IfcMaterialLayer(layer.Material, ScaleMaterialLength(layer.LayerThickness, scale, "layer thickness"), layer.IsVentilated, layer.Name)
            {
                Description = layer.Description,
                Category = layer.Category,
                HasMaterialPlaceholder = layer.HasMaterialPlaceholder,
                RetainedVentilationToken = layer.RetainedVentilationToken,
                MaterialOmitted = layer.MaterialOmitted,
                Priority = layer.Priority,
                EdgeOffsets = layer.EdgeOffsets is { } offsets
                    ? (offsets.Direction, ScaleMaterialLength(offsets.Start, scale, "layer start offset"), ScaleMaterialLength(offsets.End, scale, "layer end offset"))
                    : null,
            }))
        {
            Description = source.Description,
            LayerSetNameOmitted = source.LayerSetNameOmitted,
            UnsupportedMemberIds = source.UnsupportedMemberIds,
            UnsupportedMemberMaterials = source.UnsupportedMemberMaterials,
        };

    private static double ScaleMaterialLength(double length, double scale, string field)
    {
        if (!IfcGeometryScaling.TryScaleLength(length, scale, out double scaled))
            throw new InvalidDataException($"Material {field} cannot be represented after scaling.");
        return scaled;
    }

    // The new project of an extract or merge keeps the source's site and building, by their GlobalIds too
    private static void CopySiteAndBuilding(IfcModel source, IfcModel target)
    {
        target.SiteName = source.SiteName;
        target.SiteGlobalId = source.SiteGlobalId;
        target.SiteDescription = source.SiteDescription;
        target.SiteLongName = source.SiteLongName;
        target.CopySiteAnglesFrom(source);
        target.SiteRefElevation = source.SiteRefElevation;
        target.SiteOrigin = source.SiteOrigin;
        target.HasImportedSite = source.HasImportedSite;
        target.ModelTrueNorth = source.ModelTrueNorth;
        target.ModelTrueNorthUnavailable = source.ModelTrueNorthUnavailable;
        target.SiteLandTitleNumber = source.SiteLandTitleNumber;
        target.BuildingGlobalId = source.BuildingGlobalId;
        target.BuildingDescription = source.BuildingDescription;
        target.BuildingLongName = source.BuildingLongName;
        target.HasModelMapConversion = source.HasModelMapConversion;
        target.IncompatibleMergedGeography = source.IncompatibleMergedGeography;
        target.BuildingDatumAtZero = source.BuildingDatumAtZero;
        target.BuildingOutsideSite = source.BuildingOutsideSite;
        target.SiteOmitted = source.SiteOmitted;
        target.BuildingElevationOfRefHeight = source.BuildingElevationOfRefHeight;
        target.BuildingElevationOfTerrain = source.BuildingElevationOfTerrain;
    }

    private static void FinishCopies(List<ModelCopy> copies, List<IfcModel> sources, IfcModel target, CopyOutput output, bool keepEmptyGroups)
    {
        var repeatedGraphs = new List<(Dictionary<IfcElement, IfcElement> Elements, ModelCopy Input)>();
        if (copies.Any(copy => copy.HasRepeatedOpeningGraphs))
        {
            var listedCopies = new Dictionary<IfcElement, IfcBuildingStorey>();
            foreach (var storey in target.Storeys)
                foreach (var element in storey.Elements)
                    listedCopies.Add(element, storey);
            foreach (var copy in copies)
                foreach (var graph in copy.CopyRepeatedOpeningGraphs(target, listedCopies))
                    repeatedGraphs.Add((graph, copy));
        }
        AssignReplacementGlobalIds(output.GlobalIds, output.Replacements);
        var primaryInputs = copies.ConvertAll(copy => (copy.Elements, copy.Scale));
        CopyPorts(primaryInputs, sources.SelectMany(source => source.ReachableOccurrences),
            output.GlobalIds, ref output.NextId);
        // Only ports within a repeated host's graph can link to one another. External links keep the first copies.
        foreach (var (graph, input) in repeatedGraphs)
            CopyPorts([(graph, input.Scale)], [], output.GlobalIds, ref output.NextId, input.Elements, primaryInputs);
        foreach (var copy in copies) copy.Link(target, keepEmptyGroups);
        // Material lengths that ScaleModel left unchanged stay so in the copies that keep them.
        if (copies.Zip(sources).Any(input =>
            input.Second.ScaledWithoutMaterialLengths && input.First.Elements.Keys.Any(HasMaterialLengths)))
            target.ScaledWithoutMaterialLengths = true;
        // As on save, anything else with the retained site's ID keeps it, and the site's terrain gets a new one.
        if (target.AllElements.FirstOrDefault(target.SharesSiteIdentity) is { GlobalId: { } siteGuid } terrain &&
            !output.GlobalIds.Add(siteGuid))
            AssignReplacementGlobalIds(output.GlobalIds, [terrain]);
        // Linking can make additional openings and fillings reachable without changing any storey list.
        target.ReserveReachableElementIds();
    }

    // An element read from a site or building, still in the storey it was put in, is contained there again in the copy
    private static void KeepSpatialContainer(IfcModel.SpatialElement source, IfcElement clone, IfcBuildingStorey targetStorey)
    {
        clone.CanInheritFillingContainer = source.CanInheritFillingContainer;
        if (source.CanInheritFillingContainer && source.Element.HasCopiedFillingContainer)
            clone.HasCopiedFillingContainer = true;
        if (source.Container == ImportedSpatialContainer.None && !source.CanInheritFillingContainer) return;
        clone.ImportedContainer = source.Container;
        clone.ImportedContainerIsWritten = source.IsWritten;
        clone.ImportedContainerStorey = targetStorey;
    }

    // A second copy in the same storey as the first is contained as the first one is
    private static void KeepContainerOfFirstCopy(IfcElement first, IfcElement clone)
    {
        clone.CanInheritFillingContainer = first.CanInheritFillingContainer;
        clone.HasCopiedFillingContainer = first.HasCopiedFillingContainer;
        clone.ImportedContainer = first.ImportedContainer;
        clone.ImportedContainerIsWritten = first.ImportedContainerIsWritten;
        clone.ImportedContainerStorey = first.ImportedContainerStorey;
    }

    private static void AssignReplacementGlobalIds(HashSet<string> globalIds, List<IfcElement> replacements)
    {
        // All retained element IDs have been reserved before generating any replacements.
        foreach (var element in replacements)
        {
            string id;
            do { id = IfcGuid.NewGuid(); }
            while (!globalIds.Add(id));
            element.GlobalId = id;
        }
    }

    private readonly record struct PortCopy(IfcDistributionPort Copy, Dictionary<IfcElement, IfcElement> Input);

    private static void CopyPorts(IReadOnlyList<(Dictionary<IfcElement, IfcElement> Elements, double Scale)> elementsByInput,
        IEnumerable<IfcElement> sourceHosts, HashSet<string> globalIds, ref int nextId,
        Dictionary<IfcElement, IfcElement>? realizingFallback = null,
        IReadOnlyList<(Dictionary<IfcElement, IfcElement> Elements, double Scale)>? realizingInputs = null)
    {
        var ports = new Dictionary<IfcDistributionPort, List<PortCopy>>();
        foreach (var (elements, scale) in elementsByInput)
            CopyPortHosts(elements, scale, globalIds, ref nextId, ports);

        var copiesByInput = new Dictionary<IfcDistributionPort, Dictionary<Dictionary<IfcElement, IfcElement>, PortCopy>>();
        var unmatchedPairs = new Dictionary<(IfcDistributionPort, IfcDistributionPort), Dictionary<IfcDistributionPort, PortCopy>>();
        // Copies of both endpoints from one input belong together, so supplying the same input twice creates two
        // independent networks. The nth copy left without its peer is matched to the nth such copy of the peer.
        foreach (var (source, copies) in ports)
        {
            foreach (var current in copies)
            {
                var (copy, input) = current;
                copy.CopyConnectionsFrom(source, link =>
                {
                    if (Find(link.Relating) is not { } relating || Find(link.Related) is not { } related)
                    {
                        WarnOmittedLink(copy.HostElement!, link.Relating, link.Related);
                        return null;
                    }
                    IfcElement? realizing = null;
                    bool severalCopies = false;
                    if (link.RealizingElement is { } element)
                    {
                        // A realizing element need not host either port; keep the input's primary copy if it is outside the graph.
                        realizing = relating.Input.GetValueOrDefault(element) ?? related.Input.GetValueOrDefault(element) ??
                            realizingFallback?.GetValueOrDefault(element);
                        if (realizing is null)
                        {
                            var retained = (realizingInputs ?? elementsByInput).Where(i => i.Elements.ContainsKey(element)).Take(2).ToArray();
                            severalCopies = retained.Length > 1;
                            if (retained.Length == 1) realizing = retained[0].Elements[element];
                        }
                    }
                    if (realizing is null && link.RealizingElementSourceId is int id)
                    {
                        string label = link.RealizingElement is { } omitted ? $"'{omitted.Name}' (source #{id})" : $"source #{id}";
                        copy.HostElement!.AddUnimportedPortWarning(
                            $"IFC port connection '{relating.Copy.Name}' to '{related.Copy.Name}' omits RealizingElement {label} because it " +
                            (severalCopies ? "has several copies." : "was not copied."));
                    }
                    return link with { Relating = relating.Copy, Related = related.Copy, RealizingElement = realizing,
                        RealizingElementSourceId = realizing is not null ? link.RealizingElementSourceId : null };
                }, peer =>
                {
                    if (Find(peer) is { } mapped) return mapped.Copy;
                    WarnOmittedLink(copy.HostElement!, source, peer);
                    return null;
                });

                PortCopy? Find(IfcDistributionPort port)
                {
                    if (ReferenceEquals(port, source)) return current;
                    if (!ports.TryGetValue(port, out var peers)) return null;
                    if (copies.Count == 1 && peers.Count == 1) return peers[0];
                    var peerIndex = IndexCopies(port, peers);
                    if (peerIndex.TryGetValue(input, out var local)) return local;

                    if (!unmatchedPairs.TryGetValue((source, port), out var pairs))
                    {
                        var sourceIndex = IndexCopies(source, copies);
                        pairs = [];
                        // Iterate the ordered lists once for the edge; share the matches with the opposite endpoint.
                        var unmatched = copies.Where(candidate => !peerIndex.ContainsKey(candidate.Input));
                        var unmatchedPeers = peers.Where(candidate => !sourceIndex.ContainsKey(candidate.Input));
                        foreach (var (left, right) in unmatched.Zip(unmatchedPeers))
                        {
                            pairs.Add(left.Copy, right);
                            pairs.Add(right.Copy, left);
                        }
                        unmatchedPairs.Add((source, port), pairs);
                        unmatchedPairs.Add((port, source), pairs);
                    }
                    return pairs.TryGetValue(copy, out var matched) ? matched : null;
                }
            }
        }

        // ConnectedPort links one end only. No copy visits such a link when the port that holds it was not copied.
        // Without a copied port there is nothing to report, and the source is not walked.
        if (ports.Count == 0) return;
        foreach (var port in sourceHosts.SelectMany(host => host.Ports).Distinct())
        {
            // A peer that holds the link too has already been reported above.
            if (ports.ContainsKey(port) || port.Connections.Count != 0 || port.ConnectedPort is not { } peer ||
                ReferenceEquals(peer.ConnectedPort, port) || !ports.TryGetValue(peer, out var copies))
                continue;
            foreach (var (copy, _) in copies) WarnOmittedLink(copy.HostElement!, port, peer);
        }

        Dictionary<Dictionary<IfcElement, IfcElement>, PortCopy> IndexCopies(IfcDistributionPort port, List<PortCopy> copies)
        {
            if (copiesByInput.TryGetValue(port, out var index)) return index;
            index = new(ReferenceEqualityComparer.Instance);
            foreach (var copy in copies) index.TryAdd(copy.Input, copy);
            copiesByInput.Add(port, index);
            return index;
        }

        static void WarnOmittedLink(IfcElement host, IfcDistributionPort first, IfcDistributionPort second) =>
            host.AddUnimportedPortWarning($"IFC port connection between '{first.Name}' and '{second.Name}' was omitted because an endpoint was not copied.");
    }

    private static void CopyPortHosts(Dictionary<IfcElement, IfcElement> elements, double scale, HashSet<string> globalIds,
        ref int nextId,
        Dictionary<IfcDistributionPort, List<PortCopy>> ports)
    {
        foreach (var (source, host) in elements)
        {
            foreach (var port in source.Ports)
            {
                string guid = port.GlobalId;
                if (string.IsNullOrEmpty(guid) || !globalIds.Add(guid))
                {
                    do { guid = IfcGuid.NewGuid(); } while (!globalIds.Add(guid));
                }
                var position = port.Position * scale;
                if (scale != 1 && !(double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z)))
                    throw new InvalidDataException($"Converting element '{source.Name}' produces a non-finite position of port '{port.Name}'.");
                var copy = new IfcDistributionPort(port.Name, port.FlowDirection, position, port.Direction, port.SystemType)
                {
                    Id = nextId++,
                    GlobalId = guid,
                    Description = port.Description,
                    ObjectType = port.ObjectType,
                    PredefinedType = port.PredefinedType,
                    ReferenceDirection = port.ReferenceDirection,
                    HasPlacement = port.HasPlacement,
                    Attachment = port.Attachment,
                    ImportedNest = port.ImportedNest,
                    HostElement = host,
                };
                host.Ports.Add(copy);
                if (!ports.TryGetValue(port, out var copies)) ports[port] = copies = [];
                copies.Add(new(copy, elements));
            }
        }
    }

    private static IfcElement CloneElement(IfcElement source, int newId, PropertyCopies properties, IfcMesh? convertedBody = null)
    {
        var clone = source switch
        {
            IfcSpace space => new IfcSpace
            {
                Id = newId,
                Name = space.Name,
                LongName = space.LongName,
                InteriorOrExteriorSpace = space.InteriorOrExteriorSpace,
                // Setting InteriorOrExteriorSpace clears the imported type.
                ImportedIfc4PredefinedType = space.ImportedIfc4PredefinedType,
                GrossFloorArea = space.GrossFloorArea,
                NetFloorArea = space.NetFloorArea,
                GrossPerimeter = space.GrossPerimeter,
                Height = space.Height,
                GrossVolume = space.GrossVolume,
            },
            IfcOpeningElement => new IfcOpeningElement { Id = newId, Name = source.Name },
            _ => new IfcElement { Id = newId, Name = source.Name },
        };
        clone.Description = source.Description;
        clone.ObjectType = source.ObjectType;
        clone.IfcType = source.IfcType;
        clone.ImportedEntity = source.ImportedEntity;
        clone.ImportedSchema = source.ImportedSchema;
        clone.ImportedTail = source.ImportedTail;
        clone.ImportedLocalAxesChanged = source.ImportedLocalAxesChanged;
        clone.LocalAxesMirrored = source.LocalAxesMirrored;
        clone.GlobalId = source.GlobalId;
        clone.Tag = source.Tag;
        clone.GridLocation = source.GridLocation;
        clone.TypeProduct = source.TypeProduct;
        clone.Material = source.AssignedMaterial;
        clone.RetainedMaterialList = source.RetainedMaterialList;
        clone.MaterialLayerSet = source.MaterialLayerSet;
        clone.LayerUsageWithLostPlanes = source.LayerUsageWithLostPlanes;
        clone.MaterialProfileSet = source.MaterialProfileSet;
        clone.OmittedMaterialWarnings = source.OmittedMaterialWarnings;
        clone.MaterialConstituentSet = source.MaterialConstituentSet;
        clone.ImportedMaterialList = source.ImportedMaterialList;
        clone.SurfaceMaterial = source.SurfaceMaterial;
        clone.Mesh = convertedBody ?? (source.Mesh is not null ? IfcMesh.Create(
            newId,
            source.Mesh.Name,
            new List<IfcVector3>(source.Mesh.Vertices),
            new List<int>(source.Mesh.Indices)) : null);
        if (convertedBody is null && source.Solid is { } solid)
        {
            // Repeated hosts must have independently editable opening extrusions and profiles.
            clone.Solid = source is IfcOpeningElement
                ? new IfcExtrudedAreaSolid(IfcGeometryScaling.Scale(solid.Profile, 1) ?? solid.Profile,
                    solid.Depth, solid.Position, solid.Direction)
                : solid;
        }
        clone.RevolvedSolid = convertedBody is null ? source.RevolvedSolid : null;
        clone.BooleanMeshFallback = convertedBody is null ? source.BooleanMeshFallback : IfcBooleanMeshFallback.None;
        clone.UnsupportedPortNestingId = source.UnsupportedPortNestingId;
        clone.UnimportedPortWarnings = source.UnimportedPortWarnings is { } warnings ? new(warnings, StringComparer.Ordinal) : null;
        if (convertedBody is null) clone.CopyBooleanDisplayFrom(source);

        clone.PropertySets.AddRange(source.PropertySets.Select(properties.CopySet));
        clone.Classifications.AddRange(source.Classifications);

        foreach (var qto in source.QuantitySets)
        {
            var qtoClone = new IfcQuantitySet(qto.Name, qto.Description, qto.MethodOfMeasurement);
            foreach (var q in qto.Quantities)
            {
                switch (q)
                {
                    case IfcQuantityLength l: qtoClone.AddLength(l.Name, l.LengthValue, l.Description); break;
                    case IfcQuantityArea a: qtoClone.AddArea(a.Name, a.AreaValue, a.Description); break;
                    case IfcQuantityVolume v: qtoClone.AddVolume(v.Name, v.VolumeValue, v.Description); break;
                    case IfcQuantityCount c: qtoClone.AddCount(c.Name, c.CountValue, c.Description); break;
                    case IfcQuantityWeight w: qtoClone.AddWeight(w.Name, w.WeightValue, w.Description); break;
                }
            }
            clone.QuantitySets.Add(qtoClone);
        }

        return clone;
    }

    // One map for each input occurrence, even when the same model is supplied twice to Merge.
    private sealed class PropertyCopies
    {
        private readonly Dictionary<IfcProperty, IfcProperty> _copies = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<IfcProperty> _active = new(ReferenceEqualityComparer.Instance);

        internal IfcPropertySet CopySet(IfcPropertySet source)
        {
            var copy = new IfcPropertySet(source.Name) { Description = source.Description };
            copy.Properties.AddRange(source.Properties.Select(Copy));
            return copy;
        }

        private IfcProperty Copy(IfcProperty source)
        {
            if (_copies.TryGetValue(source, out var copy)) return copy;
            copy = source.Clone();
            if (source is IfcComplexProperty complex && copy is IfcComplexProperty target)
            {
                _active.Add(complex);
                foreach (var child in complex.Properties)
                    if (!_active.Contains(child)) target.Properties.Add(Copy(child));
                _active.Remove(complex);
            }
            _copies.Add(source, copy);
            return copy;
        }
    }

    // A clone with its lengths multiplied by the scale: the body, and length quantities; areas and volumes are in
    // square and cubic metres whatever the length unit
    private static IfcElement ScaledClone(IfcElement source, int newId, PropertyCopies properties, double scale, IfcSchema schema)
    {
        var (mesh, solid, revolution, boolean, warning) = ScaleBody(source, newId, scale, schema, source.TakesPartInCut);
        var clone = CloneElement(source, newId, properties, mesh);
        clone.Solid = solid;
        clone.RevolvedSolid = revolution;
        clone.SetBooleanDisplay(boolean, mesh, current: true, warning);
        ScaleImportedOccurrenceLengths(clone, scale);
        foreach (var length in clone.QuantitySets.SelectMany(q => q.Quantities).OfType<IfcQuantityLength>())
        {
            double value = length.LengthValue * scale;
            if (!double.IsFinite(value))
                throw new InvalidDataException($"Converting element '{source.Name}' produces a non-finite length quantity '{length.Name}'.");
            length.LengthValue = value;
        }
        return clone;
    }

    private static void ScaleImportedOccurrenceLengths(IfcElement element, double scale)
    {
        if (element.ImportedTail is not { } tail || element.ImportedSchema is not { } schema ||
            element.ImportedEntity is not { } entity || IfcOccurrenceAttributes.Marks(schema, entity) is not { } marks ||
            marks.AsSpan().IndexOfAny('L', 'l') < 0)
            return;

        var attributes = StepEntity.ParseArguments(tail[1..]);
        var factor = PropertyDecimal.Parse(StepWriter.RealRoundTrip(scale));
        // Imported areas already use square metres, independent of the project length unit.
        for (int i = 0; i < marks.Length; i++)
        {
            if (marks[i] is not ('L' or 'l') || attributes[i] == StepWriter.Null) continue;
            if (IfcModel.ReadSiQuantity(attributes[i], factor) is not (> 0 and double length))
                throw new InvalidDataException($"Converting element '{element.Name}' cannot preserve retained occurrence length {attributes[i]}.");
            attributes[i] = StepWriter.RealQuantity(length);
        }
        element.ImportedTail = "," + string.Join(',', attributes);
    }

    // The body with its lengths multiplied by the scale: a mesh, and the Boolean operands or the sweep where it still
    // describes that mesh
    private static (IfcMesh? Mesh, IfcExtrudedAreaSolid? Solid, IfcRevolvedAreaSolid? Revolution,
        IfcBooleanResult? Boolean, string? Warning) ScaleBody(
        IfcElement source, int meshId, double scale, IfcSchema schema, bool keepCutResolution = false)
    {
        if (source.BooleanMeshFallback is IfcBooleanMeshFallback.Incomplete or IfcBooleanMeshFallback.PreviewOnly && source.BooleanResult is null)
            throw new InvalidDataException($"Element '{source.Name}' has a Boolean body that cannot be converted without losing operands.");

        // Prefer the sweeps the writer would use over imported display meshes, which may be coarse or stale.
        var revolution = source.RevolvedSolid;
        var writableRevolution = revolution is not null && IfcModel.CanWriteRevolution(revolution) ? revolution : null;
        // Use the same base resolution as imported cutters even if the scaled sweep will only be written as a mesh.
        int segments = keepCutResolution ? IfcGeometryScaling.BaseProfileSegments : IfcGeometryScaling.ConvertedSweepSegments;
        int radialSegments = keepCutResolution ? IfcGeometryScaling.BaseRevolutionSegments : IfcGeometryScaling.ConvertedSweepSegments;
        var body = source.Solid?.ToMesh(segments)
            ?? writableRevolution?.ToMesh(segments, radialSegments);
        if (body is null && source.BooleanResult is { } boolean) return ScaleBoolean(source, boolean, meshId, scale, schema);
        body ??= source.Mesh ?? revolution?.ToMesh(segments, radialSegments);
        if (body is null) return default;
        var mesh = ScaleMesh(body, meshId, scale, source.Name);
        var shells = IfcModel.CheckScaledShells(body, mesh, scale);
        if (shells == IfcModel.BooleanSeparation.BudgetExceeded)
            throw new InvalidDataException($"Element '{source.Name}' cannot be scaled: " +
                "checking that its voids stay clear of their shells exceeds the work limit.");
        if (shells != IfcModel.BooleanSeparation.Preserved)
            throw new InvalidDataException($"Scaling element '{source.Name}' flattens its faces or merges a void with its shell: " +
                "its coordinates are too large for its details in the new length unit.");
        // A mirrored body cannot be kept as a sweep with positive dimensions.
        if (!(scale > 0)) return (mesh, null, null, null, null);
        if (source.Solid is { } extrusion)
            return (mesh, IfcGeometryScaling.Scale(extrusion, scale) is { } converted &&
                IfcModel.CanWriteSweptProfile(converted.Profile, schema) && IfcGeometryScaling.PreservesExtrusionMesh(converted, mesh, segments)
                ? converted : null, null, null, null);
        return (mesh, null, writableRevolution is not null &&
            IfcGeometryScaling.Scale(writableRevolution, scale, mesh, segments, radialSegments) is { } convertedRevolution &&
            IfcModel.CanWriteSweptProfile(convertedRevolution.Profile, schema) ? convertedRevolution : null, null, null);
    }

    // The operands are saved separately from the display. If evaluation fails, the preview must still use the
    // converted operands (or a current mesh), never a display that predates an edit.
    private static (IfcMesh Mesh, IfcExtrudedAreaSolid? Solid, IfcRevolvedAreaSolid? Revolution,
        IfcBooleanResult Boolean, string? Warning) ScaleBoolean(
        IfcElement source, IfcBooleanResult boolean, int meshId, double scale, IfcSchema schema)
    {
        IfcBooleanResult scaled;
        try
        {
            scaled = boolean.Scaled(scale, schema);
        }
        catch (InvalidDataException reason)
        {
            throw new InvalidDataException($"Element '{source.Name}' has a Boolean body that cannot be converted: {reason.Message}", reason);
        }
        string? warning = null;
        var mesh = scaled.ToMesh(source.Name, null, reason => warning ??= reason, useWrittenOperands: true);
        if (warning is not null && source.Mesh is { } display && source.HasCurrentBooleanDisplay)
        {
            var converted = IfcTransform.Scale(scale).ApplyTo(display);
            if (converted.Vertices.All(IsFinite) &&
                IfcModel.CheckScaledShells(display, converted, scale) == IfcModel.BooleanSeparation.Preserved)
            {
                mesh = converted;
                warning += " Kept the current source mesh instead of the rebuilt preview.";
            }
        }
        EnsureFiniteCoordinates(mesh.Vertices, source.Name);
        return (IfcMesh.Create(meshId, mesh.Name, mesh.Vertices, mesh.Indices), null, null, scaled, warning);
    }

    // Mirroring reverses orientation as well as position. Outer and void shells keep facing out of the material.
    private static IfcMesh ScaleMesh(IfcMesh mesh, int meshId, double scale, string name)
    {
        var scaled = IfcTransform.Scale(scale).ApplyTo(mesh);
        EnsureFiniteCoordinates(scaled.Vertices, name);
        return IfcMesh.Create(meshId, mesh.Name, scaled.Vertices, scaled.Indices);
    }

    private static void EnsureFiniteCoordinates(IReadOnlyList<IfcVector3> vertices, string name)
    {
        foreach (var v in vertices)
        {
            if (!IsFinite(v))
                throw new InvalidDataException($"Scaling element '{name}' produces non-finite coordinates.");
        }
    }

    private static bool IsFinite(IfcVector3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    /// <summary>
    /// Migrates an IFC model to a target schema (e.g. upgrades IFC2X3 to IFC4),
    /// enabling modern tessellated geometries and updating schema version identifiers.
    /// </summary>
    public static void MigrateSchema(IfcModel model, IfcSchema targetSchema)
    {
        ArgumentNullException.ThrowIfNull(model);
        model.EnsureWritableSchema();
        if (targetSchema is not (IfcSchema.Ifc2x3 or IfcSchema.Ifc4))
            throw new NotSupportedException($"Migrating to IFC schema '{targetSchema}' is not supported.");
        model.Schema = targetSchema;
        if (targetSchema == IfcSchema.Ifc4)
        {
            model.UseTessellationInIfc4 = true;
        }
    }

    /// <summary>
    /// Uniformly scales the bodies of all elements, spaces, openings and their fillings, placed port positions,
    /// the retained site origin, and the site, building and storey elevations (e.g. by 0.001 to convert mm to m).
    /// Material layer thicknesses, offsets and reference extents scale by the factor's magnitude.
    /// </summary>
    /// <remarks>
    /// Bodies are converted from their current sweeps or Boolean operands, as in <see cref="Merge"/>: Boolean results keep
    /// their operands, extrusions and revolutions stay parametric when their geometry can be preserved, and other bodies
    /// become triangulated meshes. A negative factor mirrors the bodies, turning sweeps outside Boolean results into meshes
    /// without reversing the orientation of their shells relative to the material. It also reverses placed ports' axes
    /// and retained reference directions without changing their flow roles. An IFC4 map conversion and its retained
    /// spatial placement frames stay unchanged.
    /// Material profile dimensions and profile usage extents are not scaled. Saving warns when they
    /// were left unchanged, also from <see cref="Extract(IfcModel, Func{IfcElement, bool}, string)"/> and
    /// <see cref="Merge"/> results that keep them; for unit conversion with those materials use <see cref="Merge"/>
    /// with the target unit on the first model and pass the unscaled source as a later input.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The scaling factor is zero or not finite.</exception>
    /// <exception cref="InvalidDataException">A body would lose Boolean operands or its shape, or a coordinate, elevation or material layer length cannot be scaled. The model is left unchanged.</exception>
    public static void ScaleModel(IfcModel model, double scaleFactor)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (scaleFactor == 0 || !double.IsFinite(scaleFactor))
            throw new ArgumentOutOfRangeException(nameof(scaleFactor), "The scaling factor must be finite and nonzero.");
        if (Math.Abs(scaleFactor - 1.0) < 1e-9) return;

        // Preflight the spatial lengths, ports, material layers and bodies before changing the model.
        var siteOrigin = model.WritesSite && model.SiteOrigin is { } site
            ? new IfcVector3(ScaleSpatialLength(site.X, "site origin"), ScaleSpatialLength(site.Y, "site origin"),
                ScaleSpatialLength(site.Z, "site origin"))
            : model.SiteOrigin;
        var siteElevation = ScaleOptionalLength(model.SiteRefElevation, "site reference elevation");
        var buildingRefHeight = ScaleOptionalLength(model.BuildingElevationOfRefHeight, "building reference height");
        var buildingTerrain = ScaleOptionalLength(model.BuildingElevationOfTerrain, "building terrain elevation");
        var elevations = model.Storeys.Where(s => !s.ElevationOmitted)
            .Select(s => (Storey: s, Elevation: s.Elevation * scaleFactor)).ToArray();
        foreach (var (storey, elevation) in elevations)
        {
            if (!double.IsFinite(elevation))
                throw new InvalidDataException($"Scaling storey '{storey.Name}' produces a non-finite elevation.");
        }
        var placedPorts = model.AllPorts.Where(port => port.HasPlacement).Distinct()
            .Select(port => (Port: port, Position: ScalePortPosition(port))).ToArray();
        var elements = ElementsWithBodies(model);
        var scaledLayerSets = new Dictionary<IfcMaterialLayerSet, IfcMaterialLayerSet>();
        double materialScale = Math.Abs(scaleFactor);
        var catalogueLayers = model.MaterialLayerSets.Select(ScaledLayerSet).ToArray();
        var layerTypes = model.TypeProducts.Concat(elements.Select(element => element.TypeProduct).OfType<IfcTypeProduct>())
            .Distinct().Where(type => type.MaterialLayerSet is not null)
            .ToDictionary(type => type, type => type.WithMaterialSets(ScaledLayerSet(type.MaterialLayerSet!), type.MaterialProfileSet));
        var layerUsages = elements.Where(e => e.MaterialLayerSet is not null).Select(e =>
        {
            var usage = e.MaterialLayerSet!;
            return (Element: e, Inherited: e.MaterialIsInherited, Previous: usage, Scaled: ScaleMaterialLayerUsage(usage, ScaledLayerSet(usage.ForLayerSet), materialScale));
        }).ToArray();
        var scaled = elements
            .Select(e => (Element: e, Body: ScaleBody(e, e.Mesh?.Id ?? e.Id, scaleFactor, model.Schema, e.TakesPartInCut))).ToList();
        foreach (var (element, (mesh, solid, revolution, boolean, warning)) in scaled)
        {
            DiscardImportedOccurrenceDimensions(element);
            if (scaleFactor < 0)
                element.LocalAxesMirrored = !element.LocalAxesMirrored;
            element.SetBooleanDisplay(boolean, mesh, current: true, warning);
            element.Solid = solid;
            element.RevolvedSolid = revolution;
            element.BooleanMeshFallback = IfcBooleanMeshFallback.None;
        }
        for (int i = 0; i < catalogueLayers.Length; i++) model.MaterialLayerSets[i] = catalogueLayers[i];
        for (int i = 0; i < model.TypeProducts.Count; i++)
            if (layerTypes.TryGetValue(model.TypeProducts[i], out var type)) model.TypeProducts[i] = type;
        foreach (var element in elements)
            if (element.TypeProduct is { } previousType && layerTypes.TryGetValue(previousType, out var type)) element.TypeProduct = type;
        foreach (var (element, inherited, previous, usage) in layerUsages)
        {
            ReplaceScaledLayerUsage(element, previous, usage);
            if (inherited) element.MarkInheritedMaterial();
        }
        foreach (var (storey, elevation) in elevations) storey.Elevation = elevation;
        foreach (var (port, position) in placedPorts)
        {
            port.Position = position;
            if (scaleFactor < 0)
            {
                // IFC derives local Y from Z cross X, so mirroring Z and the retained X still writes a right-handed frame.
                port.Direction = -port.Direction;
                if (port.ReferenceDirection is { } reference)
                    port.ReferenceDirection = -reference;
            }
        }
        model.SiteOrigin = siteOrigin;
        model.SiteRefElevation = siteElevation;
        model.BuildingElevationOfRefHeight = buildingRefHeight;
        model.BuildingElevationOfTerrain = buildingTerrain;

        IfcMaterialLayerSet ScaledLayerSet(IfcMaterialLayerSet set)
        {
            if (scaledLayerSets.TryGetValue(set, out var existing)) return existing;
            var scaledSet = ScaleMaterialLayerSet(set, materialScale);
            scaledLayerSets.Add(set, scaledSet);
            return scaledSet;
        }
        if (Math.Abs(scaleFactor) != 1 && (model.MaterialProfileSets.Count > 0 ||
            model.TypeProducts.Any(HasMaterialLengths) || scaled.Any(item => HasMaterialLengths(item.Element))))
            model.ScaledWithoutMaterialLengths = true;

        IfcVector3 ScalePortPosition(IfcDistributionPort port)
        {
            var position = port.Position;
            string field = $"position of port '{port.Name}'";
            return new IfcVector3(ScaleSpatialLength(position.X, field), ScaleSpatialLength(position.Y, field),
                ScaleSpatialLength(position.Z, field));
        }

        double? ScaleOptionalLength(double? value, string field) => value is double length ? ScaleSpatialLength(length, field) : null;

        double ScaleSpatialLength(double value, string field)
        {
            double result = value * scaleFactor;
            if (!double.IsFinite(result) || (value != 0 && result == 0))
                throw new InvalidDataException($"Scaling the {field} produces a non-finite value or rounds a nonzero length to zero.");
            return result;
        }
    }

    private static bool HasMaterialLengths(IfcTypeProduct type) =>
        type.MaterialProfileSet is not null;

    private static bool HasMaterialLengths(IfcElement element) =>
        element.MaterialProfileSet is not null ||
        element.TypeProduct is { } type && HasMaterialLengths(type);

    // A geometry edit can make a retained dimension stale; the enum, counts and labels do not depend on scale.
    private static void DiscardImportedOccurrenceDimensions(IfcElement element)
    {
        if (element.ImportedTail is not { } tail || element.ImportedSchema is not { } schema ||
            element.ImportedEntity is not { } entity || IfcOccurrenceAttributes.Marks(schema, entity) is not { } marks)
            return;
        if (marks.AsSpan().IndexOfAny('l', 'a') >= 0)
        {
            element.ImportedTail = null;
        }
        else if (marks.AsSpan().IndexOfAny('L', 'A') >= 0)
        {
            var attributes = StepEntity.ParseArguments(tail[1..]);
            for (int i = 0; i < marks.Length; i++)
                if (marks[i] is 'L' or 'A') attributes[i] = StepWriter.Null;
            element.ImportedTail = "," + string.Join(",", attributes);
        }
    }

    /// <summary>
    /// Sets or updates multiple property values across all elements matching an <see cref="IfcSelector"/> query string.
    /// </summary>
    /// <returns>The number of elements updated.</returns>
    public static int SetProperties(IfcModel model, string selectorQuery, string psetName, IReadOnlyDictionary<string, string> properties)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(selectorQuery);
        ArgumentNullException.ThrowIfNull(psetName);
        ArgumentNullException.ThrowIfNull(properties);

        var selector = IfcSelector.Parse(selectorQuery);
        var sharedSets = FindSharedPropertySets(model);
        int updated = 0;

        foreach (var element in model.AllElements)
        {
            if (selector.Matches(element, model))
            {
                var pset = PropertySetForEdit(element, psetName, sharedSets);
                foreach (var (k, v) in properties)
                {
                    pset.SetText(k, v);
                }
                updated++;
            }
        }

        return updated;
    }

    /// <summary>
    /// Sets or updates a property value across all elements matching an <see cref="IfcSelector"/> query string.
    /// </summary>
    /// <returns>The number of elements updated.</returns>
    public static int SetProperties(IfcModel model, string selectorQuery, string psetName, string propName, string value)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(selectorQuery);
        ArgumentNullException.ThrowIfNull(psetName);
        ArgumentNullException.ThrowIfNull(propName);

        var selector = IfcSelector.Parse(selectorQuery);
        var sharedSets = FindSharedPropertySets(model);
        int updated = 0;

        foreach (var element in model.AllElements)
        {
            if (selector.Matches(element, model))
            {
                PropertySetForEdit(element, psetName, sharedSets).SetText(propName, value);
                updated++;
            }
        }

        return updated;
    }

    internal static HashSet<IfcPropertySet> FindSharedPropertySets(IfcModel model)
    {
        var elements = ElementsWithBodies(model);
        var types = new HashSet<IfcTypeProduct>(model.TypeProducts, ReferenceEqualityComparer.Instance);
        foreach (var element in elements)
            if (element.TypeProduct is { } type) types.Add(type);
        var seen = new HashSet<IfcPropertySet>(ReferenceEqualityComparer.Instance);
        var shared = new HashSet<IfcPropertySet>(ReferenceEqualityComparer.Instance);
        foreach (var set in elements.SelectMany(e => e.PropertySets).Concat(types.SelectMany(t => t.PropertySets))
            .Concat(model.Groups.Concat(model.Systems).Concat(model.Zones).SelectMany(g => g.PropertySets)))
            if (!seen.Add(set)) shared.Add(set);
        return shared;
    }

    internal static IfcPropertySet PropertySetForEdit(IfcElement element, string name, HashSet<IfcPropertySet> sharedSets)
    {
        int index = element.PropertySets.FindIndex(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return element.GetOrCreatePropertySet(name);
        var original = element.PropertySets[index];
        if (!sharedSets.Contains(original)) return original;
        // Only the membership changes here. The edit replaces its single property rather than mutating it.
        var copy = new IfcPropertySet(original.Name) { Description = original.Description, OmittedProperties = original.OmittedProperties };
        copy.Properties.AddRange(original.Properties);
        return element.PropertySets[index] = copy;
    }
}
