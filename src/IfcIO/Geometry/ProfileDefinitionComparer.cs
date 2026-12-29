using System.Runtime.CompilerServices;

namespace IfcIO.Geometry;

/// <summary>Finds the profiles that one written definition can stand for: copies of one source that are still equal.</summary>
internal sealed class ProfileDefinitionComparer : IEqualityComparer<IfcProfileDef>
{
    public static readonly ProfileDefinitionComparer Instance = new();

    public bool Equals(IfcProfileDef? x, IfcProfileDef? y) =>
        ReferenceEquals(x, y) || x is not null && y is not null && ReferenceEquals(x.Source ?? x, y.Source ?? y) &&
        (x.ProfileName, x.ProfileType) == (y.ProfileName, y.ProfileType) && (x, y) switch
        {
            (IfcArbitraryClosedProfileDef a, IfcArbitraryClosedProfileDef b) => a.CurvePoints.SequenceEqual(b.CurvePoints),
            (IfcArbitraryProfileDefWithVoids a, IfcArbitraryProfileDefWithVoids b) =>
                a.OuterBoundary.SequenceEqual(b.OuterBoundary) && a.InnerBoundaries.Count == b.InnerBoundaries.Count &&
                a.InnerBoundaries.Zip(b.InnerBoundaries).All(pair => pair.First.SequenceEqual(pair.Second)),
            (IfcCenterLineProfileDef a, IfcCenterLineProfileDef b) => a.Thickness == b.Thickness && a.CurvePoints.SequenceEqual(b.CurvePoints),
            _ => x.GetType() == y.GetType() && IfcBooleanResult.ProfileState(x) is { } state && state.Equals(IfcBooleanResult.ProfileState(y)),
        };

    public int GetHashCode(IfcProfileDef profile) => RuntimeHelpers.GetHashCode(profile.Source ?? profile);
}