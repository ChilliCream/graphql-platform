using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

internal readonly record struct NullTestInfo(
    ValueReference Variable,
    int Branch,
    TextSpan? Comparison = null,
    (TextSpan Subject, TextSpan Type)? TypeMatch = null,
    bool IncludesFollowingBranches = false)
{
    public bool AppliesTo(int branch) => Branch == branch || IncludesFollowingBranches && Branch < branch;
}
