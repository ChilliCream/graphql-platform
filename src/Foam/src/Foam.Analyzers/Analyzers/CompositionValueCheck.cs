using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Finds the values and variables of a composition whose type changed after Foam wrote the plan. The plan computes each
/// value in a method that returns the type that Foam read. Code from another generator can change that type, and so can
/// the interface and the error type that Foam itself generates for a step.
/// </summary>
internal sealed class CompositionValueCheck
{
    private readonly SemanticModel _model;
    private readonly SyntaxTree _planTree;
    private readonly CancellationToken _cancellationToken;
    private readonly Dictionary<LinePositionSpan, SyntaxNode> _values = [];
    private readonly SingleVariableDesignationSyntax[] _variables;
    private SemanticModel? _plan;

    private CompositionValueCheck(
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        SyntaxTree planTree,
        CancellationToken cancellationToken)
    {
        _model = model;
        _planTree = planTree;
        _cancellationToken = cancellationToken;
        _variables = syntax.DescendantNodes().OfType<SingleVariableDesignationSyntax>().ToArray();
        foreach (var node in syntax.DescendantNodes())
        {
            // The plan tests a condition as a 'bool', which CompositionConditionCheck covers.
            if (node is ExpressionSyntax or BlockSyntax
                && (node.Parent is not ConditionalExpressionSyntax conditional || conditional.Condition != node))
            {
                var span = node.GetLocation().GetMappedLineSpan().Span;
                if (!_values.ContainsKey(span))
                {
                    _values.Add(span, node);
                }
            }
        }
    }

    private SemanticModel Plan => _plan ??= _model.Compilation.GetSemanticModel(_planTree);

    public static IEnumerable<ChangedValue> FindChanged(
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        INamedTypeSymbol owner,
        SyntaxTree? planTree,
        CancellationToken cancellationToken)
    {
        if (planTree is null)
        {
            yield break;
        }

        var path = PlanLowering.LineDirectiveFile(syntax.GetLocation().GetMappedLineSpan().Path);
        var prefix = PrivateCompositionNames.HelperPrefix(syntax.Identifier.ValueText);
        CompositionValueCheck? check = null;
        // The plan computes the value of a resource in two copies.
        var values = new HashSet<SyntaxNode>();
        foreach (var helper in owner.GetMembers().OfType<IMethodSymbol>())
        {
            // A call returns a step, which CompositionFactoryCheck compares. CompositionErrorCheck compares the errors.
            if (!helper.Name.StartsWith(prefix, StringComparison.Ordinal)
                || helper.Name.StartsWith(prefix + "Call_", StringComparison.Ordinal)
                || helper.ReturnType.ToDisplayString(SymbolExtensions.s_runtimeTypeFormat) == PlanLowering.FailureType
                || helper.DeclaringSyntaxReferences.FirstOrDefault() is not { } reference
                || reference.SyntaxTree != planTree
                || FindDirective(reference.GetSyntax(cancellationToken), path) is not { } directive)
            {
                continue;
            }

            check ??= new(model, syntax, planTree, cancellationToken);
            if (check.FindChanged(helper, directive, prefix) is { } changed
                && values.Add(changed.Value))
            {
                yield return changed;
            }
        }
    }

    private ChangedValue? FindChanged(IMethodSymbol helper, LineSpanDirectiveTriviaSyntax directive, string prefix)
    {
        var copy = directive.ParentTrivia.Token.Parent;
        if (copy is ReturnStatementSyntax { Expression: { } choice }
            && helper.ReturnType is INamedTypeSymbol { IsTupleType: true } passed
            && (
                helper.Name.StartsWith(prefix + "Condition", StringComparison.Ordinal)
                || helper.Name.StartsWith(prefix + "Switch", StringComparison.Ordinal)))
        {
            return FindChangedVariable(choice, passed);
        }

        var span = new LinePositionSpan(
            CompositionFactoryCheck.Position(directive.Start),
            CompositionFactoryCheck.Position(directive.End, inclusiveEnd: true));
        if (!_values.TryGetValue(span, out var value))
        {
            return null;
        }

        var values = (copy, value) switch
        {
            (ReturnStatementSyntax, ExpressionSyntax authored) => copy.DescendantNodes()
                .OfType<ExpressionSyntax>()
                .Where(node => SyntaxFactory.AreEquivalent(node, authored))
                .Take(1)
                .Select(node => (Authored: authored, Copy: node)),
            // C# takes the type of the block from one of its results and converts the other ones.
            (BlockSyntax, BlockSyntax) => ReadResults(value)
                .Zip(ReadResults(copy), static (authored, copied) => (Authored: authored, Copy: copied))
                .Where(pair =>
                    _model.GetTypeInfo(pair.Authored, _cancellationToken) is { Type: { } type } info
                    && IsSameType(type, info.ConvertedType)
                ),
            _ => []
        };
        return values
            .Select(pair =>
            {
                var info = _model.GetTypeInfo(pair.Authored, _cancellationToken);
                // A Map helper invokes its copied method group. The delegate type belongs to the cast, not the return.
                var planned =
                    info.Type is null
                    && pair.Copy.Parent is CastExpressionSyntax cast
                    && _model.GetConversion(pair.Authored, _cancellationToken).IsMethodGroup
                        ? Plan.GetTypeInfo(cast, _cancellationToken).Type ?? helper.ReturnType
                        : helper.ReturnType;
                return (pair.Copy, pair.Authored, Info: info, Planned: planned);
            })
            .Where(item =>
                (item.Info.Type ?? item.Info.ConvertedType) is { TypeKind: not TypeKind.Error }
                && !IsSameType(item.Info.Type, item.Planned)
                && !IsSameType(item.Info.ConvertedType, item.Planned)
                // The copy reads an earlier value in the type of the plan. When only that value changed, the copy keeps
                // the type that Foam read, and the earlier value is the one to report.
                // A lambda has no type of its own that could tell.
                && (
                    item.Info.Type is null
                    || IsSameType(Plan.GetTypeInfo(item.Copy, _cancellationToken).Type, item.Info.Type))
                && !IsInRejectedCall(item.Authored)
            )
            .Select(item => new ChangedValue(item.Authored, (item.Info.Type ?? item.Info.ConvertedType)!, item.Planned))
            .FirstOrDefault();
    }

