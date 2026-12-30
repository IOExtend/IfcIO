using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO.Validation.Ids;

/// <summary>
/// High-performance buildingSMART Information Delivery Specification (IDS 1.0) compliance validator
/// for IFC models, directly mirroring the IfcOpenShell / IfcTester audit pipeline in pure managed .NET.
/// </summary>
public static class IfcIdsValidator
{
    private static readonly XNamespace IdsNs = "http://standards.buildingsmart.org/IDS";
    private static readonly XNamespace XsiNs = "http://www.w3.org/2001/XMLSchema-instance";
    private static readonly XNamespace XsNs = "http://www.w3.org/2001/XMLSchema";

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

        var doc = XDocument.Load(idsXmlStream, LoadOptions.PreserveWhitespace);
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
        var enumerationSlots = new EnumerationSlots();

        foreach (var specElem in specElements)
        {
            string specName = (string?)specElem.Attribute("name") ?? "Unnamed Specification";
            var applicabilityElem = specElem.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("applicability", StringComparison.OrdinalIgnoreCase));
            var requirementsElem = specElem.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("requirements", StringComparison.OrdinalIgnoreCase));
            var occurrence = ReadSpecificationCardinality(specElem, applicabilityElem);
            var materialFilters = MaterialFacets(applicabilityElem).Select(ReadMaterialValue).ToArray();
            var materialRequirements = occurrence == IdsCardinality.Prohibited ? [] : MaterialFacets(requirementsElem)
                .Select(facet => (Cardinality: ReadCardinality(facet), Value: ReadMaterialValue(facet))).ToArray();
            string? unsupportedSection = materialFilters.Any(v => v.Unsupported) ? "applicability"
                : materialRequirements.Any(r => r.Value.Unsupported) ? "requirements" : null;
            if (unsupportedSection is not null)
            {
                report.UnsupportedSpecifications.Add($"{specName}: unsupported material value in {unsupportedSection}; " +
                    "only literal values and XML Schema string enumerations are supported.");
                continue;
            }

            // Reject unsupported constraints rather than silently dropping them before matching.
            if (HasPropertyRestriction(applicabilityElem))
            {
                report.Failures.Add(CreateRestrictionFailure(specName));
                report.FailedSpecifications++;
                continue;
            }

            // 1. Identify applicable elements
            int failureCountBefore = report.Failures.Count;
            var applicableElements = FindApplicableElements(allElements, applicabilityElem, model.Schema, materialFilters, specName,
                report.Failures, enumerationSlots);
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
                    EvaluateRequirements(elem, specName, requirementsElem, report.Failures, model.Schema, materialRequirements, enumerationSlots);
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
        IfcSchema schema, MaterialValue[] materialFilters, string specName, List<IfcIdsFailure> failures, EnumerationSlots enumerationSlots)
    {
        if (applicabilityElem is null) return elements;

        var entityElems = applicabilityElem.Elements().Where(e => e.Name.LocalName.Equals("entity", StringComparison.OrdinalIgnoreCase)).ToList();
        var propElems = applicabilityElem.Elements().Where(e => e.Name.LocalName.Equals("property", StringComparison.OrdinalIgnoreCase)).ToList();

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
                string? pset = GetPropertyName(pe, "propertySet");
                string? baseName = GetPropertyName(pe, "baseName");
                string? expectedVal = GetPropertyLiteral(pe);

                if (HasProperty(elem, pset, baseName, expectedVal, DataType(pe), enumerationSlots, out _, out bool unconvertible, out _)) continue;
                if (unconvertible)
                {
                    unknownProperty ??= PropertyLabel(pset, baseName);
                    continue;
                }
                matchesProps = false;
                break;
            }
            if (!matchesProps) continue;

            if (!materialFilters.All(filter => GetAssignedMaterialValues(elem, schema, includeLabels: !filter.IsOmitted)
                .Any(filter.Matches))) continue;

            if (unknownProperty is not null)
                failures.Add(CreateFailure(elem, specName, "Applicability",
                    $"Cannot determine applicability: property '{unknownProperty}' has a value that cannot be converted to SI"));
            else
                result.Add(elem);
        }

        return result;
    }

    private static void EvaluateRequirements(IfcElement elem, string specName, XElement requirementsElem,
        List<IfcIdsFailure> failures, IfcSchema schema, (IdsCardinality Cardinality, MaterialValue Value)[] materialRequirements,
        EnumerationSlots enumerationSlots)
    {
        // 1. Property requirements
        var propReqs = requirementsElem.Elements().Where(e => IsProperty(e) && !IsRestricted(e));
        foreach (var pr in propReqs)
        {
            string? pset = GetPropertyName(pr, "propertySet");
            string? baseName = GetPropertyName(pr, "baseName");
            string? expectedVal = GetPropertyLiteral(pr);

            if (string.IsNullOrEmpty(baseName)) continue;

            string label = PropertyLabel(pset, baseName);
            string? dataType = DataType(pr);
            var cardinality = ReadCardinality(pr);
            bool presenceOnly = cardinality == IdsCardinality.Prohibited && expectedVal is null && dataType is null;
            bool matches = HasProperty(elem, pset, baseName, expectedVal, dataType, enumerationSlots,
                out var property, out bool unconvertible, out bool populated, presenceOnly);
            string? msg = cardinality switch
            {
                IdsCardinality.Required when property is null => $"Missing required property '{label}'",
                _ when !matches && unconvertible => $"Property '{label}' has a value that cannot be converted to SI",
                IdsCardinality.Required or IdsCardinality.Optional when property is IfcComplexProperty =>
                    $"Property '{label}' is complex and is not supported by IDS",
                IdsCardinality.Optional when !populated => null,
                IdsCardinality.Required or IdsCardinality.Optional when property is not null && !matches =>
                    $"Property '{label}' has value '{property}', expected '{expectedVal}'",
                IdsCardinality.Prohibited when matches => expectedVal is null
                    ? $"Prohibited property '{label}' is present"
                    : $"Property '{label}' has prohibited value '{property}'",
                _ => null,
            };

            if (msg is not null) failures.Add(CreateFailure(elem, specName, "Property", msg));
        }

        // 2. Material requirements
        foreach (var (cardinality, expected) in materialRequirements)
        {
            bool hasMaterials = false;
            string? matchingMaterial = null;
            foreach (string value in GetAssignedMaterialValues(elem, schema, includeLabels: !expected.IsOmitted))
            {
                hasMaterials = true;
                if (!expected.Matches(value)) continue;
                matchingMaterial = value;
                break;
            }

            string? msg = cardinality switch
            {
                IdsCardinality.Required when !hasMaterials =>
                    $"Element lacks required material assignment (expected '{expected.Description}')",
                IdsCardinality.Required when matchingMaterial is null =>
                    $"No assigned material matches required '{expected.Description}'",
                IdsCardinality.Optional when matchingMaterial is null && GetAssignedMaterialValues(elem, schema, includeLabels: false).Any() =>
                    $"No assigned material matches required '{expected.Description}'",
                IdsCardinality.Prohibited when matchingMaterial is not null => expected.IsOmitted
                    ? $"Element has material '{matchingMaterial}' where materials are prohibited"
                    : $"Material '{matchingMaterial}' matches prohibited '{expected.Description}'",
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

    private static IEnumerable<XElement> MaterialFacets(XElement? parent) =>
        parent?.Elements().Where(e => e.Name.LocalName.Equals("material", StringComparison.OrdinalIgnoreCase)) ?? [];

    private readonly record struct MaterialValue(string? Literal = null, HashSet<string>? Enumeration = null, bool Unsupported = false)
    {
        internal bool IsOmitted => Literal is null && Enumeration is null;
        internal string Description => Enumeration is null ? Literal ?? "Any" : $"one of: {string.Join(", ", Enumeration)}";
        internal bool Matches(string value) => Enumeration?.Contains(value) ?? (IsOmitted || value.Equals(Literal, StringComparison.Ordinal));
    }

    private static MaterialValue ReadMaterialValue(XElement facet)
    {
        var value = facet.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase));
        if (value is null) return default;
        var children = value.Elements().ToArray();
        if (children.Length == 0) return new(Literal: value.Value); // Legacy inline literal.
        if (children.Length != 1) return new(Unsupported: true);
        var child = children[0];
        if (child.Name.LocalName.Equals("simpleValue", StringComparison.OrdinalIgnoreCase) && !child.HasElements)
            return new(Literal: child.Value);
        if (child.Name != XsNs + "restriction") return new(Unsupported: true);

        string? baseType = ((string?)child.Attribute("base"))?.Trim();
        if (baseType is null) return new(Unsupported: true);
        int colon = baseType.IndexOf(':');
        if (colon == 0 || baseType[(colon + 1)..] != "string" ||
            (colon < 0 ? child.GetDefaultNamespace() : child.GetNamespaceOfPrefix(baseType[..colon])) != XsNs)
            return new(Unsupported: true);

        var choices = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in child.Elements())
        {
            if (option.Name != XsNs + "enumeration" || (string?)option.Attribute("value") is not { } text)
                return new(Unsupported: true);
            choices.Add(text);
        }
        return choices.Count > 0 ? new(Enumeration: choices) : new(Unsupported: true);
    }

    private static IEnumerable<string> GetAssignedMaterialValues(IfcElement element, IfcSchema schema, bool includeLabels)
    {
        // Match the associations written for the element; a surface style is not a physical material.
        IEnumerable<string> Values(IfcMaterial? material, string? name = null, string? category = null)
        {
            if (material is not null) yield return material.Name;
            if (!includeLabels || schema == IfcSchema.Ifc2x3) yield break; // IFC2X3 stores none of these labels.
            if (material?.Category is { } materialCategory) yield return materialCategory;
            if (name is not null) yield return name;
            if (category is not null) yield return category;
        }

        if (element.MaterialLayerSet is { } layers)
        {
            if (includeLabels && !layers.ForLayerSet.RequiresMaterialList(schema) &&
                layers.ForLayerSet.AssignedLayerSetName is { } setName) yield return setName;
            foreach (var layer in layers.ForLayerSet.Layers)
                foreach (string value in Values(layer.HasMaterialPlaceholder ? null : layer.Material,
                    layer.Name, layer.Category)) yield return value;
        }
        else if (element.ActiveMaterialProfileSet is { } profiles)
        {
            foreach (var profile in profiles.ForProfileSet.MaterialProfiles)
                foreach (string value in Values(profile.Material, profile.Name, profile.Category)) yield return value;
            foreach (var (material, name, category) in profiles.ForProfileSet.UnsupportedMemberMaterials)
                foreach (string value in Values(material, name, category)) yield return value;
        }
        else if (element.GetActiveMaterialConstituentSet(schema) is { } set)
        {
            foreach (var member in set.Constituents)
                foreach (string value in Values(member.Material, member.Name, member.Category)) yield return value;
            foreach (var (name, category) in set.ProfileLabelsWithoutMaterial)
                foreach (string value in Values(null, name, category)) yield return value;
        }
        else if (element.AssignedMaterial is { } material)
            foreach (string value in Values(material)) yield return value;
    }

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

    private static bool HasProperty(IfcElement elem, string? pset, string? baseName, string? expectedVal, string? dataType, EnumerationSlots enumerationSlots,
        out IfcProperty? property, out bool unconvertible, out bool populated, bool presenceOnly = false)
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
            if (presenceOnly) return found is not IfcComplexProperty;

            // A property matches when it has values of the facet's data type and, when the facet gives a value, one of
            // them equals it in SI units
            foreach (var (value, type, literal, typeMatches, asText) in FacetValues(found, dataType, enumerationSlots))
            {
                if (string.IsNullOrEmpty(value.Value) || (expectedVal is null && string.IsNullOrWhiteSpace(value.Value))
                    || (type.Equals("IFCLOGICAL", StringComparison.OrdinalIgnoreCase)
                    && value.Value.Trim().Equals(".U.", StringComparison.OrdinalIgnoreCase))) continue;
                populated = true;
                if (!typeMatches) continue;
                if (expectedVal is null) return true;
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
        IfcProperty property, string? dataType, EnumerationSlots enumerationSlots)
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

        if (property is IfcPropertyEnumeratedValue enumerated)
        {
            if (enumerated.Values.Count == 0) yield break;
            if (enumerated.Enumeration is { Values.Count: > 0 } enumeration)
            {
                // The writer uses the matching members and types the whole definition, not just the selections.
                var (index, slot) = enumerationSlots.Get(enumeration);
                if (IfcModel.MatchEnumerationValues(enumerated.Values, index) is { } selected)
                {
                    bool typeMatches = MatchesType(slot.Type);
                    foreach (int i in selected)
                        yield return (enumeration.Values[i], slot.Type, slot.Literals?[i], typeMatches, slot.AsText);
                    yield break;
                }
            }

            // Without a usable referenced enumeration, each selection has its own type.
            foreach (var value in enumerated.Values)
            {
                var (type, literal, _) = EffectiveValue(value);
                yield return (value, type, literal, MatchesType(type), false);
            }
            yield break;
        }

        int rows = property is IfcPropertyTableValue t ? Math.Min(t.DefiningValues.Count, t.DefinedValues.Count) : 0;
        int[]? firstRows = null;
        IEnumerable<List<IfcValue>> slots = property switch
        {
            IfcPropertyListValue list => [list.Values],
            IfcPropertyBoundedValue bounded => [new[] { bounded.UpperBound, bounded.LowerBound, bounded.SetPoint }.OfType<IfcValue>().ToList()],
            IfcPropertyTableValue table => [table.DefiningValues, table.DefinedValues],
            _ => [],
        };
        foreach (var slot in slots)
        {
            int count = property is IfcPropertyTableValue ? rows : slot.Count;
            if (count == 0) continue;
            var prepared = PrepareSlot(slot, count);
            bool typeMatches = MatchesType(prepared.Type);
            // The defining slot comes first. Use its surviving row indices for both columns, but determine
            // their effective types from the whole paired slot just as the writer does.
            if (property is IfcPropertyTableValue && firstRows is null)
                firstRows = IfcModel.FirstPropertyValueIndices(slot, count,
                    prepared.AsText ? slot.Take(count).Select(IfcModel.TextPropertyLiteral).ToList() : null);
            for (int i = 0; i < count; i++)
            {
                if (firstRows is not null && firstRows[i] != i) continue;
                yield return (slot[i], prepared.Type, prepared.Literals?[i], typeMatches, prepared.AsText);
            }
        }
    }

    // Enumeration definitions are mutable between audits, so the prepared members and slot live only for one run.
    private sealed class EnumerationSlots
    {
        private readonly Dictionary<IfcPropertyEnumeration, (PreparedEnumeration Index, PreparedSlot Slot)> _slots = [];

        internal (PreparedEnumeration Index, PreparedSlot Slot) Get(IfcPropertyEnumeration enumeration)
        {
            if (!_slots.TryGetValue(enumeration, out var result))
                _slots.Add(enumeration, result = (IfcModel.IndexEnumeration(enumeration.Values),
                    PrepareSlot(enumeration.Values, enumeration.Values.Count)));
            return result;
        }
    }

    private readonly record struct PreparedSlot(string Type, List<string?>? Literals)
    {
        internal bool AsText => Literals is null;
    }

    private static PreparedSlot PrepareSlot(List<IfcValue> values, int count)
    {
        var shape = new IfcModel.PropertyValueSlot();
        var literals = new List<string?>(count);
        for (int i = 0; i < count; i++)
        {
            var value = values[i];
            var (type, literal, keep) = EffectiveValue(value);
            if (!shape.TryAdd(type, keep ? value.ImportedUnit : null)) return new("IFCTEXT", null);
            literals.Add(literal);
        }
        return new(shape.Type!, literals);
    }

    private static (string Type, string? Literal, bool Keep) EffectiveValue(IfcValue value)
    {
        string? imported = value.ImportedNominalType;
        string? literal = imported is null ? null : IfcModel.ImportedLiteral(value, imported, allowEdit: true);
        // Keep the declared type of an unedited value with an unavailable unit so IDS can diagnose it.
        bool keep = imported is not null && (literal is not null || value.Value == value.ImportedValue);
        return (keep ? imported! : IfcModel.LiteralType(IfcModel.WriteValueByType(value)), literal, keep);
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

    // A simpleValue is an xs:string, so the spaces of a property or set name count. Inline text without one is not
    // IDS 1.0 and stays trimmed, as its indentation would become part of the name.
    private static string? GetPropertyName(XElement facet, string field)
    {
        var parent = facet.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(field, StringComparison.OrdinalIgnoreCase));
        bool simple = parent?.Elements().Any(e => e.Name.LocalName.Equals("simpleValue", StringComparison.OrdinalIgnoreCase)) == true;
        return GetFacetValue(parent, trim: !simple);
    }

    private static string? GetPropertyLiteral(XElement facet) => GetFacetValue(
        facet.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase)), trim: false);

    private static string? GetFacetValue(XElement? parent, bool trim = true)
    {
        if (parent is null) return null;
        var simpleVal = parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("simpleValue", StringComparison.OrdinalIgnoreCase));
        string value = (simpleVal ?? parent).Value;
        return trim ? value.Trim() : value;
    }
}
