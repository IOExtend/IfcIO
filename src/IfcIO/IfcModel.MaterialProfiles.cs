using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static bool IsCompleteProfileSet(IfcMaterialProfileSet profiles) =>
        profiles.UnsupportedMemberId is null && !profiles.OmittedCompositeProfile;

    private static IfcMaterialConstituentSet ProfileInventory(IfcMaterialProfileSet profiles)
    {
        var inventory = new IfcMaterialConstituentSet { Name = profiles.Name, Description = profiles.Description };
        inventory.Constituents.AddRange(ReadProfileInventory(profiles));
        return inventory;
    }

    private string MaterialArgs(IfcMaterial material) => StepWriter.Str(material.Name) +
        (Schema == IfcSchema.Ifc4 ? $",{StepWriter.Str(material.Description)},{StepWriter.Str(material.Category)}" : "");

    private static string MaterialProfileArgs(IfcMaterialProfile member, string material, string profile)
    {
        if (member.Priority is < 0 or > 100)
            throw new InvalidDataException($"Cannot write material profile '{member.Name ?? member.Profile.ProfileName}': IFC4 profile priority must be between 0 and 100 when specified.");
        return $"{StepWriter.Str(member.Name)},{StepWriter.Str(member.Description)},{material},{profile}," +
            $"{member.Priority?.ToString(CultureInfo.InvariantCulture) ?? "$"},{StepWriter.Str(member.Category)}";
    }

    private int WriteMaterialProfileDef(StepWriter w, IfcMaterialProfile member)
    {
        if (!CanWriteMaterialProfile(member.Profile))
            throw new InvalidDataException($"Cannot write material profile '{member.Name ?? member.Profile.ProfileName}': its profile definition is invalid or unsupported.");
        return WriteProfileDef(w, member.Profile, preservePrecision: true, member.ProfileXAxis, member.IsCurveProfile);
    }

    private static void RequireMaterialProfiles(IfcMaterialProfileSet set)
    {
        if (set.MaterialProfiles.Count == 0)
            throw new InvalidDataException($"Cannot write material profile set '{set.Name}': at least one profile is required.");
    }

    private static IfcProfileDef? ReadMaterialProfile(GeometryReadContext ctx, int? id, double scale,
        out IfcVector3? reference, out bool isCurve)
    {
        reference = null;
        isCurve = false;
        if (ctx.Step.Find(id) is not { } source || ReadProfileType(source) is not bool curve ||
            curve && source.Type == "IFCARBITRARYPROFILEDEFWITHVOIDS") // WR1 requires AREA.
            return null;
        isCurve = curve;

        // The geometry reader can legitimately accept partial previews. Material assignments must instead
        // have a writable section, and must not turn legal print separators into omitted or default values.
        var record = new StepEntity
        {
            Id = source.Id, Type = source.Type, Revision = source.Revision,
            RawArgs = string.Join(",", source.Arguments.Select(token => StepWriter.TrimSeparators(token).ToString())),
        };
        IfcProfileDef? profile;
        if (record.Type == "IFCARBITRARYCLOSEDPROFILEDEF")
        {
            int remaining = IfcFaceTriangulator.MaxFaceVertices;
            if (ReadClosedProfileRing(ctx, record.GetRef(2), ref remaining) is { } ring)
                profile = new IfcArbitraryClosedProfileDef(ring, record.GetString(1) ?? "Profile");
            else if (ctx.Step.Find(record.GetRef(2)) is { Type: "IFCCIRCLE" or "IFCELLIPSE" or "IFCCOMPOSITECURVE" })
                profile = ParseProfile(ctx, record, out _, allowMaterialCurve: isCurve);
            else return null;
        }
        else
        {
            if (record.Type is not ("IFCARBITRARYPROFILEDEFWITHVOIDS" or "IFCCENTERLINEPROFILEDEF" or "IFCDERIVEDPROFILEDEF") &&
                !HasValidCompositePlacement(ctx.Step, record, 2, 2, allowOmitted: ctx.Schema != IfcSchema.Ifc2x3))
                return null;

            // These preview readers can approximate IFC4 edge radii or slopes. Do not write these as sharp profiles.
            if (record.Type is "IFCISHAPEPROFILEDEF" or "IFCLSHAPEPROFILEDEF" or "IFCUSHAPEPROFILEDEF")
            {
                int root = record.Type == "IFCLSHAPEPROFILEDEF" ? 6 : 7;
                if ((!record.IsNullParameter(root) && record.GetReal(root) is null) ||
                    record.Type == "IFCLSHAPEPROFILEDEF" && !record.IsNullParameter(4) && record.GetReal(4) is null ||
                    (ctx.Schema != IfcSchema.Ifc2x3 || record.Type != "IFCISHAPEPROFILEDEF") &&
                    (!Sharp(root + 1) || !Sharp(root + 2)))
                    return null;
            }
            profile = ParseProfile(ctx, record, out var rotation, allowMaterialCurve: isCurve);
            if (rotation.X != IfcVector3.UnitX) reference = rotation.X;
        }

        if (profile is not null)
        {
            profile.SourceProfile = (ctx.ProfileSource, source.Id);
            if (ctx.MaterialLinkedProfiles.TryGetValue(source.Id, out var identity)) profile.Source = identity;
        }
        if (profile is not null && scale != 1)
        {
            profile = IfcGeometryScaling.Scale(profile, scale, requireRepresentableLengths: true);
        }
        if (profile is null || !CanWriteMaterialProfile(profile)) return null;
        return profile;

        bool Sharp(int index) => record.IsNullParameter(index) || record.GetReal(index) == 0;
    }

    private static bool? ReadProfileType(StepEntity profile)
    {
        var token = profile.GetToken(0);
        if (token.Equals(".AREA.", StringComparison.OrdinalIgnoreCase)) return false;
        if (token.Equals(".CURVE.", StringComparison.OrdinalIgnoreCase)) return true;
        return null;
    }

    private static IfcMaterialProfileSet.CompositeSection? ReadMaterialCompositeProfile(GeometryReadContext ctx,
        StepEntity set, IReadOnlyList<IfcMaterialProfile> members)
    {
        if (ctx.Step.Find(set.GetTokenRef(3)) is not { Type: "IFCCOMPOSITEPROFILEDEF" } composite ||
            ReadProfileType(composite) is not bool isCurve) return null;
        var children = composite.GetTokenRefList(2, requireAll: true);
        if (children.Count < 2 || children.Distinct().Count() != children.Count ||
            members.Select(member => member.IsCurveProfile).Distinct().Count() != 1 ||
            !children.ToHashSet().SetEquals(members.Select(member => member.Profile.SourceProfile!.Value.Id))) return null;
        return new(composite.GetTokenString(1), composite.GetTokenString(3),
            children.Select(id => (ctx.ProfileSource, id)).ToArray(), isCurve);
    }

    private static Dictionary<(object Scope, int Id), IfcMaterialProfile>? CompositeProfileMembers(IfcMaterialProfileSet set)
    {
        if (set.CompositeProfile is not { } composite) return null;
        var members = new Dictionary<(object Scope, int Id), IfcMaterialProfile>();
        bool? isCurve = null;
        foreach (var member in set.MaterialProfiles)
        {
            isCurve ??= member.IsCurveProfile;
            if (isCurve != member.IsCurveProfile) return null;
            if (member.Profile.SourceProfile is not { } identity) return null;
            if (!members.TryAdd(identity, member) &&
                (!ReferenceEquals(member.Profile, members[identity].Profile) || member.ProfileXAxis != members[identity].ProfileXAxis ||
                    member.IsCurveProfile != members[identity].IsCurveProfile))
                return null;
        }
        return members.Count == composite.Profiles.Length && composite.Profiles.All(members.ContainsKey) ? members : null;
    }

    internal static bool CanWriteMaterialProfile(IfcProfileDef profile)
    {
        return profile switch
        {
            IfcRectangleProfileDef r => Positive(r.XDim) && Positive(r.YDim) && Finite(r.Position),
            IfcCircleProfileDef c => Positive(c.Radius) && Finite(c.Position),
            IfcEllipseProfileDef e => e.HasValidSemiAxes && e.HasValidPlacement,
            IfcRoundedRectangleProfileDef r => r.HasValidDimensions && r.HasValidPlacement,
            IfcRectangleHollowProfileDef r => r.HasValidDimensions && r.HasValidPlacement,
            IfcCircleHollowProfileDef c => c.IsValid,
            IfcIShapeProfileDef i => Positive(i.OverallWidth) && Positive(i.OverallDepth) && Positive(i.WebThickness) &&
                Positive(i.FlangeThickness) && i.WebThickness < i.OverallWidth && i.FlangeThickness < i.OverallDepth / 2 &&
                i.HasValidFillet && Finite(i.Position),
            IfcLShapeProfileDef l => Positive(l.Width) && Positive(l.Depth) && Positive(l.Thickness) &&
                l.Thickness < Math.Min(l.Width, l.Depth) && l.HasValidFillet &&
                Finite(l.Position + IfcLShapeProfileDef.CentreOffset(l.Width, l.Depth)),
            IfcUShapeProfileDef u => Positive(u.Depth) && Positive(u.FlangeWidth) && Positive(u.WebThickness) &&
                Positive(u.FlangeThickness) && u.WebThickness < u.FlangeWidth && u.FlangeThickness < u.Depth / 2 &&
                u.HasValidFillet && u.HasValidPlacement && Finite(u.Position + IfcUShapeProfileDef.CentreOffset(u.FlangeWidth, u.RotationRadians)),
            IfcTrapeziumProfileDef t => t.HasValidDimensions && t.HasValidPlacement,
            IfcZShapeProfileDef z => z.HasValidDimensions && z.HasValidPlacement && z.HasValidFillet,
            IfcCenterLineProfileDef c => c.IsValid,
            IfcArbitraryProfileDefWithVoids v => v.TriangulatedCap is not null,
            IfcArbitraryClosedProfileDef p => IsWritableRing(p.CurvePoints),
            IfcAsymmetricIShapeProfileDef or IfcCShapeProfileDef or IfcTShapeProfileDef => CanWriteSweptProfile(profile, IfcSchema.Ifc4),
            _ => false,
        };

        static bool Finite(IfcVector3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y);
        static bool IsWritableRing(List<IfcVector3> ring)
        {
            int count = ring.Count;
            while (count > 1 && ring[0] == ring[count - 1]) count--;
            return count is >= 3 and <= IfcFaceTriangulator.MaxFaceVertices &&
                ring.All(p => p.Z == 0 && Finite(p)) &&
                IfcFaceTriangulator.Triangulate(ring, [new(Enumerable.Range(0, count).ToArray(), true)], strictPolygon: true) is not null;
        }
    }

    private static bool Positive(double value) => value > 0 && double.IsFinite(value);
}
