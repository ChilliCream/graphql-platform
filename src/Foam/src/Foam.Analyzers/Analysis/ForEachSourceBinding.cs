using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Reads the types of loop items and projected values that depend on the value of a step, against the current method and
/// without retaining symbols in analyzed plans.
/// </summary>
internal sealed class ForEachSourceBinding(
    SemanticModel model,
    MethodDeclarationSyntax method,
    CancellationToken cancellationToken)
{
    /// <summary>
    /// Reads the item of a loop. It has a name for the code that runs, and a type only when that type is certain.
    /// </summary>
    public (string Name, FlowTypeInfo? Type)? ReadItem(TextSpan source, FlowState state)
    {
        if (FindExpression(source) is not { } expression
            || ReadItem(model, method, expression, name => FindSlot(name, state)?.Type, cancellationToken)
                is not { } item)
        {
            return null;
        }

        return (
            GeneratedTypeNames.For(model.Compilation).Format(item),
            ReadCertainType(expression, state) is null ? null : FlowTypeInspector.Read(model.Compilation, item));
    }

    /// <summary>
    /// Reads the type of a projected value. A check counts only for a value with a known type, so there is none when C#
    /// can still give the expression another type.
    /// </summary>
    public FlowTypeInfo? ReadValue(TextSpan source, FlowState state)
        => FindExpression(source) is { } expression
            ? FlowTypeInspector.Read(model.Compilation, ReadCertainType(expression, state))
            : null;

    // The expression is bound once with the types of the plan. A variable without a type stays as it is written, so it
    // makes the type uncertain. So does a step, which gets its factory and its interface later.
    private ITypeSymbol? ReadCertainType(ExpressionSyntax expression, FlowState state)
    {
        if (ReplaceSlots(model, expression, FindType, cancellationToken) is not { } probe)
        {
            return null;
        }

        var statement = SyntaxFactory.ExpressionStatement(probe);
        if (!model.TryGetSpeculativeSemanticModel(expression.SpanStart, statement, out var linked))
        {
            return null;
        }

        var type = linked.GetTypeInfo(statement.Expression, cancellationToken).Type;
        return ValueExpressionInspector.IsUnbound(type)
            || ValueExpressionInspector.HasUnboundPart(type!)
            || UnboundValues.IsUncertain(linked, statement.Expression, cancellationToken)
                ? null
                : type;

        string? FindType(IdentifierNameSyntax name)
            => FindSlot(name, state)?.CertainType;
    }

    private ExpressionSyntax? FindExpression(TextSpan source)
    {
        var span = new TextSpan(method.SpanStart + source.Start, source.Length);
        return method.FindNode(span, getInnermostNodeForTie: true) is ExpressionSyntax expression
            && expression.Span == span
            ? expression
            : null;
    }

    private FlowValue? FindSlot(IdentifierNameSyntax name, FlowState state)
        => VariableReferences.Find(model, name, cancellationToken) is { } reference
            ? state.Lookup(new(name.Identifier.ValueText, reference.Declaration - method.SpanStart))
            : null;

    public static bool ReadsSlot(SemanticModel model, ExpressionSyntax expression, CancellationToken cancellationToken)
        => Names(expression).Any(name => IsExternalSlot(model, name, expression.Span, cancellationToken));

    public static ITypeSymbol? ReadItem(
        SemanticModel model,
        MethodDeclarationSyntax method,
        ExpressionSyntax expression,
        Func<IdentifierNameSyntax, string?> lookup,
        CancellationToken cancellationToken)
    {
        var item = ForEachTypes.ElementType(model.Compilation, Bind(model, expression, lookup, cancellationToken));
        return
            item is not null
            && GeneratedTypeNames.For(model.Compilation).FindUnavailable(item) is null
            && CanWrite(item, method)
            ? item
            : null;
    }

    public static ITypeSymbol? Bind(
        SemanticModel model,
        ExpressionSyntax expression,
        Func<IdentifierNameSyntax, string?> lookup,
        CancellationToken cancellationToken)
        => ReplaceSlots(model, expression, lookup, cancellationToken) is { } probe
            ? model
                .GetSpeculativeTypeInfo(expression.SpanStart, probe, SpeculativeBindingOption.BindAsExpression)
                .Type
            : null;

    // Puts a value of the planned type in place of each variable, or returns null when no variable has one.
    private static ExpressionSyntax? ReplaceSlots(
        SemanticModel model,
        ExpressionSyntax expression,
        Func<IdentifierNameSyntax, string?> lookup,
        CancellationToken cancellationToken)
    {
        Dictionary<SyntaxNode, Func<SyntaxNode, SyntaxNode>>? replacements = null;
        foreach (var name in Names(expression))
        {
            if (IsExternalSlot(model, name, expression.Span, cancellationToken) && lookup(name) is { } type)
            {
                (replacements ??= []).Add(name, _ => TypedPlaceholder.Create(type));
                // A tuple element or an anonymous member takes its name from the variable.
                var use = OperandInspector.ReadUseFlags(name);
                if ((use & ConditionUseFlags.TupleElement) != 0)
                {
                    replacements.Add(
                        name.Parent!,
                        node => ((ArgumentSyntax)node).WithNameColon(SyntaxFactory.NameColon(name.WithoutTrivia())));
                }
                else if ((use & ConditionUseFlags.AnonymousMember) != 0)
                {
                    replacements.Add(
                        name.Parent!,
                        node =>
                            ((AnonymousObjectMemberDeclaratorSyntax)node).WithNameEquals(
                                SyntaxFactory.NameEquals(name.WithoutTrivia())));
                }
            }
        }

        return replacements is null
            ? null
            : expression.ReplaceNodes(replacements.Keys, (original, node) => replacements[original](node));
    }

    private static IEnumerable<IdentifierNameSyntax> Names(ExpressionSyntax expression)
        => expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Where(ProjectionNames.IsUnqualifiedName);

    private static bool IsExternalSlot(
        SemanticModel model,
        IdentifierNameSyntax name,
        TextSpan expression,
        CancellationToken cancellationToken)
        => model.GetSymbolInfo(name, cancellationToken).Symbol is { } symbol
        && symbol is IParameterSymbol or IRangeVariableSymbol
        && !IsDeclaredIn(symbol, expression);

    private static bool IsDeclaredIn(ISymbol symbol, TextSpan expression)
        => symbol.DeclaringSyntaxReferences.Any(reference => expression.Contains(reference.Span));

    internal static bool CanWrite(ITypeSymbol type, MethodDeclarationSyntax method)
        => type.TypeKind != TypeKind.Error
        && type switch
        {
            ITypeParameterSymbol parameter => parameter.ContainingSymbol.DeclaringSyntaxReferences.Any(reference =>
                reference.SyntaxTree == method.SyntaxTree && reference.Span.Contains(method.Span)
            ),
            INamedTypeSymbol named => named.TypeArguments.All(argument => CanWrite(argument, method))
                && (named.ContainingType is null || CanWrite(named.ContainingType, method)),
            IArrayTypeSymbol array => CanWrite(array.ElementType, method),
            IPointerTypeSymbol pointer => CanWrite(pointer.PointedAtType, method),
            _ => true
        };

    public static ForEachSourceBinding? Create(
        Compilation compilation,
        PlanNodeSourceInfo source,
        CancellationToken cancellationToken)
    {
        var tree = PlanNodeSemanticInspector.FindUniqueTree(compilation, source.OriginalPath ?? source.Path);
        var span = new TextSpan(source.Start, source.Method.Length);
        if (tree is null
            || span.End > tree.Length
            || tree.GetRoot(cancellationToken).FindNode(span, getInnermostNodeForTie: true)
                is not MethodDeclarationSyntax method
            || method.Span != span
            || method.ToString() != source.Method)
        {
            return null;
        }

        return new(compilation.GetSemanticModel(tree), method, cancellationToken);
    }
}
