using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using IfcIO.Model;

namespace IfcIO.Validation.Ids;

/// <summary>
/// High-performance buildingSMART Information Delivery Specification (IDS 1.0) compliance validator
/// for IFC models, directly mirroring the IfcOpenShell / IfcTester audit pipeline in pure managed .NET.
/// </summary>
public static class IfcIdsValidator
{
    private static readonly XNamespace IdsNs = "http://standards.buildingsmart.org/IDS";
    private static readonly XNamespace XsiNs = "http://www.w3.org/2001/XMLSchema-instance";

    /// <summary>
    /// Validates an <see cref="IfcModel"/> against an IDS 1.0 specification file (.ids).
    /// </summary>
    public static IfcIdsValidationReport ValidateFile(IfcModel model, string idsPath)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(idsPath);

        using var fs = File.OpenRead(idsPath);
        return Validate(model, fs);
    }

    /// <summary>
    /// Validates an <see cref="IfcModel"/> against an IDS XML stream.
    /// </summary>
    public static IfcIdsValidationReport Validate(IfcModel model, Stream idsXmlStream)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(idsXmlStream);

        var doc = XDocument.Load(idsXmlStream);
        return Validate(model, doc);
    }

    /// <summary>
    /// Validates an <see cref="IfcModel"/> against a loaded IDS <see cref="XDocument"/>.
    /// </summary>
    public static IfcIdsValidationReport Validate(IfcModel model, XDocument idsDoc)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(idsDoc);

        var infoElem = idsDoc.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("info", StringComparison.OrdinalIgnoreCase));
        string title = (string?)infoElem?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase)) ?? "IDS Compliance Audit";
        string? author = (string?)infoElem?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("author", StringComparison.OrdinalIgnoreCase));
        string? version = (string?)infoElem?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("version", StringComparison.OrdinalIgnoreCase)) ?? "1.0";

        var report = new IfcIdsValidationReport
        {
            Title = title,
            Author = author,
            IdsVersion = version,
        };

        var specElements = idsDoc.Descendants().Where(e => e.Name.LocalName.Equals("specification", StringComparison.OrdinalIgnoreCase)).ToList();
        report.TotalSpecifications = specElements.Count;

        var allElements = model.AllElements.ToList();

        foreach (var specElem in specElements)
        {
            string specName = (string?)specElem.Attribute("name") ?? "Unnamed Specification";
            var applicabilityElem = specElem.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("applicability", StringComparison.OrdinalIgnoreCase));
            var requirementsElem = specElem.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("requirements", StringComparison.OrdinalIgnoreCase));
            var occurrence = ReadSpecificationCardinality(specElem, applicabilityElem);

            // Reject unsupported constraints rather than silently dropping them before matching.
            if (HasPropertyRestriction(applicabilityElem))
            {
                report.Failures.Add(CreateRestrictionFailure(specName));
                report.FailedSpecifications++;
                continue;
            }

            // 1. Identify applicable elements
            int failureCountBefore = report.Failures.Count;
            var applicableElements = FindApplicableElements(allElements, applicabilityElem, specName, report.Failures);
            report.TotalApplicableElements += applicableElements.Count;

            if (occurrence == IdsCardinality.Prohibited)
            {
                // A prohibited specification fails for every applicable element; its requirements are ignored.
                foreach (var elem in applicableElements)
                {
                    report.Failures.Add(CreateFailure(elem, specName, "Applicability",
                        "Element matches the applicability of a prohibited specification"));
                }
            }
            else if (applicableElements.Count == 0)
            {
                if (occurrence == IdsCardinality.Required && report.Failures.Count == failureCountBefore)
                {
                    report.Failures.Add(new IfcIdsFailure
                    {
                        SpecificationName = specName,
                        ElementType = "Specification",
                        FacetType = "Applicability",
                        Message = "No element matches the applicability of a required specification",
                    });
                }
            }
            else if (requirementsElem is not null)
            {
                // 2. Evaluate requirements against applicable elements. A restricted property is reported once
                // and left out; the other requirements still apply.
                if (HasPropertyRestriction(requirementsElem)) report.Failures.Add(CreateRestrictionFailure(specName));
                foreach (var elem in applicableElements)
                {
                    EvaluateRequirements(elem, specName, requirementsElem, report.Failures);
                }
            }

            bool specPassed = report.Failures.Count == failureCountBefore;
            if (specPassed)
            {
                report.PassedSpecifications++;
            }
            else
            {
                report.FailedSpecifications++;
            }
        }

        return report;
    }

    private static List<IfcElement> FindApplicableElements(List<IfcElement> elements, XElement? applicabilityElem,
        string specName, List<IfcIdsFailure> failures)
    {
        if (applicabilityElem is null) return elements;

        var entityElems = applicabilityElem.Elements().Where(e => e.Name.LocalName.Equals("entity", StringComparison.OrdinalIgnoreCase)).ToList();
        var propElems = applicabilityElem.Elements().Where(e => e.Name.LocalName.Equals("property", StringComparison.OrdinalIgnoreCase)).ToList();
        var matElems = applicabilityElem.Elements().Where(e => e.Name.LocalName.Equals("material", StringComparison.OrdinalIgnoreCase)).ToList();

        var result = new List<IfcElement>();

        foreach (var elem in elements)
        {
            // If entity filters specified, element must match at least one entity filter
            if (entityElems.Count > 0)
            {
                bool matchesEntity = false;
                foreach (var ee in entityElems)
                {
                    string? nameVal = GetFacetValue(ee.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("name", StringComparison.OrdinalIgnoreCase)));
                    if (string.IsNullOrEmpty(nameVal) || nameVal == "*" ||
                        elem.IfcType.Equals(nameVal, StringComparison.OrdinalIgnoreCase) ||
                        elem.IfcType.StartsWith(nameVal, StringComparison.OrdinalIgnoreCase))
                    {
                        matchesEntity = true;
                        break;
                    }
                }
                if (!matchesEntity) continue;
            }

            // If property filters specified, element must match all property filters
            bool matchesProps = true;
            string? unknownProperty = null;
            foreach (var pe in propElems)
            {
                string? pset = GetFacetValue(pe.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("propertySet", StringComparison.OrdinalIgnoreCase)));
                string? baseName = GetFacetValue(pe.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("baseName", StringComparison.OrdinalIgnoreCase)));
                string? expectedVal = GetFacetValue(pe.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase)));

                if (HasProperty(elem, pset, baseName, expectedVal, DataType(pe), out _, out bool unconvertible, out _)) continue;
                if (unconvertible)
                {
                    unknownProperty ??= PropertyLabel(pset, baseName);
                    continue;
                }
                matchesProps = false;
                break;
            }
            if (!matchesProps) continue;

            // If material filter specified
            if (matElems.Count > 0)
            {
                bool matchesMat = false;
                foreach (var me in matElems)
                {
                    string? matVal = GetFacetValue(me.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase)));
                    if (elem.AssignedMaterial is { } material && (string.IsNullOrEmpty(matVal) || material.Name.Contains(matVal, StringComparison.OrdinalIgnoreCase)))
                    {
                        matchesMat = true;
                        break;
                    }
                }
                if (!matchesMat) continue;
            }

            if (unknownProperty is not null)
                failures.Add(CreateFailure(elem, specName, "Applicability",
                    $"Cannot determine applicability: property '{unknownProperty}' has a value that cannot be converted to SI"));
            else
                result.Add(elem);
        }

        return result;
    }

    private static void EvaluateRequirements(IfcElement elem, string specName, XElement requirementsElem, List<IfcIdsFailure> failures)
    {
        // 1. Property requirements
        var propReqs = requirementsElem.Elements().Where(e => IsProperty(e) && !IsRestricted(e));
        foreach (var pr in propReqs)
        {
            string? pset = GetFacetValue(pr.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("propertySet", StringComparison.OrdinalIgnoreCase)));
            string? baseName = GetFacetValue(pr.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("baseName", StringComparison.OrdinalIgnoreCase)));
            string? expectedVal = GetFacetValue(pr.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase)));

            if (string.IsNullOrEmpty(baseName)) continue;

            string label = PropertyLabel(pset, baseName);
            string? dataType = DataType(pr);
            bool matches = HasProperty(elem, pset, baseName, expectedVal, dataType,
                out var property, out bool unconvertible, out bool populated);
            string? msg = ReadCardinality(pr) switch
            {
                IdsCardinality.Required when property is null => $"Missing required property '{label}'",
                _ when !matches && unconvertible => $"Property '{label}' has a value that cannot be converted to SI",
                IdsCardinality.Required or IdsCardinality.Optional when property is IfcComplexProperty =>
                    $"Property '{label}' is complex and is not supported by IDS",
                IdsCardinality.Optional when !populated => null,
                IdsCardinality.Required or IdsCardinality.Optional when property is not null && !matches =>
                    $"Property '{label}' has value '{property}', expected '{expectedVal}'",
                IdsCardinality.Prohibited when matches => string.IsNullOrEmpty(expectedVal)
                    ? $"Prohibited property '{label}' is present"
                    : $"Property '{label}' has prohibited value '{property}'",
                _ => null,
            };

            if (msg is not null) failures.Add(CreateFailure(elem, specName, "Property", msg));
        }

        // 2. Material requirements
        var matReqs = requirementsElem.Elements().Where(e => e.Name.LocalName.Equals("material", StringComparison.OrdinalIgnoreCase));
        foreach (var mr in matReqs)
        {
            string? expectedMat = GetFacetValue(mr.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase)));
            var material = elem.AssignedMaterial;
            bool matches = material is not null &&
                (string.IsNullOrEmpty(expectedMat) || material.Name.Contains(expectedMat, StringComparison.OrdinalIgnoreCase));

            string? msg = ReadCardinality(mr) switch
            {
                IdsCardinality.Required when material is null =>
                    $"Element lacks required material assignment (expected '{expectedMat ?? "Any"}')",
                IdsCardinality.Required or IdsCardinality.Optional when material is not null && !matches =>
                    $"Material '{material.Name}' does not match required '{expectedMat}'",
                IdsCardinality.Prohibited when matches => string.IsNullOrEmpty(expectedMat)
                    ? $"Element has material '{material!.Name}' where materials are prohibited"
                    : $"Material '{material!.Name}' matches prohibited '{expectedMat}'",
                _ => null,
            };

            if (msg is not null) failures.Add(CreateFailure(elem, specName, "Material", msg));
        }

        // 3. Attribute requirements (Name, Description, Tag)
        var attrReqs = requirementsElem.Elements().Where(e => e.Name.LocalName.Equals("attribute", StringComparison.OrdinalIgnoreCase));
        foreach (var ar in attrReqs)
        {
            string? attrName = GetFacetValue(ar.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("name", StringComparison.OrdinalIgnoreCase)));
            string? expectedAttr = GetFacetValue(ar.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase)));

            if (string.IsNullOrEmpty(attrName)) continue;

            string? actualAttr = attrName.ToLowerInvariant() switch
            {
                "name" => elem.Name,
                "description" => elem.Description,
                "tag" => elem.Tag,
                "objecttype" => elem.ObjectType,
                _ => null
            };

            bool present = !string.IsNullOrEmpty(actualAttr);
            bool matches = present && (string.IsNullOrEmpty(expectedAttr) || actualAttr!.Equals(expectedAttr, StringComparison.OrdinalIgnoreCase));

            string? msg = ReadCardinality(ar) switch
            {
                IdsCardinality.Required when !present => $"Missing required attribute '{attrName}'",
                IdsCardinality.Required or IdsCardinality.Optional when present && !matches =>
                    $"Attribute '{attrName}' has value '{actualAttr}', expected '{expectedAttr}'",
                IdsCardinality.Prohibited when matches => string.IsNullOrEmpty(expectedAttr)
                    ? $"Prohibited attribute '{attrName}' is present"
                    : $"Attribute '{attrName}' has prohibited value '{actualAttr}'",
                _ => null,
            };

            if (msg is not null) failures.Add(CreateFailure(elem, specName, "Attribute", msg));
        }
    }

    private static IfcIdsFailure CreateRestrictionFailure(string specName) => new()
    {
        SpecificationName = specName,
        ElementType = "Specification",
        FacetType = "Property",
        Message = "IDS restrictions on propertySet, baseName or value are not supported; use simple values instead.",
    };

    private static IfcIdsFailure CreateFailure(IfcElement elem, string specName, string facetType, string message) => new()
    {
        SpecificationName = specName,
        ElementId = elem.Id,
        ElementGuid = elem.GlobalId,
        ElementName = elem.Name,
        ElementType = elem.IfcType,
        FacetType = facetType,
        Message = message,
    };

    private enum IdsCardinality
    {
        Required,
        Optional,
        Prohibited,
    }

    /// <summary>
    /// Reads the IDS 1.0 <c>cardinality</c> attribute of a requirement facet (default <c>required</c>).
    /// Documents written before IDS 1.0 expressed the same states with <c>minOccurs</c>/<c>maxOccurs</c>,
    /// which are read when <c>cardinality</c> is absent.
    /// </summary>
    private static IdsCardinality ReadCardinality(XElement facet)
    {
        string? cardinality = ((string?)facet.Attribute("cardinality"))?.Trim();
        if (cardinality is not null)
        {
            if (cardinality.Equals("optional", StringComparison.OrdinalIgnoreCase)) return IdsCardinality.Optional;
            if (cardinality.Equals("prohibited", StringComparison.OrdinalIgnoreCase)) return IdsCardinality.Prohibited;
            return IdsCardinality.Required;
        }

        return FromOccurs((string?)facet.Attribute("minOccurs"), (string?)facet.Attribute("maxOccurs"));
    }

    /// <summary>
    /// Reads the occurrence of a specification from <c>minOccurs</c>/<c>maxOccurs</c> on its applicability
    /// (IDS 1.0) or, for older documents, on the specification itself. Both default to 1 (XML Schema
    /// <c>xs:occurs</c>), so a specification without them is required.
    /// </summary>
    private static IdsCardinality ReadSpecificationCardinality(XElement specElem, XElement? applicabilityElem)
    {
        string? minOccurs = (string?)applicabilityElem?.Attribute("minOccurs") ?? (string?)specElem.Attribute("minOccurs");
        string? maxOccurs = (string?)applicabilityElem?.Attribute("maxOccurs") ?? (string?)specElem.Attribute("maxOccurs");
        return FromOccurs(minOccurs, maxOccurs);
    }

    private static IdsCardinality FromOccurs(string? minOccurs, string? maxOccurs)
    {
        if (maxOccurs?.Trim() == "0") return IdsCardinality.Prohibited;
        if (minOccurs?.Trim() == "0") return IdsCardinality.Optional;
        return IdsCardinality.Required;
    }

    private static string? DataType(XElement facet) => facet.Attribute("dataType")?.Value.Trim() is { Length: > 0 } type ? type : null;

    private static bool HasPropertyRestriction(XElement? facets) => facets is not null && facets.Elements().Any(e => IsProperty(e) && IsRestricted(e));

    private static bool IsProperty(XElement facet) => facet.Name.LocalName.Equals("property", StringComparison.OrdinalIgnoreCase);

    private static bool IsRestricted(XElement property) => property.Elements()
        .Where(v => v.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase)
            || v.Name.LocalName.Equals("baseName", StringComparison.OrdinalIgnoreCase)
            || v.Name.LocalName.Equals("propertySet", StringComparison.OrdinalIgnoreCase))
        .Any(v => v.Elements().Any(r => r.Name.LocalName.Equals("restriction", StringComparison.OrdinalIgnoreCase)));

    private static string PropertyLabel(string? pset, string? baseName) =>
        string.IsNullOrEmpty(pset) ? baseName ?? string.Empty : $"{pset}.{baseName}";

    private static bool HasProperty(IfcElement elem, string? pset, string? baseName, string? expectedVal, string? dataType,
        out IfcProperty? property, out bool unconvertible, out bool populated)
    {
        property = null;
        unconvertible = false;
        populated = false;
        if (string.IsNullOrEmpty(baseName)) return true;

        // An element has the properties of its type too, and its own property of the same name overrides them.
        foreach (var ps in elem.PropertySets.Concat(elem.TypeProduct?.PropertySets ?? []))
        {
            if (!string.IsNullOrEmpty(pset) && !ps.Name.Equals(pset, StringComparison.Ordinal))
            {
                continue;
            }

            if (ps.Properties.Find(p => p.Name.Equals(baseName, StringComparison.Ordinal)) is not { } found) continue;
            property = found;

            // A property matches when it has values of the facet's data type and, when the facet gives a value, one of
            // them equals it in SI units
            foreach (var (value, type, literal, typeMatches, asText) in FacetValues(found, dataType))
            {
                if (string.IsNullOrWhiteSpace(value.Value) || (type.Equals("IFCLOGICAL", StringComparison.OrdinalIgnoreCase)
                    && value.Value.Trim().Equals(".U.", StringComparison.OrdinalIgnoreCase))) continue;
                populated = true;
                if (!typeMatches) continue;
                if (string.IsNullOrEmpty(expectedVal)) return true;
                bool compareAsReal = false;
                if ((asText ? value.Value : IdsSiValues.Text(value, literal, out compareAsReal)) is not { } actual)
                {
                    unconvertible = true;
                    continue;
                }
                if (PropertyValuesEqual(type, expectedVal, actual, compareAsReal)) return true;
            }
            return false;
        }

        return false;
    }

    // Each structured slot has one effective type. A table needs a data type to select its columns, but both
    // columns still count when checking whether the property has any populated value.
    private static IEnumerable<(IfcValue Value, string Type, string? Literal, bool TypeMatches, bool AsText)> FacetValues(
        IfcProperty property, string? dataType)
    {
        bool MatchesType(string type) => dataType is null ? property is not IfcPropertyTableValue
            : type.Equals(dataType, StringComparison.OrdinalIgnoreCase);

        if (property is IfcPropertySingleValue single)
        {
            var value = single.Nominal;
            string? literal = value.ImportedNominalType is { } imported ? IfcModel.ImportedLiteral(value, imported, allowEdit: false) : null;
            // Authored, retyped and rejected values have the type the writer emits for them, not the requested one.
            string type = value.ImportedNominalType is { } kept && (literal is not null || value.Value == value.ImportedValue)
                ? kept : IfcModel.LiteralType(IfcModel.WriteValueByType(value));
            yield return (value, type, literal, MatchesType(type), false);
            yield break;
        }

        int rows = property is IfcPropertyTableValue t ? Math.Min(t.DefiningValues.Count, t.DefinedValues.Count) : 0;
        List<int>? selected = null;
        int[]? firstRows = null;
        IEnumerable<List<IfcValue>> slots = property switch
        {
            // The writer replaces the selections by the enumeration's own values they match and types all of its
            // values together, so the unselected ones count towards the type but are not compared
            IfcPropertyEnumeratedValue { Enumeration: { } enumeration } enumerated
                when (selected = IfcModel.MatchEnumerationValues(enumerated.Values, enumeration.Values)) is not null
                => [enumeration.Values],
            IfcPropertyEnumeratedValue enumerated => [enumerated.Values],
            IfcPropertyListValue list => [list.Values],
            IfcPropertyBoundedValue bounded => [new[] { bounded.UpperBound, bounded.LowerBound, bounded.SetPoint }.OfType<IfcValue>().ToList()],
            IfcPropertyTableValue table => [table.DefiningValues, table.DefinedValues],
            _ => [],
        };
        foreach (var slot in slots)
        {
            int count = property is IfcPropertyTableValue ? rows : slot.Count;
            if (count == 0) continue;
            // Without a referenced enumeration, each selection has its own type.
            if (property is IfcPropertyEnumeratedValue && selected is null)
            {
                foreach (var value in slot)
                {
                    var (type, literal, _) = EffectiveValue(value);
                    yield return (value, type, literal, MatchesType(type), false);
                }
                continue;
            }

            var shape = new IfcModel.PropertyValueSlot();
            var literals = new List<string?>(count);
            for (int i = 0; i < count; i++)
            {
                var value = slot[i];
                var (type, literal, keep) = EffectiveValue(value);
                // IDS can use a project unit even when the property has no slot for writing an explicit unit.
                if (!shape.TryAdd(type, keep ? value.ImportedUnit : null, hasUnitAttribute: true)) break;
                literals.Add(literal);
            }
            bool asText = literals.Count != count;
            string slotType = asText ? "IFCTEXT" : shape.Type!;
            bool typeMatches = MatchesType(slotType);
            // The defining slot comes first. Use its surviving row indices for both columns, but determine
            // their effective types from the whole paired slot just as the writer does.
            if (property is IfcPropertyTableValue && firstRows is null)
                firstRows = IfcModel.FirstPropertyValueIndices(slot, count,
                    asText ? slot.Take(count).Select(IfcModel.TextPropertyLiteral).ToList() : null);
            foreach (int i in selected ?? Enumerable.Range(0, count))
            {
                if (firstRows is not null && firstRows[i] != i) continue;
                yield return (slot[i], slotType, asText ? null : literals[i], typeMatches, asText);
            }
        }

        static (string Type, string? Literal, bool Keep) EffectiveValue(IfcValue value)
        {
            string? imported = value.ImportedNominalType;
            string? literal = imported is null ? null : IfcModel.ImportedLiteral(value, imported, allowEdit: true);
            // Keep the declared type of an unedited value with an unavailable unit so IDS can diagnose it.
            bool keep = imported is not null && (literal is not null || value.Value == value.ImportedValue);
            return (keep ? imported! : IfcModel.LiteralType(IfcModel.WriteValueByType(value)), literal, keep);
        }
    }

    private static bool PropertyValuesEqual(string? type, string expected, string actual, bool compareAsReal)
    {
        string ifcType = type?.ToUpperInvariant() ?? string.Empty;
        if ((ifcType is "IFCBOOLEAN" or "IFCLOGICAL") && bool.TryParse(expected, out bool flag))
            return actual.Equals(flag ? ".T." : ".F.", StringComparison.OrdinalIgnoreCase)
                || (bool.TryParse(actual, out bool actualFlag) && actualFlag == flag);

        // A count rate is an integer in STEP but not necessarily in SI. A non-identity conversion uses real equality
        // even when its result happens to be an integer.
        bool integer = ifcType is "IFCINTEGER" or "IFCPOSITIVEINTEGER" || (!compareAsReal && ifcType == "IFCINTEGERCOUNTRATEMEASURE");
        // For an unscaled count or a unitless numeric measure, the STEP spelling distinguishes integer and real NUMBER values.
        if (integer || (!compareAsReal && ifcType is "IFCCOUNTMEASURE" or "IFCNUMERICMEASURE"))
        {
            if (BigInteger.TryParse(actual, NumberStyles.Integer, CultureInfo.InvariantCulture, out var actualInteger))
                return BigInteger.TryParse(expected, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expectedInteger)
                    && actualInteger == expectedInteger;
            if (integer) return false;
        }

        // These are the scalar real IfcValue types in IFC2x3, IFC4 and IFC4.3.
        bool real = ifcType is "IFCREAL" or "IFCPARAMETERVALUE"
            || (ifcType.StartsWith("IFC", StringComparison.Ordinal) && ifcType.EndsWith("MEASURE", StringComparison.Ordinal)
                && ifcType is not ("IFCDESCRIPTIVEMEASURE" or "IFCCOMPOUNDPLANEANGLEMEASURE"));
        return real
            ? double.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out double expectedReal)
                && double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out double actualReal)
                && NumbersEqual(expectedReal, actualReal)
            : string.Equals(actual, expected, StringComparison.Ordinal);
    }

    /// <summary>
    /// IDS 1.0 equality of real values: <c>v - |v|·ε - ε &lt; x &lt; v + |v|·ε + ε</c> with ε = 1e-6,
    /// a relative and a fixed component so that both small and large magnitudes compare sensibly.
    /// </summary>
    private static bool NumbersEqual(double expected, double actual)
    {
        const double Epsilon = 1e-6;
        double delta = Math.Abs(expected) * Epsilon + Epsilon;
        return actual > expected - delta && actual < expected + delta;
    }

    private static string? GetFacetValue(XElement? parent)
    {
        if (parent is null) return null;
        var simpleVal = parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("simpleValue", StringComparison.OrdinalIgnoreCase));
        if (simpleVal is not null) return simpleVal.Value.Trim();
        return parent.Value.Trim();
    }
}
