using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// The execution signature and source body of one declaration during inspection.
/// </summary>
internal readonly record struct ExecutionMethod(
    IMethodSymbol Symbol,
    MethodDeclarationSyntax Syntax,
    ExecutionMethodKind Kind,
    ITypeSymbol ValueType,
    EquatableArray<ExecutionParameterInfo> Parameters)
{
    /// <summary>
    /// Gets the shape of the authored return value.
    /// </summary>
    public ExecutionReturn Return { get; init; }

    /// <summary>
    /// Gets the task kind of the return type, or synchronous for an ordinary value.
    /// </summary>
    public static ExecutionMethodKind TaskKind(ITypeSymbol type)
        => type is INamedTypeSymbol { Arity: 0 or 1, ContainingType: null, Name: "Task" or "ValueTask" } named
        && named.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks"
            ? named.Name == "Task"
                ? ExecutionMethodKind.Task
                : ExecutionMethodKind.ValueTask
            : ExecutionMethodKind.Sync;
}
