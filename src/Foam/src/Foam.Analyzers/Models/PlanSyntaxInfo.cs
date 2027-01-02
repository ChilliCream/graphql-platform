using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

internal sealed record PlanSyntaxInfo
{
    public PlanForm? Form { get; init; }

    // The name a from or let clause introduces, as written.
    public string? RangeVariable { get; init; }

    // Whether the operation is a query whose select suppresses a null warning.
    public bool HasSuppressedSelect { get; init; }

    // Whether the variable of a pattern names a part of the matched value, such as a property of it.
    public bool NamesPart { get; init; }

    // The body of a branch, relative to the method. It is unset when no expression stands for the body.
    public TextSpan? BranchBody { get; init; }

    public EquatableArray<PlanLocalDeclarationInfo> Locals { get; init; }
}
