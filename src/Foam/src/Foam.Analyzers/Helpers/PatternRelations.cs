using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Compares the values that two patterns take. Every answer is certain: a pair that it cannot compare gives false.
/// </summary>
internal static class PatternRelations
{
    /// <summary>
    /// Whether no value matches both patterns.
    /// </summary>
    public static bool AreDisjoint(
        PatternSyntax first,
        PatternSyntax second,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        return Compare(first, second);

        bool Compare(PatternSyntax left, PatternSyntax right)
            => (left, right) switch
            {
                (ParenthesizedPatternSyntax inner, _) => Compare(inner.Pattern, right),
                (_, ParenthesizedPatternSyntax inner) => Compare(left, inner.Pattern),
                (BinaryPatternSyntax both, _) => CompareParts(both, right),
                (_, BinaryPatternSyntax both) => CompareParts(both, left),
                (ConstantPatternSyntax one, ConstantPatternSyntax other)
                    when ReadConstant(one.Expression, model, cancellationToken) is { } value
                        && ReadConstant(other.Expression, model, cancellationToken) is { } otherValue =>
                    value.GetType() == otherValue.GetType() && !value.Equals(otherValue),
                (RecursivePatternSyntax one, RecursivePatternSyntax other) => HaveUnrelatedTypes(one, other)
                    || HaveDisjointParts(one, other),
                _ => HaveUnrelatedTypes(left, right)
            };

        bool CompareParts(BinaryPatternSyntax both, PatternSyntax other)
            => both.IsKind(SyntaxKind.OrPattern)
                ? Compare(both.Left, other) && Compare(both.Right, other)
                : Compare(both.Left, other) || Compare(both.Right, other);

        bool HaveDisjointParts(RecursivePatternSyntax one, RecursivePatternSyntax other)
            => one.PropertyPatternClause is { } properties
                && other.PropertyPatternClause is { } otherProperties
                && properties.Subpatterns.Any(part =>
                    otherProperties.Subpatterns.Any(item =>
                        ReadMember(item) == ReadMember(part) && Compare(part.Pattern, item.Pattern)
                    )
                )
            || one.PositionalPatternClause is { } positions
                && other.PositionalPatternClause is { } otherPositions
                && positions.Subpatterns.Count == otherPositions.Subpatterns.Count
                && positions.Subpatterns.Where((part, i) =>
                    part.ExpressionColon is null
                    && otherPositions.Subpatterns[i].ExpressionColon is null
                    && Compare(part.Pattern, otherPositions.Subpatterns[i].Pattern)
                ).Any();

        bool HaveUnrelatedTypes(PatternSyntax one, PatternSyntax other)
            => ReadType(one) is { } type
            && ReadType(other) is { } otherType
            && !IsOrInherits(type, otherType)
            && !IsOrInherits(otherType, type);

        // A value can have two interfaces, but not two classes or structs.
        INamedTypeSymbol? ReadType(PatternSyntax pattern)
        {
            var name = pattern switch
            {
                DeclarationPatternSyntax declaration => declaration.Type,
                RecursivePatternSyntax recursive => recursive.Type,
                TypePatternSyntax type => type.Type,
                // C# parses the name of a type as a constant.
                ConstantPatternSyntax constant => constant.Expression,
                _ => null
            };
            return
                name is not null
                && model.GetSymbolInfo(name, cancellationToken).Symbol
                    is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Enum } symbol
                ? symbol.OriginalDefinition
                : null;
        }
    }

    /// <summary>
    /// Whether the second pattern takes every value that the first one takes, and the first one tests nothing for null.
    /// </summary>
    public static bool IsIncluded(
        PatternSyntax pattern,
        PatternSyntax other,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        if (pattern is ConstantPatternSyntax constant)
        {
            return TakesEveryValue(other) && ReadConstant(constant.Expression, model, cancellationToken) is not null;
        }
        if (pattern is not RelationalPatternSyntax bound)
        {
            return false;
        }
        if (TakesEveryValue(other))
        {
            return true;
        }
        if (other is not RelationalPatternSyntax otherBound
            || bound.OperatorToken.RawKind != otherBound.OperatorToken.RawKind
            || ReadConstant(bound.Expression, model, cancellationToken) is not IComparable value
            || ReadConstant(otherBound.Expression, model, cancellationToken) is not { } otherValue
            || value.GetType() != otherValue.GetType())
        {
            return false;
        }

        var order = value.CompareTo(otherValue);
        return bound.OperatorToken.RawKind is (int)SyntaxKind.GreaterThanToken or (int)SyntaxKind.GreaterThanEqualsToken
            ? order >= 0
            : order <= 0;

        static bool TakesEveryValue(PatternSyntax pattern)
            => pattern is DiscardPatternSyntax or VarPatternSyntax { Designation: SingleVariableDesignationSyntax };
    }

    private static object? ReadConstant(
        ExpressionSyntax expression,
        SemanticModel model,
        CancellationToken cancellationToken)
        => model.GetConstantValue(expression, cancellationToken).Value;

    private static string? ReadMember(SubpatternSyntax part) => part.ExpressionColon?.Expression.ToString();

    private static bool IsOrInherits(INamedTypeSymbol type, INamedTypeSymbol parent)
    {
        for (var current = type; current is not null; current = current.BaseType?.OriginalDefinition)
        {
            if (SymbolEqualityComparer.Default.Equals(current, parent))
            {
                return true;
            }
        }
        return false;
    }
}