    // C# converts a value to the type of the plan when it binds the call around it, as for the source of a loop. While
    // an error keeps C# from binding that call, the value has no converted type, and the C# error is enough. An outer
    // call does not matter, because C# binds the inner one without it. A dynamic call has no symbol and no error.
    private bool IsInRejectedCall(ExpressionSyntax value)
        => value
            .Ancestors()
            .FirstOrDefault(static node =>
                node is InvocationExpressionSyntax or QueryClauseSyntax or SelectOrGroupClauseSyntax
            )
            is InvocationExpressionSyntax call
        && _model.GetSymbolInfo(call, _cancellationToken)
            is { Symbol: null, CandidateReason: not CandidateReason.LateBound };

    // The copy of a choice returns the variables that a branch reads next to the index of the branch.
    private ChangedValue? FindChangedVariable(ExpressionSyntax choice, INamedTypeSymbol passed)
    {
        var branches = choice switch
        {
            ConditionalExpressionSyntax conditional => [conditional.WhenTrue, conditional.WhenFalse],
            SwitchExpressionSyntax match => match.Arms.Select(static arm => arm.Expression),
            _ => []
        };
        var declarations = choice.DescendantNodes().OfType<SingleVariableDesignationSyntax>().ToArray();
        return branches
            .OfType<TupleExpressionSyntax>()
            .SelectMany(branch =>
                branch
                    .Arguments.Select(static argument => argument.Expression)
                    .Select(
                        (read, index) =>
                            (
                                Read: read is PostfixUnaryExpressionSyntax forgiven ? forgiven.Operand : read,
                                PlanType: passed.TupleElements[index].Type))
            )
            .Where(static item => item.Read is IdentifierNameSyntax)
            .SelectMany(item =>
                declarations
                    .Where(declaration =>
                        declaration.Identifier.ValueText == ((IdentifierNameSyntax)item.Read).Identifier.ValueText
                    )
                    .Select(declaration => FindChangedVariable(declaration, item.Read, item.PlanType))
            )
            .FirstOrDefault(static changed => changed is not null);
    }

    private ChangedValue? FindChangedVariable(
        SingleVariableDesignationSyntax declaration,
        ExpressionSyntax read,
        ITypeSymbol planType)
    {
        var start = declaration.GetLocation().GetMappedLineSpan().Span.Start;
        var variable = _variables.FirstOrDefault(item => item.GetLocation().GetMappedLineSpan().Span.Start == start);
        return
            variable is not null
            && _model.GetDeclaredSymbol(variable, _cancellationToken)
                is ILocalSymbol { Type: { TypeKind: not TypeKind.Error } type }
            && (type.IsRefLikeType || !IsSameType(type, planType))
            // Another arm can declare a variable of the same name.
            && Plan.GetSymbolInfo(read, _cancellationToken).Symbol is ILocalSymbol local
            && SymbolEqualityComparer.Default.Equals(local, Plan.GetDeclaredSymbol(declaration, _cancellationToken))
            && IsSameType(local.Type, type)
            ? new(variable, type, planType)
            : null;
    }

    private static LineSpanDirectiveTriviaSyntax? FindDirective(SyntaxNode helper, string path)
        => helper
            .DescendantTrivia()
            .Select(static trivia => trivia.GetStructure())
            .OfType<LineSpanDirectiveTriviaSyntax>()
            .FirstOrDefault(directive => !directive.ContainsDiagnostics && directive.File.ValueText == path);

    private static IEnumerable<ExpressionSyntax> ReadResults(SyntaxNode block)
        => block
            .DescendantNodes(static node =>
                node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            )
            .OfType<ReturnStatementSyntax>()
            .Select(static statement => statement.Expression)
            .OfType<ExpressionSyntax>();

    // The plan has no tuple names, and a nullable annotation does not make another type. The text has neither, but it
    // keeps 'dynamic' apart from 'object'.
    private static bool IsSameType(ITypeSymbol? left, ITypeSymbol? right)
        => SymbolEqualityComparer.Default.Equals(left, right)
        || left is not null
            && right is not null
            && left.ToDisplayString(SymbolExtensions.s_runtimeTypeFormat)
                == right.ToDisplayString(SymbolExtensions.s_runtimeTypeFormat);

    /// <summary>
    /// An authored value or variable with its type and the type in the plan. The two are the same type only for a
    /// variable of a ref struct type, which cannot be the type of a plan value.
    /// </summary>
    internal sealed record ChangedValue(SyntaxNode Value, ITypeSymbol Type, ITypeSymbol PlanType);
}
