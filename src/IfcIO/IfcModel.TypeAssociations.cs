using System.Text;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static IfcMaterial[] ProfileSetMaterials(IfcMaterialProfileSet profiles) =>
        [.. profiles.MaterialProfiles.Select(profile => profile.Material).OfType<IfcMaterial>().Distinct()];

    private static IfcMaterial[] LayerMaterials(IEnumerable<IfcMaterialLayer> layers) =>
        [.. layers.Where(layer => !(layer.MaterialOmitted || layer.HasMaterialPlaceholder)).Select(layer => layer.Material).Distinct()];

    private IfcMaterial[] DowngradedLayerMaterials(IfcMaterialLayerSet set)
    {
        var retained = WrittenLayers(set);
        // The material fallback applies only if none of the layers survives in IFC2x3.
        return LayerMaterials(retained.Count == 0 ? set.Layers : retained);
    }

    // IFC2X3 requires a positive thickness, so it cannot hold the zero-thickness membranes of IFC4. They add nothing to
    // the build-up: the other layers and the usage offset stay correct without them.
    private List<IfcMaterialLayer> WrittenLayers(IfcMaterialLayerSet set) =>
        Schema == IfcSchema.Ifc2x3 ? set.Layers.FindAll(layer => layer.LayerThickness != 0) : set.Layers;

    // Scoped to a save. Compare the STEP values, not the object identities or the numbering of the source files.
    private sealed class TypeAssociationComparison(IfcModel model)
    {
        private readonly Dictionary<(string Type, string Arguments), int> _classificationValues = [];
        private readonly Dictionary<IfcTypeProduct, string> _materialValues = [];
        private readonly Dictionary<(IfcProfileDef Profile, IfcVector3? Reference, bool IsCurve), string> _profileValues = [];
        private Func<IfcClassificationReference, int>? _classificationTarget;

        internal bool Agree(IfcTypeProduct first, IfcTypeProduct second)
        {
            if (MaterialValue(first) != MaterialValue(second)) return false;
            if (first.Classifications.Count == 0 || second.Classifications.Count == 0)
                return first.Classifications.Count == second.Classifications.Count;

            // Use the writer's iterative traversal with interned references. This preserves the entire parent/source
            // chain without concatenating a growing copy of it for each classification reference.
            var target = _classificationTarget ??= model.ClassificationTargetWriter(InternClassification, static () => { });
            return first.Classifications.Select(target).ToHashSet().SetEquals(second.Classifications.Select(target));
        }

        private int InternClassification(string type, string arguments)
        {
            if (!_classificationValues.TryGetValue((type, arguments), out int id))
                _classificationValues.Add((type, arguments), id = _classificationValues.Count + 1);
            return id;
        }

        private string MaterialValue(IfcTypeProduct type)
        {
            if (!_materialValues.TryGetValue(type, out string? value))
                _materialValues.Add(type, value = WriteMaterialValue(type));
            return value;
        }

        private string WriteMaterialValue(IfcTypeProduct type)
        {
            if (type.MaterialLayerSet is { } layers)
                return model.WrittenLayers(layers) is { Count: 0 } && layers.Layers.Count > 0 ? Materials(LayerMaterials(layers.Layers))
                    : $"LAYERS({model.MaterialLayerSetArgs([], layers)},{StepWriter.List(model.WrittenLayers(layers).Select(LayerValue))})";
            if (type.MaterialProfileSet is { } profiles)
            {
                if (model.Schema == IfcSchema.Ifc2x3 || !IsCompleteProfileSet(profiles))
                {
                    var inventory = ProfileInventory(profiles);
                    return inventory.Constituents.Count == 0 ? "$" : ConstituentValue(inventory);
                }
                string composite = profiles.CompositeProfile is { } section && CompositeProfileMembers(profiles) is not null
                    ? $"({section.IsCurveProfile},{StepWriter.Str(section.Name)},{StepWriter.Str(section.Label)})"
                    : profiles.CompositeProfile is not null || profiles.OmittedCompositeProfile ? "OMITTED" : "$";
                return $"PROFILES({StepWriter.Str(profiles.Name)},{StepWriter.Str(profiles.Description)},{StepWriter.List(
                    profiles.MaterialProfiles.Select(profile => $"({MaterialProfileArgs(profile, Material(profile.Material), ProfileValue(profile.Profile, profile.ProfileXAxis, profile.IsCurveProfile))})"))},{composite})";
            }
            return type.Material is not null ? Material(type.Material)
                : type.RetainedMaterialList is { } list ? MaterialList(list)
                : type.MaterialConstituentSet is { } constituents ? ConstituentValue(constituents) : "$";
        }

        private string LayerValue(IfcMaterialLayer layer)
        {
            var material = layer.MaterialOmitted || layer.HasMaterialPlaceholder ? null : layer.Material;
            var (entity, arguments) = model.MaterialLayerRecord(material is null ? null : 0, layer);
            return $"{entity}({arguments},{Material(material)})";
        }

        private string ConstituentValue(IfcMaterialConstituentSet set) => model.Schema == IfcSchema.Ifc2x3
            ? MaterialList(set.Constituents.Select(member => member.Material))
            : $"CONSTITUENTS({StepWriter.Str(set.Name)},{StepWriter.Str(set.Description)},{StepWriter.List(set.Constituents.Select(member =>
                $"({StepWriter.Str(member.Name)},{StepWriter.Str(member.Description)},{Material(member.Material)},{(member.Fraction is double fraction ? StepWriter.RealRoundTrip(fraction) : "$" )},{StepWriter.Str(member.Category)})"))})";

        private string Materials(IfcMaterial[] materials) =>
            materials.Length switch { 0 => "$", 1 => Material(materials[0]), _ => MaterialList(materials) };

        private string MaterialList(IEnumerable<IfcMaterial> materials) => "LIST" + StepWriter.List(materials.Select(Material));

        private string Material(IfcMaterial? material)
        {
            if (material is null) return "$";
            string name = model.MaterialArgs(material);
            if ((material.R, material.G, material.B, material.Alpha) == (0.8, 0.8, 0.8, 1.0)) return $"MATERIAL({name})";
            return $"MATERIAL({name},{StepWriter.Real(material.R)},{StepWriter.Real(material.G)},{StepWriter.Real(material.B)}," +
                (material.Alpha == 1.0 ? "$)" : $"{StepWriter.Real(1.0 - material.Alpha)})");
        }

        internal bool ProfileValuesAgree(IfcProfileDef sweep, IfcMaterialProfile member) =>
            ProfileValue(sweep, null) == ProfileValue(member.Profile, member.ProfileXAxis, member.IsCurveProfile);

        private string ProfileValue(IfcProfileDef profile, IfcVector3? reference, bool isCurve = false)
        {
            var key = (profile, reference, isCurve);
            if (_profileValues.TryGetValue(key, out string? value)) return value;
            // A material profile's shape is emitted as a self-contained subtree. Number it locally from 1.
            var step = new StepWriter(8);
            model.WriteProfileDef(step, profile, preservePrecision: true, reference, isCurve);
            var records = new StringBuilder();
            for (int i = 0; i < step.EntityCount; i++)
            {
                var (_, type, arguments) = step.EntityAt(i);
                records.Append(type).Append('(').Append(arguments).Append(");");
            }
            _profileValues.Add(key, value = records.ToString());
            return value;
        }
    }
}
