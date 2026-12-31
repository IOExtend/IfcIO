using System.Globalization;
using IfcIO.Core;

namespace IfcIO;

public sealed partial class IfcModel
{
    /// <summary>Representation item types that <c>ParseRepresentationItem</c> can turn into geometry.</summary>
    private static readonly HashSet<string> ImportableItemTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "IFCFACETEDBREP", "IFCFACETEDBREPWITHVOIDS", "IFCFACEBASEDSURFACEMODEL", "IFCSHELLBASEDSURFACEMODEL",
        "IFCADVANCEDBREP", "IFCADVANCEDBREPWITHVOIDS", "IFCTRIANGULATEDFACESET", "IFCTRIANGULATEDIRREGULARNETWORK", "IFCPOLYGONALFACESET",
        "IFCEXTRUDEDAREASOLID", "IFCEXTRUDEDAREASOLIDTAPERED", "IFCREVOLVEDAREASOLID", "IFCREVOLVEDAREASOLIDTAPERED",
        "IFCSWEPTDISKSOLID", "IFCSWEPTDISKSOLIDPOLYGONAL",
        "IFCBOOLEANRESULT", "IFCBOOLEANCLIPPINGRESULT", "IFCMAPPEDITEM",
    };

    /// <summary>A representation item or representation that an element's import left out, before the element is known.</summary>
    private sealed record SkippedItem(
        int RepresentationId, string? RepresentationIdentifier, string? RepresentationType,
        int? ItemId, string? ItemType, string Reason);

    /// <summary>What reading the representations of one element, or one representation map, left out and merged.</summary>
    private sealed class ItemImportLog
    {
        private readonly HashSet<SkippedItem> _seen = [];

        public List<SkippedItem> Skipped { get; } = [];

        /// <summary>Items merged into a mesh; a mapped item counts its contents, not itself.</summary>
        public int ImportedItems { get; set; }
        public bool HasBooleanPreview { get; set; }

        /// <summary>Adds an item once however often the same representation map is used.</summary>
        public void AddSkipped(SkippedItem item)
        {
            if (_seen.Add(item)) Skipped.Add(item);
        }

        public void AddSkipped(ItemImportLog other)
        {
            foreach (var item in other.Skipped) AddSkipped(item);
        }

        public void Add(ItemImportLog other)
        {
            AddSkipped(other);
            ImportedItems += other.ImportedItems;
            HasBooleanPreview |= other.HasBooleanPreview;
        }
    }

    /// <summary>Marks the start of one product's geometry; items are logged until <see cref="EndElementImport"/>.</summary>
    private static void BeginElementImport(GeometryReadContext ctx) => ctx.ItemLog = new ItemImportLog();

    /// <summary>Turns the log of the product that was just read into diagnostics and totals.</summary>
    private static void EndElementImport(GeometryReadContext ctx, StepEntity product, string globalId, string name, bool hasGeometry)
    {
        var log = ctx.ItemLog;
        ctx.ItemLog = null;
        if (log is null) return;

        if (hasGeometry) ctx.ElementsWithGeometry++;
        ctx.ImportedItems += log.ImportedItems;
        if (log.Skipped.Count > 0) ctx.ElementsWithSkippedItems++;
        foreach (var skipped in log.Skipped)
        {
            if (skipped.ItemId is null)
            {
                ctx.MissingRepresentations++;
            }
            else
            {
                string key = skipped.ItemType ?? "missing entity";
                ctx.SkippedItemCounts[key] = ctx.SkippedItemCounts.GetValueOrDefault(key) + 1;
            }
            ctx.SkippedItems.Add(new IfcSkippedRepresentationItem(
                product.Id, globalId, name, product.Type,
                skipped.RepresentationId, skipped.ItemId, skipped.ItemType, skipped.Reason)
            {
                RepresentationIdentifier = skipped.RepresentationIdentifier,
                RepresentationType = skipped.RepresentationType,
            });
        }
    }

    private static SkippedItem MissingRepresentation(int representationId) =>
        new(representationId, null, null, null, null, "the representation does not exist in the file");

    private static SkippedItem SkipRecord(
        GeometryReadContext ctx, StepEntity representation, int itemId, StepEntity? item, IfcRepresentationImportWarning warning, string? emptyReason = null) =>
        new(representation.Id, representation.GetString(1), representation.GetString(2), itemId, item?.Type,
            item is null ? "the item does not exist in the file" : emptyReason ?? DescribeSkippedItem(ctx, item, warning));

    /// <summary>Says why a supported or unsupported item produced no mesh.</summary>
    private static string DescribeSkippedItem(GeometryReadContext ctx, StepEntity item, IfcRepresentationImportWarning warning)
    {
        // Reasons reported by the item's own reader are the most specific.
        if (ctx.SkipReasons.TryGetValue(item.Id, out string? reason)) return reason;
        if (!ImportableItemTypes.Contains(item.Type)) return $"unsupported representation item type {item.Type}";

        if (warning.SweptProfileId is int profileId)
        {
            if (warning.HasInvalidSweptProfileReference)
                return string.Create(CultureInfo.InvariantCulture, $"the swept area #{profileId} is not an IfcProfileDef");
            return warning.SweptProfileType is { } profileType
                ? string.Create(CultureInfo.InvariantCulture, $"the swept area #{profileId} ({profileType}) is an unsupported or invalid profile")
                : string.Create(CultureInfo.InvariantCulture, $"the swept area #{profileId} does not exist in the file");
        }

        return "the item has no readable geometry (its data is missing, invalid or unsupported)";
    }
}
