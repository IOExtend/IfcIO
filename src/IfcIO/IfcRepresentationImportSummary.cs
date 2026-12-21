using System.Globalization;

namespace IfcIO;

/// <summary>
/// Totals of the representation items read while importing the products of a model.
/// See <see cref="IfcModel.SkippedRepresentationItems"/> for the items behind the skipped counts.
/// </summary>
public sealed class IfcRepresentationImportSummary
{
    /// <summary>The summary of a model that was not read from a file.</summary>
    public static IfcRepresentationImportSummary Empty { get; } = new(0, 0, 0, 0, 0, new Dictionary<string, int>());

    internal IfcRepresentationImportSummary(
        int elementsWithGeometry,
        int elementsWithSkippedItems,
        int importedItems,
        int skippedItems,
        int missingRepresentations,
        IReadOnlyDictionary<string, int> skippedItemsByType)
    {
        ElementsWithGeometry = elementsWithGeometry;
        ElementsWithSkippedItems = elementsWithSkippedItems;
        ImportedItems = importedItems;
        SkippedItems = skippedItems;
        MissingRepresentations = missingRepresentations;
        SkippedItemsByType = skippedItemsByType;
    }

    /// <summary>Number of products that ended up with a mesh.</summary>
    public int ElementsWithGeometry { get; }

    /// <summary>Number of products with at least one skipped item or missing representation.</summary>
    public int ElementsWithSkippedItems { get; }

    /// <summary>
    /// Number of items merged into the mesh of a product. A mapped item counts the items of its representation map
    /// once for each use, and the mapped item itself not at all.
    /// </summary>
    public int ImportedItems { get; }

    /// <summary>Number of skipped items, not counting representations that are missing altogether.</summary>
    public int SkippedItems { get; }

    /// <summary>Number of shape representations that a product refers to but the file does not contain.</summary>
    public int MissingRepresentations { get; }

    /// <summary>
    /// Skipped items by STEP entity type, ordered by type name. Items whose entity is missing from the file are
    /// counted under <c>missing entity</c>.
    /// </summary>
    public IReadOnlyDictionary<string, int> SkippedItemsByType { get; }

    /// <summary>True when nothing was skipped and no representation was missing.</summary>
    public bool IsClean => SkippedItems == 0 && MissingRepresentations == 0;

    internal static IfcRepresentationImportSummary Combine(IEnumerable<IfcRepresentationImportSummary> summaries)
    {
        var byType = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int withGeometry = 0, withSkipped = 0, imported = 0, skipped = 0, missing = 0;
        foreach (var summary in summaries)
        {
            withGeometry += summary.ElementsWithGeometry;
            withSkipped += summary.ElementsWithSkippedItems;
            imported += summary.ImportedItems;
            skipped += summary.SkippedItems;
            missing += summary.MissingRepresentations;
            foreach (var (type, count) in summary.SkippedItemsByType) byType[type] = byType.GetValueOrDefault(type) + count;
        }
        return new IfcRepresentationImportSummary(withGeometry, withSkipped, imported, skipped, missing, byType);
    }

    /// <summary>One line with the counts, or an empty string when nothing was skipped.</summary>
    public override string ToString()
    {
        if (IsClean) return string.Empty;

        var parts = new List<string>(2);
        if (SkippedItems > 0)
        {
            string byType = string.Join(", ", SkippedItemsByType.Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key}: {pair.Value}")));
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{SkippedItems} representation item(s) skipped ({byType})"));
        }
        if (MissingRepresentations > 0)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{MissingRepresentations} missing representation(s)"));
        return string.Create(CultureInfo.InvariantCulture,
            $"{string.Join(", ", parts)} on {ElementsWithSkippedItems} element(s); {ImportedItems} item(s) imported into {ElementsWithGeometry} element(s) with geometry.");
    }
}
