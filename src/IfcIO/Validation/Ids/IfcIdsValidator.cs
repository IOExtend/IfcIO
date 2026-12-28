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

            // 1. Identify applicable elements
            var applicableElements = FindApplicableElements(allElements, applicabilityElem, model.Schema, materialFilters);
            report.TotalApplicableElements += applicableElements.Count;

            int failureCountBefore = report.Failures.Count;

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
                if (occurrence == IdsCardinality.Required)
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
                // 2. Evaluate requirements against applicable elements
                foreach (var elem in applicableElements)
                {
                    EvaluateRequirements(elem, specName, requirementsElem, report.Failures, model.Schema, materialRequirements);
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
        IfcSchema schema, MaterialValue[] materialFilters)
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
            foreach (var pe in propElems)
            {
                string? pset = GetFacetValue(pe.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("propertySet", StringComparison.OrdinalIgnoreCase)));
                string? baseName = GetFacetValue(pe.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("baseName", StringComparison.OrdinalIgnoreCase)));
                string? expectedVal = GetFacetValue(pe.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase)));

                if (!HasProperty(elem, pset, baseName, expectedVal))
                {
                    matchesProps = false;
                    break;
                }
            }
            if (!matchesProps) continue;

            if (!materialFilters.All(filter => GetAssignedMaterialValues(elem, schema, includeLabels: !filter.IsOmitted)
                .Any(filter.Matches))) continue;

            result.Add(elem);
        }

        return result;
    }

    private static void EvaluateRequirements(IfcElement elem, string specName, XElement requirementsElem,
        List<IfcIdsFailure> failures, IfcSchema schema, (IdsCardinality Cardinality, MaterialValue Value)[] materialRequirements)
    {
        // 1. Property requirements
        var propReqs = requirementsElem.Elements().Where(e => e.Name.LocalName.Equals("property", StringComparison.OrdinalIgnoreCase));
        foreach (var pr in propReqs)
        {
            string? pset = GetFacetValue(pr.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("propertySet", StringComparison.OrdinalIgnoreCase)));
            string? baseName = GetFacetValue(pr.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("baseName", StringComparison.OrdinalIgnoreCase)));
            string? expectedVal = GetFacetValue(pr.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase)));

            if (string.IsNullOrEmpty(baseName)) continue;

            string label = $"{(!string.IsNullOrEmpty(pset) ? pset + "." : "")}{baseName}";
            bool matches = HasProperty(elem, pset, baseName, expectedVal, out string? actualVal, out bool propertyFound);
            string? msg = ReadCardinality(pr) switch
            {
                IdsCardinality.Required when !propertyFound => $"Missing required property '{label}'",
                IdsCardinality.Required or IdsCardinality.Optional when propertyFound && !matches =>
                    $"Property '{label}' has value '{actualVal}', expected '{expectedVal}'",
                IdsCardinality.Prohibited when matches => string.IsNullOrEmpty(expectedVal)
                    ? $"Prohibited property '{label}' is present"
                    : $"Property '{label}' has prohibited value '{actualVal}'",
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

        if (element.MaterialLayerSet is not null || element.MaterialProfileSet is not null)
        {
            if (element.MaterialLayerSet is { } layers)
            {
                if (includeLabels && layers.ForLayerSet.AssignedLayerSetName is { } setName) yield return setName;
                foreach (var layer in layers.ForLayerSet.Layers)
                    foreach (string value in Values(layer.HasMaterialPlaceholder ? null : layer.Material,
                        layer.Name, layer.Category)) yield return value;
            }
            if (element.MaterialProfileSet is { } profiles)
            {
                foreach (var profile in profiles.ForProfileSet.MaterialProfiles)
                    foreach (string value in Values(profile.Material, profile.Name, profile.Category)) yield return value;
                foreach (var (material, name, category) in profiles.ForProfileSet.UnsupportedMemberMaterials)
                    foreach (string value in Values(material, name, category)) yield return value;
            }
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

    private static bool HasProperty(IfcElement elem, string? pset, string? baseName, string? expectedVal) =>
        HasProperty(elem, pset, baseName, expectedVal, out _, out _);

    private static bool HasProperty(IfcElement elem, string? pset, string? baseName, string? expectedVal, out string? actualVal, out bool propertyFound)
    {
        actualVal = null;
        propertyFound = false;
        if (string.IsNullOrEmpty(baseName)) return true;

        foreach (var ps in elem.PropertySets)
        {
            if (!string.IsNullOrEmpty(pset) && !ps.Name.Equals(pset, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var property = ps.Properties.Find(p => p.Name.Equals(baseName, StringComparison.OrdinalIgnoreCase));
            if (property?.Value is { } value)
            {
                propertyFound = true;
                actualVal = value;

                if (string.IsNullOrEmpty(expectedVal)) return true; // Just existence required
                return PropertyValuesEqual(property.ImportedNominalType ?? property.Type, expectedVal, value);
            }
        }

        return false;
    }

    private static bool PropertyValuesEqual(string? type, string expected, string actual)
    {
        string ifcType = type?.ToUpperInvariant() ?? string.Empty;
        if ((ifcType is "IFCBOOLEAN" or "IFCLOGICAL") && bool.TryParse(expected, out bool flag))
            return actual.Equals(flag ? ".T." : ".F.", StringComparison.OrdinalIgnoreCase)
                || (bool.TryParse(actual, out bool actualFlag) && actualFlag == flag);

        bool integer = ifcType is "IFCINTEGER" or "IFCPOSITIVEINTEGER" or "IFCINTEGERCOUNTRATEMEASURE";
        // EXPRESS NUMBER can hold an integer or a real. The STEP value distinguishes them.
        if (integer || ifcType is "IFCCOUNTMEASURE" or "IFCNUMERICMEASURE")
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
            : string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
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
