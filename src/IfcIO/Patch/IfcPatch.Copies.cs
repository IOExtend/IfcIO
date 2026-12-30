using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO.Patch;

public static partial class IfcPatch
{
    // What the copies of all inputs share in the output model
    private sealed class CopyOutput
    {
        internal int NextId = 1;
        internal readonly HashSet<string> GlobalIds = new(StringComparer.Ordinal);
        internal readonly List<IfcElement> Replacements = [];
        internal bool HasSiteTerrain;
    }

    // The copies of one input. A model passed twice gets two, so that the links of each stay within it. The scale converts
    // the input's lengths to the output's length unit.
    private sealed class ModelCopy(IfcModel source, CopyOutput output, IfcSchema schema, double scale = 1,
        string? retainedSiteId = null)
    {
        internal readonly Dictionary<IfcElement, IfcElement> Elements = [];
        internal double Scale => scale;
        private readonly List<(IfcElement Source, IfcElement Copy)> _repeatedHosts = [];
        private readonly Dictionary<IfcMaterialLayerSet, IfcMaterialLayerSet> _layerSets = new();
        private readonly Dictionary<IfcMaterialProfileSet, IfcMaterialProfileSet> _profileSets = new();
        private readonly Dictionary<IfcProfileDef, IfcProfileDef> _materialProfileDefs = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<IfcTypeProduct, IfcTypeProduct> _types = new();
        // A property that occurrences or groups of this input share is copied once
        private readonly PropertyCopies _properties = new();

        // A filling that a storey lists is copied as that storey's element; any other is held only by its opening.
        // Built only for an input that has fillings, so that copying from a flat model does not grow with its size.
        private HashSet<IfcElement>? _listed;

        private bool IsListed(IfcElement element) => (_listed ??= source.AllElements.ToHashSet()).Contains(element);

        // Copies an element or a space with its openings and the fillings that only they hold. An element listed twice
        // gets two copies, so that each has its own GlobalId; links go to the first.
        internal IfcElement Copy(IfcElement element, bool keepSiteIdentity = false)
        {
            var copy = CopyOccurrence(element, keepSiteIdentity && source.SharesSiteIdentity(element));
            if (!Elements.TryAdd(element, copy) && element.Openings.Count > 0)
            {
                // A second host owns a second opening and filling, even when the original filling is listed.
                // Keep the first-copy map for groups, boundaries and links outside this graph.
                _repeatedHosts.Add((element, copy));
                return copy;
            }
            foreach (var opening in element.Openings)
            {
                copy.Openings.Add((IfcOpeningElement)(Elements.GetValueOrDefault(opening) ?? Copy(opening)));
                if (opening.Filling is { } filling && !IsListed(filling) && !Elements.ContainsKey(filling)) Copy(filling);
            }
            return copy;
        }

        private IfcElement CopyOccurrence(IfcElement element, bool sharesSiteIdentity = false)
        {
            var copy = scale == 1 ? CloneElement(element, output.NextId++, _properties) : ScaledClone(element, output.NextId++, _properties, scale, schema);
            if (scale != 1) ConvertMaterials(element, copy);
            if (element.MaterialIsInherited) copy.MarkInheritedMaterial();
            if (sharesSiteIdentity)
            {
                // Only the first copy represents the retained site's terrain. FinishCopies settles its ID.
                if (output.HasSiteTerrain) output.Replacements.Add(copy);
                output.HasSiteTerrain = true;
            }
            // A later input's native terrain of the same site needs its own ID, even if the first input has no Body.
            // Do not reserve the site's ID here: a real occurrence with that ID still takes precedence.
            else if (string.IsNullOrEmpty(copy.GlobalId) ||
                (copy.GlobalId == retainedSiteId && source.SharesSiteIdentity(element)) ||
                !output.GlobalIds.Add(copy.GlobalId))
                output.Replacements.Add(copy);
            return copy;
        }

        private double ScaleMaterialLength(double length, string name)
        {
            double converted = length * scale;
            if (!double.IsFinite(converted) || (converted == 0 && length != 0))
                throw new InvalidDataException($"Converting material layer lengths for '{name}' exceeds the numeric range.");
            return converted;
        }

        private IfcMaterialLayerSet ConvertLayerSet(IfcMaterialLayerSet source)
        {
            if (_layerSets.TryGetValue(source, out var set)) return set;
            set = ScaleMaterialLayerSet(source, scale);
            _layerSets.Add(source, set);
            return set;
        }

        private IfcMaterialProfileSet ConvertProfileSet(IfcMaterialProfileSet source)
        {
            if (_profileSets.TryGetValue(source, out var set)) return set;
            try
            {
                set = new IfcMaterialProfileSet(source.Name, source.MaterialProfiles.Select(member => new IfcMaterialProfile(
                    ConvertMaterialProfile(member),
                    member.Material, member.Name)
                {
                    Description = member.Description,
                    Category = member.Category,
                    Priority = member.Priority,
                    ProfileXAxis = member.ProfileXAxis,
                    IsCurveProfile = member.IsCurveProfile,
                    OmittedPrioritySourceId = member.OmittedPrioritySourceId,
                }))
                {
                    Description = source.Description,
                    CompositeProfile = source.CompositeProfile,
                    OmittedCompositeProfile = source.OmittedCompositeProfile,
                    UnsupportedMemberId = source.UnsupportedMemberId,
                };
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"Cannot convert material profile set '{source.Name}': {ex.Message}", ex);
            }
            set.UnsupportedMemberMaterials.AddRange(source.UnsupportedMemberMaterials);
            _profileSets.Add(source, set);
            return set;
        }

