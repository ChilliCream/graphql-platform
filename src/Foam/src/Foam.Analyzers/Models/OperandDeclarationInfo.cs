using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

internal readonly record struct OperandDeclarationInfo(
    string Name,
    TextSpan Identifier,
    TextSpan Scope,
    bool ConflictsWithParameter,
    bool IsInQueryLambda);
