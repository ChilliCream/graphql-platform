using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Binding;

// A local step shadowing an equivalent import changes which execution
// optimizations are legal, even if the two contracts compare equal.
internal readonly record struct StepBinding(StepContract? Contract, bool Ambiguous, bool Imported)
{
    public LocationInfo Location { get; init; }
    public EquatableArray<StepIdentityInfo> Candidates { get; init; }
}
