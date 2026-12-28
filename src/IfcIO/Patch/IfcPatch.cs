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
public static class IfcPatch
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
    /// Offsets all 3D mesh vertices across all elements in the model by a specified translation vector.
    /// </summary>
    public static void OffsetCoordinates(IfcModel model, IfcVector3 offset)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (Math.Abs(offset.X) < 1e-9 && Math.Abs(offset.Y) < 1e-9 && Math.Abs(offset.Z) < 1e-9)
        {
            return;
        }

        foreach (var element in model.AllElements)
        {
            if (element.Mesh is not null && element.Mesh.Vertices.Count > 0)
            {
                var newVerts = new List<IfcVector3>(element.Mesh.Vertices.Count);
                for (int i = 0; i < element.Mesh.Vertices.Count; i++)
                {
                    newVerts.Add(element.Mesh.Vertices[i] + offset);
                }

                element.Mesh = IfcMesh.Create(
                    element.Mesh.Id,
                    element.Mesh.Name,
                    newVerts,
                    element.Mesh.Indices);
            }
        }
    }

    /// <summary>
    /// Detects large absolute coordinate offsets (e.g. Revit/Civil UTM coordinates exceeding <paramref name="thresholdDistance"/> meters)
    /// and shifts model geometry back to the local origin (0, 0, 0) to eliminate 32-bit/64-bit floating point precision jitter.
    /// </summary>
    /// <param name="model">The IFC model to check and recenter.</param>
    /// <param name="offset">Output parameter receiving the negative offset vector that was applied.</param>
    /// <param name="thresholdDistance">Distance from origin above which coordinates are recentered (default: 10,000 meters).</param>
    /// <returns>True if coordinates were recentered; otherwise false.</returns>
    public static bool ResetCoordinates(IfcModel model, out IfcVector3 offset, double thresholdDistance = 10000.0)
    {
        ArgumentNullException.ThrowIfNull(model);

        offset = IfcVector3.Zero;
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        int vertexCount = 0;

        foreach (var element in model.AllElements)
        {
            var mesh = element.GetEffectiveMesh();
            if (mesh is null) continue;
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

        double distFromOrigin = Math.Sqrt(center.X * center.X + center.Y * center.Y);
        if (distFromOrigin < thresholdDistance)
        {
            return false;
        }

        // Shift X and Y towards local origin (preserve Z elevation)
        offset = new IfcVector3(-center.X, -center.Y, 0.0);
        OffsetCoordinates(model, offset);
        return true;
    }

    /// <summary>
    /// Extracts a subset of elements matching an <see cref="IfcSelector"/> query string into a new, self-contained IFC model.
    /// </summary>
    /// <remarks>Missing, empty, and repeated element GlobalIds are replaced in the extracted model.</remarks>
    public static IfcModel Extract(IfcModel source, string query, string? newProjectName = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(query);

        var selector = IfcSelector.Parse(query);
        return Extract(source, e => selector.Matches(e, source), newProjectName);
    }

    /// <summary>
    /// Extracts a subset of elements matching a predicate function into a new, self-contained IFC model.
    /// Preserves spatial storeys, project units, materials, and property sets of extracted elements.
    /// </summary>
    /// <remarks>Missing, empty, and repeated element GlobalIds are replaced in the extracted model.</remarks>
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
            RepresentationImportWarnings = source.RepresentationImportWarnings,
            SkippedRepresentationItems = source.SkippedRepresentationItems,
            RepresentationImportSummary = source.RepresentationImportSummary,
        };
        target.Storeys.Clear();

        int nextId = 1;
        var globalIds = new HashSet<string>(StringComparer.Ordinal);
        var replacements = new List<IfcElement>();

        var elementCopies = new Dictionary<IfcElement, IfcElement>();
        foreach (var srcStorey in source.Storeys)
        {
            var matchedElements = srcStorey.Elements.Where(predicate).ToList();
            if (matchedElements.Count == 0) continue;

            var targetStorey = new IfcBuildingStorey
            {
                Name = srcStorey.Name,
                Elevation = srcStorey.Elevation,
                ElevationOmitted = srcStorey.ElevationOmitted,
            };

            foreach (var elem in matchedElements)
            {
                var clone = CloneElement(elem, nextId++, globalIds, replacements);
                targetStorey.Elements.Add(clone);
                elementCopies.TryAdd(elem, clone);
            }

            target.RegisterStorey(targetStorey);
        }

        AssignReplacementGlobalIds(globalIds, replacements);
        CopyPorts([elementCopies], globalIds, ref nextId);
        return target;
    }

    /// <summary>
    /// Merges multiple IFC models into a single coordinated model, reconciling storeys by name/elevation
    /// and assigning unique, non-colliding entity IDs.
    /// </summary>
    /// <remarks>
    /// With multiple inputs, the first element with a given GlobalId keeps it. Later duplicates and elements with a
    /// missing or empty GlobalId get new IDs in the merged model before saving.
    /// Port hosts must use the first model's length unit; their geometry and port placements are not converted.
    /// With one input, returns the original model unchanged, without repairing GlobalIds.
    /// </remarks>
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
        foreach (var model in modelList)
        {
            if (model.LengthUnit != baseModel.LengthUnit &&
                model.Storeys.Any(storey => storey.Elements.Any(element => element.Ports.Count > 0)))
            {
                throw new NotSupportedException($"Cannot merge port hosts from '{model.ProjectName}' in length unit " +
                    $"{model.LengthUnit} into {baseModel.LengthUnit}: host geometry and port placements are not converted.");
            }
        }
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
            RepresentationImportWarnings = Array.AsReadOnly(modelList.SelectMany(m => m.RepresentationImportWarnings).ToArray()),
            SkippedRepresentationItems = Array.AsReadOnly(modelList.SelectMany(m => m.SkippedRepresentationItems).ToArray()),
            RepresentationImportSummary = IfcRepresentationImportSummary.Combine(modelList.Select(m => m.RepresentationImportSummary)),
        };
        merged.Storeys.Clear();

        int nextId = 1;
        var globalIds = new HashSet<string>(StringComparer.Ordinal);
        var replacements = new List<IfcElement>();

        // Length unit in which each merged storey's elevation was recorded. Elevations are kept as read,
        // so they are only comparable with elevations of the same unit.
        var storeyUnits = new Dictionary<IfcBuildingStorey, IfcLengthUnit>(ReferenceEqualityComparer.Instance);

        // Names of the input storeys put on each merged storey, so that later inputs find it by any of them.
        var storeyNames = new Dictionary<IfcBuildingStorey, HashSet<string>>(ReferenceEqualityComparer.Instance);

        var elementCopiesByInput = new List<Dictionary<IfcElement, IfcElement>>();
        foreach (var model in modelList)
        {
            var elementCopies = new Dictionary<IfcElement, IfcElement>();
            elementCopiesByInput.Add(elementCopies);
            merged.TypeProducts.AddRange(model.TypeProducts);
            // The merged storey found for each storey of this input, and the input's storey name that has taken
            // each one: no other name of the same input joins it by elevation.
            var targets = new IfcBuildingStorey?[model.Storeys.Count];
            var taken = new Dictionary<IfcBuildingStorey, string>(ReferenceEqualityComparer.Instance);

            bool Free(IfcBuildingStorey target, string name) =>
                !taken.TryGetValue(target, out var other) || other.Equals(name, StringComparison.OrdinalIgnoreCase);

            void Assign(int index, IfcBuildingStorey target)
            {
                targets[index] = target;
                taken[target] = model.Storeys[index].Name;
                storeyNames[target].Add(model.Storeys[index].Name);
            }

            // A merged storey of the same name always matches, whatever its elevation.
            for (int i = 0; i < targets.Length; i++)
            {
                var name = model.Storeys[i].Name;
                if (merged.Storeys.Find(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } named)
                    Assign(i, named);
            }

            // Then a name that an earlier input gave to a storey matched by elevation.
            for (int i = 0; i < targets.Length; i++)
            {
                var name = model.Storeys[i].Name;
                if (targets[i] is null &&
                    merged.Storeys.Find(s => Free(s, name) && storeyNames[s].Contains(name)) is { } known)
                    Assign(i, known);
            }

            // Then elevations within 50mm, nearest first, when both are recorded and in the same length unit.
            double tolerance = 0.05 / model.LengthUnit.MetresPerUnit();
            var nearby =
                from i in Enumerable.Range(0, targets.Length)
                let storey = model.Storeys[i]
                where targets[i] is null && !storey.ElevationOmitted
                from target in merged.Storeys
                where !target.ElevationOmitted && storeyUnits[target] == model.LengthUnit
                let distance = Math.Abs(target.Elevation - storey.Elevation)
                where distance < tolerance
                orderby distance
                select (Index: i, Target: target);
            foreach (var (i, target) in nearby)
            {
                if (targets[i] is null && Free(target, model.Storeys[i].Name))
                    Assign(i, target);
            }

            for (int i = 0; i < targets.Length; i++)
            {
                var storey = model.Storeys[i];
                // A namesake earlier in this input may just have created the storey.
                var targetStorey = targets[i] ??
                    merged.Storeys.Find(s => s.Name.Equals(storey.Name, StringComparison.OrdinalIgnoreCase));

                if (targetStorey is null)
                {
                    targetStorey = new IfcBuildingStorey
                    {
                        Name = storey.Name,
                        Elevation = storey.Elevation,
                        ElevationOmitted = storey.ElevationOmitted,
                    };
                    merged.RegisterStorey(targetStorey);
                    storeyUnits[targetStorey] = model.LengthUnit;
                    storeyNames[targetStorey] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { storey.Name };
                }

                foreach (var elem in storey.Elements)
                {
                    var clone = CloneElement(elem, nextId++, globalIds, replacements);
                    merged.AddElement(clone, targetStorey);
                    elementCopies.TryAdd(elem, clone);
                }
            }
        }

        AssignReplacementGlobalIds(globalIds, replacements);
        CopyPorts(elementCopiesByInput, globalIds, ref nextId);
        // Sort storeys by elevation ascending
        merged.Storeys.Sort((a, b) => a.Elevation.CompareTo(b.Elevation));
        return merged;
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

    private static void CopyPorts(IReadOnlyList<Dictionary<IfcElement, IfcElement>> elementsByInput, HashSet<string> globalIds,
        ref int nextId)
    {
        var ports = new Dictionary<IfcDistributionPort, List<(IfcDistributionPort Copy, Dictionary<IfcElement, IfcElement> Input)>>();
        foreach (var elements in elementsByInput)
            CopyPortHosts(elements, globalIds, ref nextId, ports);

        // Match the nth copy of an endpoint to the nth copy of its peer. In particular, supplying the same
        // input twice creates two independent networks; it must not link the second copy back to the first.
        foreach (var (source, copies) in ports)
        {
            for (int ordinal = 0; ordinal < copies.Count; ordinal++)
            {
                var (copy, _) = copies[ordinal];
                copy.CopyConnectionsFrom(source, link =>
                {
                    if (Find(link.Relating) is not { } relating || Find(link.Related) is not { } related)
                    {
                        WarnOmittedLink(copy.HostElement!, link.Relating, link.Related);
                        return null;
                    }
                    var realizing = link.RealizingElement is { } element
                        ? relating.Input.GetValueOrDefault(element) ?? related.Input.GetValueOrDefault(element) : null;
                    if (realizing is null && link.RealizingElementSourceId is int id)
                    {
                        string label = link.RealizingElement is { } omitted ? $"'{omitted.Name}' (source #{id})" : $"source #{id}";
                        copy.HostElement!.AddUnimportedPortWarning(
                            $"IFC port connection '{relating.Copy.Name}' to '{related.Copy.Name}' omits RealizingElement {label} because it was not copied.");
                    }
                    return link with { Relating = relating.Copy, Related = related.Copy, RealizingElement = realizing,
                        RealizingElementSourceId = realizing is not null ? link.RealizingElementSourceId : null };
                }, peer =>
                {
                    if (Find(peer) is { } mapped) return mapped.Copy;
                    WarnOmittedLink(copy.HostElement!, source, peer);
                    return null;
                });

                (IfcDistributionPort Copy, Dictionary<IfcElement, IfcElement> Input)? Find(IfcDistributionPort port) =>
                    ports.TryGetValue(port, out var peers) && ordinal < peers.Count ? peers[ordinal] : null;
            }
        }

        static void WarnOmittedLink(IfcElement host, IfcDistributionPort first, IfcDistributionPort second) =>
            host.AddUnimportedPortWarning($"IFC port connection between '{first.Name}' and '{second.Name}' was omitted because an endpoint was not copied.");
    }

    private static void CopyPortHosts(Dictionary<IfcElement, IfcElement> elements, HashSet<string> globalIds,
        ref int nextId,
        Dictionary<IfcDistributionPort, List<(IfcDistributionPort Copy, Dictionary<IfcElement, IfcElement> Input)>> ports)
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
                var copy = new IfcDistributionPort(port.Name, port.FlowDirection, port.Position, port.Direction, port.SystemType)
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
                copies.Add((copy, elements));
            }
            // These operations do not copy openings, or fillings that are reachable only through openings.
            foreach (var opening in source.Openings)
            {
                ReportOmittedHost(opening, host);
                if (opening.Filling is { } filling && !elements.ContainsKey(filling)) ReportOmittedHost(filling, host);
            }
        }

        static void ReportOmittedHost(IfcElement omitted, IfcElement retained)
        {
            if (omitted.UnimportedPortWarnings is { } warnings)
                foreach (var warning in warnings) retained.AddUnimportedPortWarning(warning);
            if (omitted.Ports.Count > 0)
                retained.AddUnimportedPortWarning($"IFC ports and connections on '{omitted.Name}' were omitted because their host was not copied.");
        }
    }

    private static IfcElement CloneElement(IfcElement source, int newId, HashSet<string> globalIds, List<IfcElement> replacements)
    {
        var clone = new IfcElement
        {
            Id = newId,
            Name = source.Name,
            Description = source.Description,
            ObjectType = source.ObjectType,
            IfcType = source.IfcType,
            GlobalId = source.GlobalId,
            Tag = source.Tag,
            TypeProduct = source.TypeProduct,
            Material = source.AssignedMaterial,
            SurfaceMaterial = source.SurfaceMaterial,
            Mesh = source.Mesh is not null ? IfcMesh.Create(
                newId,
                source.Mesh.Name,
                new List<IfcVector3>(source.Mesh.Vertices),
                new List<int>(source.Mesh.Indices)) : null,
            Solid = source.Solid,
            RevolvedSolid = source.RevolvedSolid,
            BooleanResult = source.BooleanResult,
            HasUnwritableBooleanBody = source.HasUnwritableBooleanBody,
            // Openings are not cloned, so their unsupported ports go with the element they void.
            UnsupportedPortNestingId = source.UnsupportedPortNestingId ??
                source.Openings.Select(opening => opening.UnsupportedPortNestingId).FirstOrDefault(id => id.HasValue),
            UnimportedPortWarnings = source.UnimportedPortWarnings is { } warnings ? new(warnings, StringComparer.Ordinal) : null,
        };

        if (string.IsNullOrEmpty(clone.GlobalId) || !globalIds.Add(clone.GlobalId))
            replacements.Add(clone);

        foreach (var pset in source.PropertySets)
        {
            var psetClone = new IfcPropertySet(pset.Name) { Description = pset.Description };
            foreach (var p in pset.Properties)
            {
                psetClone.Properties.Add(new IfcPropertySingleValue
                {
                    Name = p.Name,
                    Description = p.Description,
                    Value = p.Value,
                    Type = p.Type,
                    ImportedNominalType = p.ImportedNominalType,
                    ImportedStepValue = p.ImportedStepValue,
                    ImportedValue = p.ImportedValue,
                    ImportedSchema = p.ImportedSchema,
                    ImportedUnitFactor = p.ImportedUnitFactor,
                    ImportedUnit = p.ImportedUnit,
                });
            }
            clone.PropertySets.Add(psetClone);
        }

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
    /// Uniformly scales all 3D mesh vertices across all elements in the model by a specified scaling factor (e.g. 0.001 to convert mm to m).
    /// </summary>
    public static void ScaleModel(IfcModel model, double scaleFactor)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (Math.Abs(scaleFactor - 1.0) < 1e-9) return;

        foreach (var element in model.AllElements)
        {
            if (element.Mesh is not null && element.Mesh.Vertices.Count > 0)
            {
                var newVerts = new List<IfcVector3>(element.Mesh.Vertices.Count);
                for (int i = 0; i < element.Mesh.Vertices.Count; i++)
                {
                    newVerts.Add(element.Mesh.Vertices[i] * scaleFactor);
                }

                element.Mesh = IfcMesh.Create(
                    element.Mesh.Id,
                    element.Mesh.Name,
                    newVerts,
                    element.Mesh.Indices);
            }
        }

        // Also scale storey elevations; an omitted one stays omitted
        foreach (var s in model.Storeys.Where(s => !s.ElevationOmitted))
        {
            s.Elevation *= scaleFactor;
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
        int updated = 0;

        foreach (var element in model.AllElements)
        {
            if (selector.Matches(element, model))
            {
                var pset = element.GetOrCreatePropertySet(psetName);
                foreach (var (k, v) in properties)
                {
                    var prop = pset.Properties.Find(p => p.Name.Equals(k, StringComparison.OrdinalIgnoreCase));
                    if (prop is not null)
                    {
                        prop.Value = v;
                    }
                    else
                    {
                        pset.Add(k, v);
                    }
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
        int updated = 0;

        foreach (var element in model.AllElements)
        {
            if (selector.Matches(element, model))
            {
                var pset = element.GetOrCreatePropertySet(psetName);
                var prop = pset.Properties.Find(p => p.Name.Equals(propName, StringComparison.OrdinalIgnoreCase));
                if (prop is not null)
                {
                    prop.Value = value;
                }
                else
                {
                    pset.Add(propName, value);
                }
                updated++;
            }
        }

        return updated;
    }
}
