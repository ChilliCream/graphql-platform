using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Stands for a variable of a known type in an expression that C# binds again.
/// </summary>
internal static class TypedPlaceholder
{
    /// <summary>
    /// Creates an expression of the type that is not a constant. C# converts a constant such as <c>default(int)</c> to
    /// <c>byte</c> or to an enum, so it can select an overload that does not take the variable.
    /// </summary>
    public static ExpressionSyntax Create(string type, bool canBeNull = false)
        => SyntaxFactory.ParseExpression($"(true ? default({type}){(canBeNull ? "" : "!")} : throw null!)");
}
