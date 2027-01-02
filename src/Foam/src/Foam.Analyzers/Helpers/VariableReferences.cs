using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Reads which variable of the authored method an identifier depends on. A copy of an expression takes
/// its variables by this answer, never by name.
/// </summary>
internal static class VariableReferences
{
    /// <summary>
    /// Returns the local, parameter or range variable that decides what the identifier means, or null when
    /// no variable does.
    /// </summary>
    public static VariableReference? Find(
        SemanticModel model,
        IdentifierNameSyntax identifier,
        CancellationToken cancellationToken)
    {
        // For the name of a type that it does not know yet, C# offers a variable of that name.
        if (!IsVariableName(identifier) || SyntaxFacts.IsInTypeOnlyContext(identifier))
        {
            return null;
        }

        var info = model.GetSymbolInfo(identifier, cancellationToken);
        var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault(IsVariable);
        // A variable that has the name of its type also gives the static members of the type.
        var namesType = symbol is INamedTypeSymbol;
        // Generated factories do not exist yet, which can leave a name below one unbound.
        if (namesType || symbol is null && info.CandidateSymbols.IsEmpty)
        {
            // Roslyn returns range variables that share a name in an order that changes with each compilation.
            symbol = model
                .LookupSymbols(identifier.SpanStart, name: identifier.Identifier.ValueText)
                .Where(IsVariable)
                .OrderBy(static variable => variable.Locations.FirstOrDefault()?.SourceSpan.Start)
                .FirstOrDefault();
        }
        if (symbol is null
            || !IsVariable(symbol)
            // A local named like a parameter of its own lambda does not compile, so there is nothing to carry.
            || symbol
                is ILocalSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.AnonymousFunction } lambda }
                && lambda.Parameters.Any(parameter => parameter.Name == symbol.Name)
            || symbol.Locations.FirstOrDefault() is not { } location
            || location.SourceTree != identifier.SyntaxTree)
        {
            return null;
        }

        // Without the variable, a copy must not give the name another meaning. A read of the value cannot do
        // without it. nameof and code that never runs give no value, so they do not need it. A type name can
        // do without it too, unless a member would take the name over.
        var isNameOf = IsNameOfOperand(model, identifier, cancellationToken);
        var isRequired =
            !isNameOf
            && !IsExcluded(model, identifier, cancellationToken)
            && (!namesType || NamesMember(model, identifier));
        return new(location.SourceSpan.Start, isRequired, namesType)
        {
            // The name still has to compile. nameof also takes the name of a type.
            NeedsDeclaration =
                !isRequired && !namesType && !NamesMember(model, identifier, countsTypes: isNameOf)
        };
    }

    // The operator is the name that no method of that name takes over. The name of a method has a symbol or
    // candidates even where a missing generated factory leaves the call itself unresolved.
    private static bool IsNameOfOperand(
        SemanticModel model,
        IdentifierNameSyntax identifier,
        CancellationToken cancellationToken)
        => identifier
            .Ancestors()
            .OfType<InvocationExpressionSyntax>()
            .Any(call =>
                call.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" } name
                && call.ArgumentList.Span.Contains(identifier.Span)
                && model.GetSymbolInfo(name, cancellationToken) is { Symbol: null, CandidateSymbols: { IsEmpty: true } }
            );

    // The program never reads a value in code that a constant condition excludes, that no path reaches or
    // that sits in a local function that nothing names.
    private static bool IsExcluded(
        SemanticModel model,
        IdentifierNameSyntax identifier,
        CancellationToken cancellationToken)
    {
        for (SyntaxNode node = identifier; node.Parent is { } parent; node = parent)
        {
            switch (parent)
            {
                case ConditionalExpressionSyntax conditional
                    when node == conditional.WhenTrue && IsConstant(conditional.Condition, false)
                        || node == conditional.WhenFalse && IsConstant(conditional.Condition, true):
                    return true;
                case BinaryExpressionSyntax binary
                    when node == binary.Right
                        && (
                            binary.IsKind(SyntaxKind.LogicalAndExpression) && IsConstant(binary.Left, false)
                            || binary.IsKind(SyntaxKind.LogicalOrExpression) && IsConstant(binary.Left, true)):
                    return true;
                case LocalFunctionStatementSyntax local when !MethodNames.Read(local).Names(local):
                    return true;
            }
            // A local function can be called from code before it, and a label can be reached by a goto, which
            // the reachability of a single statement does not see.
            if (node is StatementSyntax statement
                && statement is not LocalFunctionStatementSyntax
                && model.AnalyzeControlFlow(statement) is { Succeeded: true, StartPointIsReachable: false }
                && !MethodNames.Read(statement).HasGoto)
            {
                return true;
            }
        }
        return false;

        bool IsConstant(ExpressionSyntax expression, bool value)
            => model.GetConstantValue(expression, cancellationToken) is { HasValue: true, Value: bool actual }
            && actual == value;
    }

    // What the name means outside the method, where no variable hides it.
    private static bool NamesMember(SemanticModel model, IdentifierNameSyntax identifier, bool countsTypes = false)
        => identifier.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } method
        && model
            .LookupSymbols(method.SpanStart, name: identifier.Identifier.ValueText)
            .Any(symbol => countsTypes || symbol is not (INamedTypeSymbol or INamespaceSymbol));

    /// <summary>
    /// Whether the identifier can be a read of a variable. A member named by a pattern or by an object
    /// or <c>with</c> initializer is not a read of a variable with that name.
    /// </summary>
    public static bool IsVariableName(IdentifierNameSyntax identifier)
        => ProjectionNames.IsUnqualifiedName(identifier)
        && identifier.FirstAncestorOrSelf<BaseExpressionColonSyntax>() is null
        && !(
            identifier.Parent
                is AssignmentExpressionSyntax
            {
                Parent.RawKind: (int)SyntaxKind.ObjectInitializerExpression
                        or (int)SyntaxKind.WithInitializerExpression
            } assignment
            && assignment.Left == identifier);

    private static bool IsVariable(ISymbol symbol)
        => symbol
            is ILocalSymbol
                or IParameterSymbol
                or IRangeVariableSymbol
                or IMethodSymbol { MethodKind: MethodKind.LocalFunction };
}

