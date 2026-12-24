using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record ErrorPatternInfo(
    bool CoversAll,
    bool HasGuard,
    EquatableArray<ErrorTypeInfo> Types,
    EquatableArray<ErrorTypeInfo> PartialTypes,
    bool HasUnclassifiedAlternative)
{
    public bool Covers(ErrorTypeInfo error) => !HasGuard && (CoversAll || Types.Any(type => type.Covers(error)));

    public bool CanMatch(ErrorTypeInfo error)
        => CoversAll
        || HasUnclassifiedAlternative
        || PartialTypes.Count != 0
        || Types.Any(type => type.CanMatch(error));

    public bool CanMatchDeclaredCase(ErrorTypeInfo error)
        => CoversAll
        || HasUnclassifiedAlternative
        || Types.Any(type => type.CanShareInstanceWith(error))
        || PartialTypes.Any(type => type.CanShareInstanceWith(error));
}