        private IfcProfileDef ConvertMaterialProfile(IfcMaterialProfile member)
        {
            var source = member.Profile;
            if (!_materialProfileDefs.TryGetValue(source, out var profile))
            {
                profile = IfcGeometryScaling.Scale(source, scale, requireRepresentableLengths: true) ??
                    throw new InvalidDataException($"Material profile '{member.Name}' cannot be converted to the merged project's length unit.");
                _materialProfileDefs.Add(source, profile);
            }
            return profile;
        }

        internal IfcTypeProduct ConvertType(IfcTypeProduct type)
        {
            if (scale == 1 || (type.MaterialLayerSet is null && type.MaterialProfileSet is null)) return type;
            if (!_types.TryGetValue(type, out var copy))
                _types.Add(type, copy = type.WithMaterialSets(
                    type.MaterialLayerSet is { } layers ? ConvertLayerSet(layers) : null,
                    type.MaterialProfileSet is { } profiles ? ConvertProfileSet(profiles) : null));
            return copy;
        }

        // The material sets of a copy in the unit of the merged model, shared with its type and with the other copies
        private void ConvertMaterials(IfcElement element, IfcElement copy)
        {
            if (element.TypeProduct is { } type) copy.TypeProduct = ConvertType(type);
            if (element.MaterialLayerSet is { } usage)
            {
                copy.MaterialLayerSet = ScaleMaterialLayerUsage(usage, ConvertLayerSet(usage.ForLayerSet), scale);
                if (ReferenceEquals(usage, element.LayerUsageWithLostPlanes))
                    copy.LayerUsageWithLostPlanes = copy.MaterialLayerSet;
            }
            if (element.MaterialProfileSet is { } profileUsage)
                copy.MaterialProfileSet = new IfcMaterialProfileSetUsage(ConvertProfileSet(profileUsage.ForProfileSet))
                {
                    IsBareSet = profileUsage.IsBareSet,
                    LengthNormalizationWarning = profileUsage.LengthNormalizationWarning,
                    StoredCardinalPoint = profileUsage.StoredCardinalPoint,
                    ReferenceExtent = profileUsage.ReferenceExtent is double extent
                        ? ScaleMaterialLength(extent, element.Name) : null,
                };
            // An authored sweep and material member may start with the same object and no STEP identity.
            if (copy.Solid is { } sweep && element.Solid is { } original &&
                _materialProfileDefs.TryGetValue(original.Profile, out var section))
                sweep.Profile = section;
        }

        internal bool HasRepeatedOpeningGraphs => _repeatedHosts.Count > 0;

        internal IEnumerable<Dictionary<IfcElement, IfcElement>> CopyRepeatedOpeningGraphs(IfcModel target,
            Dictionary<IfcElement, IfcBuildingStorey> listedCopies)
        {
            // At this point Elements also tells us whether Extract kept a listed filling.
            foreach (var (element, copy) in _repeatedHosts)
            {
                var graph = new Dictionary<IfcElement, IfcElement> { [element] = copy };
                CopyOwnedOpenings(element, copy, graph, target, listedCopies);
                yield return graph;
            }
        }

        private void CopyOwnedOpenings(IfcElement element, IfcElement copy, Dictionary<IfcElement, IfcElement> graph,
            IfcModel target, Dictionary<IfcElement, IfcBuildingStorey> listedCopies)
        {
            foreach (var opening in element.Openings)
                copy.Openings.Add((IfcOpeningElement)CopyOwned(opening));
            if (element is IfcOpeningElement { Filling: { } filling } && Elements.TryGetValue(filling, out var firstFilling))
                ((IfcOpeningElement)copy).Filling = CopyOwned(filling, listedCopies.GetValueOrDefault(firstFilling));

            IfcElement CopyOwned(IfcElement owned, IfcBuildingStorey? storey = null)
            {
                if (graph.TryGetValue(owned, out var existing)) return existing;
                var ownedCopy = CopyOccurrence(owned);
                graph.Add(owned, ownedCopy);
                // The element loop writes a listed filling's own openings. Keep it on its original target storey.
                if (storey is not null)
                {
                    target.AddElement(ownedCopy, storey);
                    // Contained as the first copy is. Putting it into its opening then treats a retained container
                    // as it does for the first copy, so that this one follows its own host.
                    KeepContainerOfFirstCopy(Elements[owned], ownedCopy);
                }
                CopyOwnedOpenings(owned, ownedCopy, graph, target, listedCopies);
                return ownedCopy;
            }
        }