/// <summary>
/// What the reads of all variables of a method need to know about the whole method.
/// </summary>
internal sealed class MethodNames
{
    private static readonly ConditionalWeakTable<MethodDeclarationSyntax, MethodNames> s_methods = new();
    private readonly ILookup<string, TextSpan> _names;

    private MethodNames(MethodDeclarationSyntax method)
    {
        HasGoto = method.DescendantNodes().OfType<GotoStatementSyntax>().Any();
        _names = method
            .DescendantNodes()
            .OfType<SimpleNameSyntax>()
            .ToLookup(static name => name.Identifier.ValueText, static name => name.Span, StringComparer.Ordinal);
    }

    public bool HasGoto { get; }

    /// <summary>
    /// Whether code outside the local function names it.
    /// </summary>
    public bool Names(LocalFunctionStatementSyntax local)
        => _names[local.Identifier.ValueText].Any(name => !local.Span.Contains(name));

    public static MethodNames Read(SyntaxNode node)
        => s_methods.GetValue(
            node.FirstAncestorOrSelf<MethodDeclarationSyntax>()!,
            static method => new MethodNames(method));
}

/// <summary>
/// Where a variable is declared, whether a copy of the identifier that depends on it must receive it, and whether
/// the identifier means the type that has the name of the variable.
/// </summary>
internal readonly record struct VariableReference(int Declaration, bool IsRequired, bool NamesType)
{
    /// <summary>
    /// The name means nothing where the variable is not in scope, and the copy does not need its value.
    /// </summary>
    public bool NeedsDeclaration { get; init; }
}
