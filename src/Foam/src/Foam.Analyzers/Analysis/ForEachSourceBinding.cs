using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analysis;

/// <summary>Resolves loop slots against the current method, without retaining symbols in analyzed plans.</summary>
internal sealed class ForEachSourceBinding(
    SemanticModel model,
    MethodDeclarationSyntax method,
    CancellationToken cancellationToken)
{
    public (string Name, FlowTypeInfo Type)? ReadItem(TextSpan source, FlowState state)
    {
        var span = new TextSpan(method.SpanStart + source.Start, source.Length);
        if (method.FindNode(span, getInnermostNodeForTie: true) is not ExpressionSyntax expression
            || expression.Span != span)
        {
            return null;
        }

        var symbol = ReadItem(
            model,
            method,
            expression,
            name =>
                VariableReferences.Find(model, name, cancellationToken) is { } reference
                    ? state.Lookup(new(name.Identifier.ValueText, reference.Declaration - method.SpanStart))?.Type
                    : null,
            cancellationToken);
        return FlowTypeInspector.Read(model.Compilation, symbol) is { } type
            ? (GeneratedTypeNames.For(model.Compilation).Format(symbol!), type)
            : null;
    }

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
    {
        Dictionary<SyntaxNode, Func<SyntaxNode, SyntaxNode>>? replacements = null;
        foreach (var name in Names(expression))
        {
            if (IsExternalSlot(model, name, expression.Span, cancellationToken) && lookup(name) is { } type)
            {
                (replacements ??= new()).Add(name, _ => SyntaxFactory.ParseExpression($"(default({type})!)"));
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
            : model
                .GetSpeculativeTypeInfo(
                    expression.SpanStart,
                    expression.ReplaceNodes(replacements.Keys, (original, node) => replacements[original](node)),
                    SpeculativeBindingOption.BindAsExpression)
                .Type;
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
        && !symbol.DeclaringSyntaxReferences.Any(reference => expression.Contains(reference.Span));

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
