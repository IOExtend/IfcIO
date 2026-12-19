using System.Globalization;

namespace IfcIO;

/// <summary>
/// A representation item, or a whole representation, that an element's import left out, with the element
/// it belongs to and the reason. The element's other items are still imported.
/// </summary>
/// <param name="ElementId">STEP entity ID of the product whose shape lists the representation.</param>
/// <param name="ElementGlobalId">GlobalId of the product, as imported.</param>
/// <param name="ElementName">Name of the product, or its IFC type name when it has none.</param>
/// <param name="ElementType">STEP entity type of the product, such as <c>IFCWALL</c>.</param>
/// <param name="RepresentationId">STEP entity ID of the shape representation.</param>
/// <param name="ItemId">STEP entity ID of the item, or null if the whole representation is missing.</param>
/// <param name="ItemType">STEP entity type of the item, or null if the referenced entity is missing.</param>
/// <param name="Reason">Why the item was left out, for example an unsupported entity type or an unreadable profile.</param>
public sealed record IfcSkippedRepresentationItem(
    int ElementId,
    string? ElementGlobalId,
    string? ElementName,
    string? ElementType,
    int RepresentationId,
    int? ItemId,
    string? ItemType,
    string Reason)
{
    /// <summary>The <c>RepresentationIdentifier</c> of the shape representation, such as <c>Body</c>, when known.</summary>
    public string? RepresentationIdentifier { get; init; }

    /// <summary>The <c>RepresentationType</c> of the shape representation, such as <c>SweptSolid</c>, when known.</summary>
    public string? RepresentationType { get; init; }

    /// <summary>Source model label or STEP header filename, when available.</summary>
    public string? SourceName { get; init; }

    /// <summary>One line naming the element, the representation, the item and the reason.</summary>
    public override string ToString()
    {
        var text = new System.Text.StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Element #{ElementId}");
        if (!string.IsNullOrEmpty(ElementName)) text.Append(" '").Append(Clean(ElementName)).Append('\'');
        var identity = new List<string>(2);
        if (!string.IsNullOrEmpty(ElementType)) identity.Add(Clean(ElementType));
        if (!string.IsNullOrEmpty(ElementGlobalId)) identity.Add("GlobalId " + Clean(ElementGlobalId));
        if (identity.Count > 0) text.Append(" (").Append(string.Join(", ", identity)).Append(')');

        text.Append(CultureInfo.InvariantCulture, $": representation #{RepresentationId}");
        var kind = new List<string>(2);
        if (!string.IsNullOrEmpty(RepresentationIdentifier)) kind.Add(Clean(RepresentationIdentifier));
        if (!string.IsNullOrEmpty(RepresentationType)) kind.Add(Clean(RepresentationType));
        if (kind.Count > 0) text.Append(" (").Append(string.Join(", ", kind)).Append(')');

        if (ItemId is int itemId)
        {
            text.Append(CultureInfo.InvariantCulture, $", skipped item #{itemId}");
            if (ItemType is not null) text.Append(" (").Append(Clean(ItemType)).Append(')');
        }
        else
        {
            text.Append(", skipped");
        }

        text.Append(": ").Append(Clean(Reason)).Append('.');
        if (!string.IsNullOrWhiteSpace(SourceName)) text.Append(" Source: ").Append(Clean(SourceName));
        return text.ToString();
    }

    // Names come from the file; keep one diagnostic on one line.
    private static string Clean(string value) =>
        value.Any(char.IsControl) ? new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray()) : value;
}