        // Links the copies once every element of the input is copied. Links to what was not copied are left out.
        internal void Link(IfcModel target, bool keepEmptyGroups)
        {
            var virtualTargets = new Dictionary<IfcVirtualBoundaryTarget, IfcVirtualBoundaryTarget>(ReferenceEqualityComparer.Instance);
            foreach (var (element, copy) in Elements)
            {
                if (element is IfcOpeningElement { Filling: { } filling })
                    ((IfcOpeningElement)copy).Filling = Elements.GetValueOrDefault(filling);
                if (element is not IfcSpace space || copy is not IfcSpace copiedSpace) continue;
                if (space.OmittedBoundaryWarnings is { } warnings) copiedSpace.OmittedBoundaryWarnings = [.. warnings];
                foreach (var boundary in space.Boundaries)
                {
                    IfcElement? related = null;
                    if (boundary.RelatedBuildingElement is { } bounding && !Elements.TryGetValue(bounding, out related)) continue;
                    IfcVirtualBoundaryTarget? virtualTarget = null;
                    if (boundary.RelatedBuildingElement is null && boundary.PhysicalOrVirtual != IfcPhysicalOrVirtual.Physical &&
                        boundary.ImportedVirtualTarget is { } imported && !virtualTargets.TryGetValue(imported, out virtualTarget))
                    {
                        string id = imported.GlobalId;
                        while (!output.GlobalIds.Add(id)) id = IfcGuid.NewGuid();
                        virtualTarget = imported with { GlobalId = id };
                        virtualTargets.Add(imported, virtualTarget);
                    }
                    copiedSpace.Boundaries.Add(new IfcSpaceBoundary
                    {
                        Name = boundary.Name,
                        Description = boundary.Description,
                        PhysicalOrVirtual = boundary.PhysicalOrVirtual,
                        InternalOrExternal = boundary.InternalOrExternal,
                        ImportedExternalKind = boundary.ImportedExternalKind,
                        RelatedBuildingElement = related,
                        ImportedVirtualTarget = virtualTarget,
                        ImportedConnectionGeometryId = boundary.ImportedConnectionGeometryId,
                        ConnectionGeometry = scale != 1 && boundary.ConnectionGeometry is { } mesh
                            ? ScaleMesh(mesh, mesh.Id, scale, space.Name) : boundary.ConnectionGeometry,
                    });
                }
            }

            CopyGroups(source.Groups, target.Groups, group => new IfcGroup(group.Name, group.Description), keepEmptyGroups);
            CopyGroups(source.Systems, target.Systems, system => new IfcSystem(system.Name, system.SystemType)
            {
                Description = system.Description,
                PredefinedType = system.PredefinedType,
            }, keepEmptyGroups);
            CopyGroups(source.Zones, target.Zones, zone => new IfcZone(zone.Name, zone.ZoneType) { Description = zone.Description },
                keepEmptyGroups);
        }

        private void CopyGroups<T>(List<T> groups, List<T> targets, Func<T, T> create, bool keepEmpty) where T : IfcGroup
        {
            foreach (var group in groups)
            {
                var copy = create(group);
                copy.Elements.AddRange(group.Elements.Select(member => Elements.GetValueOrDefault(member)).OfType<IfcElement>());
                if (group is IfcZone zone)
                    ((IfcZone)(IfcGroup)copy).Spaces.AddRange(zone.Spaces.Select(space => Elements.GetValueOrDefault(space)).OfType<IfcSpace>());
                // An extract keeps a group only when it keeps one of its members; a merge keeps every group.
                if (!keepEmpty && copy.Elements.Count == 0 && copy is not IfcZone { Spaces.Count: > 0 }) continue;
                copy.PropertySets.AddRange(group.PropertySets.Select(_properties.CopySet));
                copy.OmittedQuantitySetNames = group.OmittedQuantitySetNames;
                string? id = group.GlobalId;
                while (string.IsNullOrEmpty(id) || !output.GlobalIds.Add(id)) id = IfcGuid.NewGuid();
                copy.GlobalId = id;
                targets.Add(copy);
            }
        }
    }
}
