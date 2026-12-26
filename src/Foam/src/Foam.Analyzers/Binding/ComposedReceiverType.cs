using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Infers the result of a composition whose factories do not exist yet. Every step call becomes a value of its interface
/// type, and C# binds the operations around the calls as they are written.
/// </summary>
internal sealed class ComposedReceiverType(
    InspectionContext context,
    INamedTypeSymbol step,
    Func<ExpressionSyntax, PlanOperationInfo, ITypeSymbol?> readOperand,
    Func<ExpressionSyntax, bool> hasCertainValue,
    Func<CallOperationInfo, (ITypeSymbol Input, ITypeSymbol Value)?> readMethodGroup)
{
    // What replaces a node, given the node with the replacements inside of it.
    private readonly Dictionary<ExpressionSyntax, Func<ExpressionSyntax, ExpressionSyntax>> _replacements = [];

    /// <summary>
    /// Reads the type of the composition. <paramref name="bound"/> is the code that gives it this type.
    /// </summary>
    public ITypeSymbol? Infer(
        ExpressionSyntax expression,
        PlanOperationInfo operation,
        out (SemanticModel Model, ExpressionSyntax Code)? bound)
    {
        bound = null;
        if (!Visit(expression, operation) || _replacements.Count == 0)
        {
            return null;
        }

        // Keep the authored operators, continuations and query projections so the
        // compiler determines their result, including the types of range variables.
        var probe = _replacements.TryGetValue(expression, out var replace)
            ? replace(ReplaceInside(expression))
            : ReplaceInside(expression);
        var statement = SyntaxFactory.ExpressionStatement(probe);
        if (context.SemanticModel.TryGetSpeculativeSemanticModel(expression.SpanStart, statement, out var model))
        {
            // Only the linked plan knows the type of the value of a step before this composition.
            if (UnboundValues.IsGuessed(model, statement.Expression, context.CancellationToken))
            {
                return null;
            }
            bound = (model, statement.Expression);
        }
        return context
            .SemanticModel.GetSpeculativeTypeInfo(
                expression.SpanStart,
                probe,
                SpeculativeBindingOption.BindAsExpression)
            .Type;
    }

    private ExpressionSyntax ReplaceInside(ExpressionSyntax expression)
        => expression.ReplaceNodes(
            _replacements.Keys.Where(node => node != expression),
            (original, rewritten) => _replacements[original](rewritten));

    // Only a step call and a choice need a replacement. Any other operation takes its type from its children.
    private bool Visit(ExpressionSyntax root, PlanOperationInfo operation)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        switch (operation.Kind)
        {
            case Unknown:
                return false;
            // The items of the loop have no type yet, so C# would select the same overload again.
            case ForEach or ParallelForEach
                when FindSyntax(root, operation) is InvocationExpressionSyntax loop
                    && GuessedLoopTypes.IsGuessed(
                        context.SemanticModel,
                        context.Symbols,
                        loop,
                        context.CancellationToken):
                return false;
            case Choice:
                return VisitChoice(root, FindSyntax(root, operation), operation);
            case Call or Fallback:
                return VisitCall(FindSyntax(root, operation), operation);
            default:
                foreach (var child in operation.Children)
                {
                    if (!Visit(root, child))
                    {
                        return false;
                    }
                }
                return true;
        }
    }

    private bool VisitCall(ExpressionSyntax call, PlanOperationInfo operation)
    {
        if (operation is CallOperationInfo { IsFactoryMethodGroup: true } methodGroup)
        {
            return readMethodGroup(methodGroup) is not { } method
                || context.Symbols.Func is not { } func
                || IsClosed(method.Input)
                    && IsClosed(method.Value)
                    && Replace(call, func.Construct(method.Input, step.Construct(method.Value)), isCertain: true);
        }

        // C# can still bind a call that is no step of this project.
        return
            readOperand(call, operation) is not { } value
            || IsClosed(value) && Replace(call, step.Construct(value), hasCertainValue(call));
    }

    // The plan gives a choice the type of its first branch. The branches can differ in nullable annotations and element
    // names, so the wrapper takes the type of the same branch. 'Error' has none, and 'Ok' only when C# binds its value.
    private bool VisitChoice(ExpressionSyntax root, ExpressionSyntax choice, PlanOperationInfo operation)
    {
        var branches = ReadBranches(choice);
        var typed = -1;
        ITypeSymbol? okValue = null;
        for (var i = 0; i < branches.Length; i++)
        {
            var branch = ReadBranch(operation.Children[i]);
            if (IsFailure(branch))
            {
                continue;
            }

            okValue = branch.Kind == Ok ? ReadOkValue(branches[i]) : null;
            if (branch.Kind != Ok || okValue is not null)
            {
                typed = i;
                break;
            }
            // The rest of the composition can give this value its type when no other branch has one.
            typed = typed < 0 ? i : typed;
        }

        if (typed < 0
            || (okValue is not null
                ? !Replace(
                    branches[typed],
                    step.Construct(okValue),
                    !UnboundValues.IsUncertainResult(
                        context.SemanticModel,
                        branches[typed],
                        context.CancellationToken))
                : !Visit(root, operation.Children[typed])))
        {
            return false;
        }

        // The rest of the composition can read the variables that a condition or a pattern declares. Without any, only
        // the branch counts, and Roslyn can fail when it binds a pattern again.
        if (choice
                .DescendantNodes(node => !branches.Contains(node))
                .Any(static node => node is SingleVariableDesignationSyntax))
        {
            foreach (var other in branches.Where((_, i) => i != typed))
            {
                _replacements.Add(
                    other,
                    static _ => SyntaxFactory.LiteralExpression(SyntaxKind.DefaultLiteralExpression));
            }
        }
        else
        {
            _replacements.Add(choice, rewritten => ReadBranches(rewritten)[typed]);
        }
        return true;
    }

    private static ExpressionSyntax[] ReadBranches(ExpressionSyntax choice)
        => choice is ConditionalExpressionSyntax conditional
            ? [conditional.WhenTrue, conditional.WhenFalse]
            : [.. ((SwitchExpressionSyntax)choice).Arms.Select(static arm => arm.Expression)];

    private static bool IsFailure(PlanOperationInfo operation)
        => operation.Kind == Fail
        || operation.Kind == Choice && operation.Children.All(static branch => IsFailure(ReadBranch(branch)));

    private static ExpressionSyntax FindSyntax(ExpressionSyntax root, PlanOperationInfo operation)
        => root.FindNode(operation.Location.Span, getInnermostNodeForTie: true)
            .AncestorsAndSelf()
            .OfType<ExpressionSyntax>()
            .First(node => node.Span == operation.Location.Span);

    private ITypeSymbol? ReadOkValue(ExpressionSyntax expression)
        => context.ReadType(expression) is INamedTypeSymbol { Arity: 1 } result
        && !UnboundValues.IsGuessed(context.SemanticModel, expression, context.CancellationToken)
        && IsClosed(result.TypeArguments[0])
            ? result.TypeArguments[0]
            : null;

    // A branch that takes variables of the condition is a sequence that ends with the authored operation.
    private static PlanOperationInfo ReadBranch(PlanOperationInfo branch)
        => branch is { Kind: Sequence, Syntax.Form: PlanForm.Pattern }
            ? branch.Children[branch.Children.Count - 1]
            : branch;

    private bool Replace(ExpressionSyntax expression, ITypeSymbol replacement, bool isCertain)
    {
        if (ReadTypeName(context.SemanticModel, expression.SpanStart, replacement) is not { } type)
        {
            return false;
        }

        ExpressionSyntax value = SyntaxFactory.DefaultExpression(type);
        value = isCertain ? value : value.WithAdditionalAnnotations(UnboundValues.UncertainStep);
        _replacements.Add(expression, _ => value);
        return true;
    }

    internal static TypeSyntax? ReadTypeName(SemanticModel model, int position, ITypeSymbol symbol)
    {
        if (symbol.TypeKind is TypeKind.Error or TypeKind.Dynamic || symbol.IsAnonymousType)
        {
            return null;
        }

        if (GeneratedTypeNames.For(model.Compilation).Write(symbol, out _, out var aliases) is not { } text)
        {
            return null;
        }

        var name = SyntaxFactory.ParseTypeName(text);
        if (aliases is not null)
        {
            return name;
        }

        var resolved = model.GetSpeculativeTypeInfo(position, name, SpeculativeBindingOption.BindAsTypeOrNamespace);
        return SymbolEqualityComparer.Default.Equals(resolved.Type, symbol) ? name : null;
    }

    public static bool IsClosed(ITypeSymbol type)
        => type.TypeKind is not (TypeKind.Error or TypeKind.Dynamic)
        && !type.IsAnonymousType
        && !SymbolExtensions.HasOpenType(type);
}
