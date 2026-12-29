using IfcIO.Core;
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
        internal Dictionary<(IfcMaterialLayerSet Set, IfcLengthUnit Unit), IfcMaterialLayerSet>? ScaledLayerSets;
        internal Dictionary<(IfcMaterialProfileSet Set, IfcLengthUnit Unit), IfcMaterialProfileSet>? ScaledProfileSets;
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

        private IfcElement CloneOccurrence(IfcElement element)
        {
            int id = output.NextId++;
            if (scale == 1) return CloneElement(element, id);
            var clone = ScaledClone(element, id, scale, schema);
            if (element.MaterialLayerSet is { } usage)
            {
                var sets = output.ScaledLayerSets ??= [];
                var key = (usage.ForLayerSet, source.LengthUnit);
                if (!sets.TryGetValue(key, out var set))
                {
                    set = ScaleMaterialLayerSet(usage.ForLayerSet, scale);
                    sets.Add(key, set);
                }
                clone.MaterialLayerSet = new IfcMaterialLayerSetUsage(set,
                    ScaleMaterialLength(usage.OffsetFromReferenceLine, scale, "layer offset"),
                    usage.LayerSetDirection, usage.DirectionSense)
                {
                    IsBareSet = usage.IsBareSet,
                    ReferenceExtent = usage.ReferenceExtent is double extent ? ScaleMaterialLength(extent, scale, "layer reference extent") : null,
                    LengthNormalizationWarning = usage.LengthNormalizationWarning,
                };
                if (ReferenceEquals(clone.LayerUsageWithLostPlanes, usage))
                    clone.LayerUsageWithLostPlanes = clone.MaterialLayerSet;
            }
            if (element.MaterialProfileSet is { } profileUsage)
            {
                var sets = output.ScaledProfileSets ??= [];
                var key = (profileUsage.ForProfileSet, source.LengthUnit);
                if (!sets.TryGetValue(key, out var set))
                {
                    set = ScaleMaterialProfileSet(profileUsage.ForProfileSet, scale);
                    sets.Add(key, set);
                }
                clone.MaterialProfileSet = new IfcMaterialProfileSetUsage(set, profileUsage.CardinalPoint)
                {
                    CardinalPointOmitted = profileUsage.CardinalPointOmitted,
                    IsBareSet = profileUsage.IsBareSet,
                    ReferenceExtent = profileUsage.ReferenceExtent is double extent ? ScaleMaterialLength(extent, scale, "profile reference extent") : null,
                    LengthNormalizationWarning = profileUsage.LengthNormalizationWarning,
                };
            }
            return clone;
        }

        private IfcElement CopyOccurrence(IfcElement element, bool sharesSiteIdentity = false)
        {
            var copy = CloneOccurrence(element);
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
                copy.PropertySets.AddRange(group.PropertySets.Select(ClonePropertySet));
                copy.OmittedQuantitySetNames = group.OmittedQuantitySetNames;
                string? id = group.GlobalId;
                while (string.IsNullOrEmpty(id) || !output.GlobalIds.Add(id)) id = IfcGuid.NewGuid();
                copy.GlobalId = id;
                targets.Add(copy);
            }
        }
    }
}
