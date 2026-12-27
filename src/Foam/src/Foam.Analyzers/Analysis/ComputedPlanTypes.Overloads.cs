using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds the overload that C# selects for a step as an argument once the step has its interface. Before, only an
/// overload that takes a base type of the step, such as <c>object</c>, fits it.
/// </summary>
internal partial class ComputedPlanTypes
{
    // The expression with a value of the type IStep<T> in place of each step of the project that C# converts. Null when
    // it has no such step.
    private string? StateSteps(SyntaxNode expression)
    {
        Dictionary<SyntaxNode, ExpressionSyntax>? steps = null;
        foreach (var value in expression.DescendantNodesAndSelf().OfType<ExpressionSyntax>())
        {
            if (FindConvertedStep(value) is { } step
                && ExtensionCallResolver.GetDeclaredValueType(step, KnownTypeSymbols.GetOrCreate(model.Compilation))
                    is { } result)
            {
                (steps ??= []).Add(value, TypedPlaceholder.Create($"global::Foam.IStep<{_names.Format(result)}>"));
            }
        }
        return steps is null ? null : expression.ReplaceNodes(steps.Keys, (value, _) => steps[value]).ToString();
    }

    // Only a parameter of type object fits a step less than one of its interface. A call that passes the step as its own
    // type, a base record, an interface that the author wrote or through a conversion does not change.
    private INamedTypeSymbol? FindConvertedStep(ExpressionSyntax value)
    {
        var receiver =
            value.Parent is MemberAccessExpressionSyntax member && member.Expression == value ? member : null;
        if (receiver is null && value.Parent is not ArgumentSyntax { Parent: BaseArgumentListSyntax })
        {
            return null;
        }

        if (model.GetTypeInfo(value, cancellationToken).Type is not INamedTypeSymbol step
            || !SymbolEqualityComparer.Default.Equals(step.ContainingAssembly, model.Compilation.Assembly)
            || !step.HasAttribute(KnownTypeSymbols.GetOrCreate(model.Compilation).StepAttribute))
        {
            return null;
        }

        var targets = FindTargets(value, receiver);
        return targets.Count != 0
            && targets.All(target =>
                target is { SpecialType: SpecialType.System_Object }
                || target is not null
                    && !SymbolExtensions.HasOpenType(target, TypeParameterKind.Method)
                    && !model.Compilation.ClassifyCommonConversion(step, target).IsImplicit
            )
                ? step
                : null;
    }

    // The types that a call can convert the value to. C# selects no overload while another argument has no type, so
    // each overload counts then.
    private IReadOnlyList<ITypeSymbol?> FindTargets(ExpressionSyntax value, MemberAccessExpressionSyntax? receiver)
    {
        var call = (receiver ?? value.Parent!.Parent!).Parent as InvocationExpressionSyntax;
        var hasOverload = call is null || model.GetSymbolInfo(call, cancellationToken).Symbol is not null;
        if (receiver is null && hasOverload)
        {
            return [model.GetTypeInfo(value, cancellationToken).ConvertedType];
        }
        if (call is null || receiver is not null && call.Expression != receiver)
        {
            return [];
        }

        var overloads = hasOverload
            ? new[] { model.GetSymbolInfo(call, cancellationToken).Symbol }.OfType<IMethodSymbol>()
            : UnboundValues.FindOverloads(model, call.Expression, call.ArgumentList, cancellationToken);
        return
        [
            .. overloads.Select(overload =>
                receiver is null
                    ? UnboundValues.FindParameter(overload, (ArgumentSyntax)value.Parent!)?.Type
                    : overload.ReducedFrom?.Parameters[0].Type
            )
        ];
    }

    // Whether the plan has another type for a variable than C#, which the types of the code that reads it follow.
    private bool ReadsCorrectedValue(ExpressionSyntax expression)
        => _corrected is not null
        && expression
            .DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Any(name =>
                FindDeclaration(name) is { } declaration
                && _slotTypes.TryGetValue(declaration, out var planned)
                && model.GetTypeInfo(name, cancellationToken).Type is { } authored
                && !ValueExpressionInspector.IsUnbound(authored)
                && IsOtherType(planned, authored, name.SpanStart)
            );
}
