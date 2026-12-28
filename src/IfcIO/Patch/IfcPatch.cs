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
            }

            target.RegisterStorey(targetStorey);
        }

        AssignReplacementGlobalIds(globalIds, replacements);
        return target;
    }

    /// <summary>
    /// Merges multiple IFC models into a single coordinated model, reconciling storeys by name/elevation
    /// and assigning unique, non-colliding entity IDs.
    /// </summary>
    /// <remarks>
    /// The merged model has the first model's length unit. Elements of a model in another length unit are converted to
    /// it: their geometry, their storeys' elevations and their length quantities. Extrusions and revolutions stay
    /// parametric, with their profiles, depths and positions scaled, when their geometry can be preserved. A Boolean
    /// result, or a revolution whose axis contact changes on conversion, is converted as its triangulated mesh.
    /// Curved extrusions and revolutions are tessellated with 64 segments for mesh consumers.
    /// A Boolean body that cannot be evaluated is rejected rather than converted to an uncut operand.
    /// With multiple inputs, the first element with a given GlobalId keeps it. Later duplicates and elements with a
    /// missing or empty GlobalId get new IDs in the merged model before saving.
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

        double metresPerMergedUnit = merged.LengthUnit.MetresPerUnit();
        double tolerance = 0.05 / metresPerMergedUnit;

        // Names of the input storeys put on each merged storey, so that later inputs find it by any of them.
        var storeyNames = new Dictionary<IfcBuildingStorey, HashSet<string>>(ReferenceEqualityComparer.Instance);

        foreach (var model in modelList)
        {
            // Lengths of this model in the merged model's unit
            double scale = model.LengthUnit == merged.LengthUnit ? 1 : model.LengthUnit.MetresPerUnit() / metresPerMergedUnit;
            // Each type of this input converted once, so that its elements still share it
            var scaledTypes = new Dictionary<IfcTypeProduct, IfcTypeProduct>(ReferenceEqualityComparer.Instance);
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

            // Then recorded elevations within 50 mm, nearest first, compared in the merged model's unit.
            var nearby =
                from i in Enumerable.Range(0, targets.Length)
                let storey = model.Storeys[i]
                where targets[i] is null && !storey.ElevationOmitted
                from target in merged.Storeys
                where !target.ElevationOmitted
                let distance = Math.Abs(target.Elevation - storey.Elevation * scale)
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
                        Elevation = storey.Elevation * scale,
                        ElevationOmitted = storey.ElevationOmitted,
                    };
                    merged.RegisterStorey(targetStorey);
                    storeyNames[targetStorey] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { storey.Name };
                }

                foreach (var elem in storey.Elements)
                {
                    var clone = CloneElement(elem, nextId++, globalIds, replacements, scale, scaledTypes);
                    merged.AddElement(clone, targetStorey);
                }
            }
        }

        AssignReplacementGlobalIds(globalIds, replacements);
        // Sort storeys by elevation ascending
        merged.Storeys.Sort((a, b) => a.Elevation.CompareTo(b.Elevation));
        return merged;
    }

    private static void AssignReplacementGlobalIds(HashSet<string> globalIds, List<IfcElement> replacements,
        double scale = 1)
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

    private static IfcElement CloneElement(IfcElement source, int newId, HashSet<string> globalIds, List<IfcElement> replacements,
        double scale = 1, Dictionary<IfcTypeProduct, IfcTypeProduct>? scaledTypes = null)
    {
        if (scale != 1)
            return ScaledClone(source, newId, globalIds, replacements, scale,
                scaledTypes ?? new Dictionary<IfcTypeProduct, IfcTypeProduct>(ReferenceEqualityComparer.Instance));

        var clone = new IfcElement
        {
            Id = newId,
            Name = source.Name,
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
        };

        if (string.IsNullOrEmpty(clone.GlobalId) || !globalIds.Add(clone.GlobalId))
            replacements.Add(clone);

        foreach (var pset in source.PropertySets)
        {
            var psetClone = new IfcPropertySet(pset.Name);
            foreach (var p in pset.Properties)
            {
                psetClone.Properties.Add(new IfcPropertySingleValue
                {
                    Name = p.Name,
                    Value = p.Value,
                    Type = p.Type,
                    ImportedNominalType = p.ImportedNominalType,
                    ImportedStepValue = p.ImportedStepValue,
                    ImportedValue = p.ImportedValue,
                    ImportedSchema = p.ImportedSchema,
                    ImportedUnitFactor = p.ImportedUnitFactor,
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

    // A clone with its lengths multiplied by the scale: the body, and length quantities; areas and volumes are in
    // square and cubic metres whatever the length unit
    private static IfcElement ScaledClone(IfcElement source, int newId, HashSet<string> globalIds, List<IfcElement> replacements, double scale,
        Dictionary<IfcTypeProduct, IfcTypeProduct> scaledTypes)
    {
        if (source.HasUnwritableBooleanBody && source.BooleanResult is null)
            throw new InvalidDataException($"Element '{source.Name}' has a Boolean body that cannot be converted without losing operands.");

        // Prefer the sweeps the writer would use over imported display meshes, which may be coarse or stale.
        var revolution = source.RevolvedSolid;
        var writableRevolution = revolution is not null && IfcModel.CanWriteRevolution(revolution) ? revolution : null;
        var body = source.Solid?.ToMesh(64)
            ?? writableRevolution?.ToMesh(64, 64)
            ?? (source.BooleanResult is { } boolean ? GetBooleanMeshForConversion(source, boolean) : null)
            ?? source.Mesh ?? revolution?.ToMesh(64, 64);
        var clone = CloneElement(source, newId, globalIds, replacements);
        clone.Mesh = body is null ? null : ScaledMesh(body, newId, scale);
        clone.Solid = source.Solid is { } extrusion ? IfcGeometryScaling.Scale(extrusion, scale) : null;
        clone.RevolvedSolid = source.Solid is null && writableRevolution is not null
            ? IfcGeometryScaling.Scale(writableRevolution, scale) : null;
        clone.BooleanResult = null;
        foreach (var length in clone.QuantitySets.SelectMany(q => q.Quantities).OfType<IfcQuantityLength>())
            length.LengthValue *= scale;
        if (source.TypeProduct is { } type)
        {
            if (!scaledTypes.TryGetValue(type, out var scaledType)) scaledTypes[type] = scaledType = ScaledType(type, scale);
            clone.TypeProduct = scaledType;
        }
        return clone;
    }

    // A copy of a type with the lengths of its material layer or profile set multiplied by the scale. A profile set
    // with a profile that cannot be scaled is left out, and its material kept when it has one.
    private static IfcTypeProduct ScaledType(IfcTypeProduct source, double scale)
    {
        var type = new IfcTypeProduct
        {
            Name = source.Name,
            IfcType = source.IfcType,
            GlobalId = source.GlobalId,
            Description = source.Description,
            Tag = source.Tag,
            Material = source.Material,
            ImportedEntity = source.ImportedEntity,
            ImportedSchema = source.ImportedSchema,
            ImportedTail = source.ImportedTail,
        };
        type.PropertySets.AddRange(source.PropertySets);
        type.Classifications.AddRange(source.Classifications);
        if (source.MaterialLayerSet is { } layers)
        {
            type.MaterialLayerSet = new IfcMaterialLayerSet(layers.LayerSetName, layers.Layers.Select(layer =>
                new IfcMaterialLayer(layer.Material, layer.LayerThickness * scale, layer.IsVentilated, layer.Name)
                {
                    Description = layer.Description,
                })) { Description = layers.Description };
        }
        if (source.MaterialProfileSet is { } profiles)
        {
            var scaledProfiles = profiles.MaterialProfiles
                .Select(mp => IfcGeometryScaling.Scale(mp.Profile, scale) is { } profile
                    ? new IfcMaterialProfile(profile, mp.Material, mp.Name)
                    : null)
                .ToList();
            if (scaledProfiles.All(mp => mp is not null))
                type.MaterialProfileSet = new IfcMaterialProfileSet(profiles.Name, scaledProfiles!) { Description = profiles.Description };
            else if (type.Material is null &&
                     profiles.MaterialProfiles.Select(mp => mp.Material).OfType<IfcMaterial>().Distinct().ToList() is [var only])
                type.Material = only;
        }
        return type;
    }

    private static IfcMesh ScaledMesh(IfcMesh mesh, int id, double scale) =>
        IfcMesh.Create(id, mesh.Name, mesh.Vertices.Select(v => v * scale).ToList(), new List<int>(mesh.Indices));

    private static IfcMesh GetBooleanMeshForConversion(IfcElement source, IfcBooleanResult boolean)
    {
        InvalidDataException CannotConvert() =>
            new($"Element '{source.Name}' has a Boolean body that cannot be converted because the operation could not be evaluated.");

        if (boolean.EvaluatedOnImport == false || !boolean.HasRequiredOperands())
            throw CannotConvert();
        if (boolean.EvaluatedOnImport == true && source.Mesh is { } evaluated)
            return evaluated;

        bool unevaluated = false;
        var mesh = boolean.ToMesh(source.Name, null, _ => unevaluated = true);
        return unevaluated ? throw CannotConvert() : mesh;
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
