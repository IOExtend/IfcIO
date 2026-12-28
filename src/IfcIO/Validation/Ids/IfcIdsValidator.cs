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

            // 1. Identify applicable elements
            var applicableElements = FindApplicableElements(allElements, applicabilityElem, model.Schema);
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
                    EvaluateRequirements(elem, specName, requirementsElem, report.Failures, model.Schema);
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

    private static List<IfcElement> FindApplicableElements(List<IfcElement> elements, XElement? applicabilityElem, IfcSchema schema)
    {
        if (applicabilityElem is null) return elements;

        var entityElems = applicabilityElem.Elements().Where(e => e.Name.LocalName.Equals("entity", StringComparison.OrdinalIgnoreCase)).ToList();
        var propElems = applicabilityElem.Elements().Where(e => e.Name.LocalName.Equals("property", StringComparison.OrdinalIgnoreCase)).ToList();
        var materialFilters = applicabilityElem.Elements().Where(e => e.Name.LocalName.Equals("material", StringComparison.OrdinalIgnoreCase))
            .Select(GetMaterialFacetValue).ToArray();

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

            if (materialFilters.Length > 0)
            {
                var values = GetAssignedMaterialValues(elem, schema).ToHashSet(StringComparer.Ordinal);
                if (values.Count == 0 || !materialFilters.All(value => value is null || values.Contains(value))) continue;
            }

            result.Add(elem);
        }

        return result;
    }

    private static void EvaluateRequirements(IfcElement elem, string specName, XElement requirementsElem, List<IfcIdsFailure> failures, IfcSchema schema)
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
        var matReqs = requirementsElem.Elements().Where(e => e.Name.LocalName.Equals("material", StringComparison.OrdinalIgnoreCase));
        foreach (var mr in matReqs)
        {
            string? expectedMat = GetMaterialFacetValue(mr);
            bool hasMaterials = false;
            string? matchingMaterial = null;
            foreach (string value in GetAssignedMaterialValues(elem, schema))
            {
                hasMaterials = true;
                if (expectedMat is not null && !string.Equals(value, expectedMat, StringComparison.Ordinal)) continue;
                matchingMaterial = value;
                break;
            }

            string? msg = ReadCardinality(mr) switch
            {
                IdsCardinality.Required when !hasMaterials =>
                    $"Element lacks required material assignment (expected '{expectedMat ?? "Any"}')",
                IdsCardinality.Required or IdsCardinality.Optional when hasMaterials && matchingMaterial is null =>
                    $"No assigned material matches required '{expectedMat}'",
                IdsCardinality.Prohibited when matchingMaterial is not null => expectedMat is null
                    ? $"Element has material '{matchingMaterial}' where materials are prohibited"
                    : $"Material '{matchingMaterial}' matches prohibited '{expectedMat}'",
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
                "description" => elem.TypeProduct?.Description,
                "tag" => elem.Tag,
                "objecttype" => elem.TypeProduct?.Name,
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

    private static string? GetMaterialFacetValue(XElement facet)
    {
        var value = facet.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("value", StringComparison.OrdinalIgnoreCase));
        return value?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("simpleValue", StringComparison.OrdinalIgnoreCase))?.Value
            ?? value?.Value;
    }

    private static IEnumerable<string> GetAssignedMaterialValues(IfcElement element, IfcSchema schema)
    {
        // Match the associations written for the element; a surface style is not a physical material.
        static IEnumerable<string> Values(IfcMaterial material, string? name = null, string? category = null)
        {
            yield return material.Name;
            if (material.Category is not null) yield return material.Category;
            if (name is not null) yield return name;
            if (category is not null) yield return category;
        }

        if (element.MaterialLayerSet is not null || element.MaterialProfileSet is not null)
        {
            if (element.MaterialLayerSet is { } layers)
                foreach (var layer in layers.ForLayerSet.Layers)
                    if (!layer.HasMaterialPlaceholder)
                        foreach (string value in Values(layer.Material, layer.Name)) yield return value;
            if (element.MaterialProfileSet is { } profiles)
                foreach (var profile in profiles.ForProfileSet.MaterialProfiles)
                    if (profile.Material is { } material)
                        foreach (string value in Values(material, profile.Name)) yield return value;
        }
        else if (element.GetActiveMaterialConstituentSet(schema) is { } set)
        {
            foreach (var member in set.Constituents)
                foreach (string value in Values(member.Material, member.Name, member.Category)) yield return value;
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
