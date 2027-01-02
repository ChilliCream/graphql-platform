using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class PlanInspector
{
    private PlanOperationInfo ReadForEach(
        InvocationExpressionSyntax call,
        LocationInfo site,
        SeparatedSyntaxList<ArgumentSyntax> args,
        bool isParallel)
    {
        var callback = SymbolExtensions.ArgumentFor(args, 1, "body");
        if (ReadLambda(callback) is not { } body)
        {
            return (PlanOperationInfo?)RejectResultMethodGroup(callback, Errors.UnrecognizedPlanConstruct)
                ?? Unsupported(call);
        }

        var source = SymbolExtensions.ArgumentFor(args, 0, "source");
        var explicitItem = FindTypeArgument(call.Expression, 0) ?? body.Input.Type;
        var item = explicitItem is not null
            ? context.ReadType(explicitItem)
            : ForEachTypes.ElementType(Model.Compilation, context.ReadType(source));
        // Without a type, the linked plan reads the item again or reports the source.
        if (explicitItem is null
            && item is not null
            && (
                ValueExpressionInspector.IsUnbound(item)
                || !PlanNodeSemanticInspector.CanNameHere(Model, item, source.SpanStart)))
        {
            item = null;
        }

        var output = FindTypeArgument(call.Expression, 1);
        var arity = FindFactoryArity(call.Expression);
        var binding = body.Input.Identifier.ValueText;
        var itemType = FormatType(item);
        // The plan writes the loop with the type that C# gives it now. A check needs the type of the items that run.
        var isUncertain = explicitItem is null && (itemType is null || IsUncertain(source));
        TextSpan? linkedSource = null;
        if (isUncertain && ForEachSourceBinding.ReadsSlot(Model, source, CancellationToken))
        {
            linkedSource = new(source.SpanStart - _methodStart, source.Span.Length);
            _hasUnresolvedForEach = true;
        }

        return new ForEachOperationInfo(
            site,
            new([Read(body.Body)]),
            binding,
            itemType,
            isUncertain ? null : FlowTypeInspector.Read(Model.Compilation, item, Owner),
            output is null ? null : FormatType(context.ReadType(output)),
            Source(source),
            OperandInspector.ReadExpression(source, _methodStart))
        {
            LimitOperand = ForEachTypes.FindLimit(call) is { } limit
                ? OperandInspector.ReadExpression(limit, _methodStart)
                : null,
            LinkedSource = linkedSource,
            SourceBinding = _values.FindReference(source),
            HasDeclaredItemType = !isUncertain,
            IsParallel = isParallel,
            Syntax = new()
            {
                Form = arity switch
                {
                    1 => PlanForm.ForEachUnit,
                    2 => PlanForm.ForEachArray,
                    _ => null
                },
                Locals = new([Declare(body.Input.Identifier, binding, PlanRole.Body, 0)])
            }
        };
    }

    private UnknownOperationInfo? ReadLinkedCollectionForEach(
        ExpressionSyntax source,
        PlanOperationInfo first,
        (ParameterSyntax Input, ExpressionSyntax Body) lambda)
    {
        if (SymbolExtensions.Unwrap(lambda.Body)
                is not InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ForEach" } member,
                    ArgumentList.Arguments.Count: 1
                } call
            || Model.GetSymbolInfo(call, CancellationToken).Symbol is not null
            || !ForEachSourceBinding.ReadsSlot(Model, member.Expression, CancellationToken))
        {
            return null;
        }

        _extensions ??= new(context, _factories, usingResolver, IsStableInferenceSource);
        if (_extensions.ReadStepValue(source, first) is not { } value
            || ForEachSourceBinding.Bind(
                Model,
                member.Expression,
                name =>
                    VariableReferences.Find(Model, name, CancellationToken)?.Declaration
                    == lambda.Input.Identifier.SpanStart
                        ? GeneratedTypeNames.For(Model.Compilation).Format(value)
                        : null,
                CancellationToken)
                is not { TypeKind: not TypeKind.Error } receiver)
        {
            return null;
        }

        var probe = call.WithExpression(
            member.WithExpression(
                SyntaxFactory.ParseExpression(
                    $"(default({GeneratedTypeNames.For(Model.Compilation).Format(receiver)})!)")));
        var binding = Model.GetSpeculativeSymbolInfo(call.SpanStart, probe, SpeculativeBindingOption.BindAsExpression);
        return ReadCollectionMethod(binding) is { } method ? ReadCollectionForEach(call, method) : null;
    }

    private UnknownOperationInfo? ReadCollectionForEach(InvocationExpressionSyntax call, IMethodSymbol? rebound = null)
    {
        if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ForEach" } member
            || call.ArgumentList.Arguments.Count != 1
            || ReadLambda(call.ArgumentList.Arguments[0].Expression) is not { } lambda
            || (rebound ?? ReadCollectionMethod(Model.GetSymbolInfo(call, CancellationToken)))
                is not IMethodSymbol
                {
                    IsStatic: false,
                    MethodKind: MethodKind.Ordinary,
                    ReturnsVoid: true,
                    Parameters.Length: 1
                } method
            || Model.Compilation.GetTypeByMetadataName("System.Action`1") is not { } action
            || !SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type.OriginalDefinition, action)
            || ForEachTypes.ElementType(Model.Compilation, method.ContainingType) is null
            || !CreatesStep(lambda.Body))
        {
            return null;
        }

        var argument = call.ArgumentList.Arguments[0].Expression;
        return Unsupported(
            call,
            Errors.CollectionForEach.Id,
            Source(call),
            method.ToDisplayString(),
            Source(member.Expression),
            $"global::Foam.Flow.ForEach({member.Expression}, {argument})");
    }

    // Before factory emission, Roslyn can identify the only overload but cannot bind its lambda body.
    private static IMethodSymbol? ReadCollectionMethod(SymbolInfo binding)
        => binding.Symbol as IMethodSymbol
        ?? (
            binding is { CandidateReason: CandidateReason.OverloadResolutionFailure, CandidateSymbols.Length: 1 }
                ? binding.CandidateSymbols[0] as IMethodSymbol
                : null);

    private bool CreatesStep(ExpressionSyntax body)
    {
        body = ValueExpressionInspector.UnwrapRead(body);
        var type = Model.GetTypeInfo(body, CancellationToken).Type;
        if (type is { TypeKind: not TypeKind.Error }
            && (
                type.IsDefinition(Symbols.Step)
                || type.AllInterfaces.Any(step => step.IsDefinition(Symbols.Step))
                || type.HasAttribute(Symbols.StepAttribute)))
        {
            return true;
        }

        if (body is ConditionalExpressionSyntax conditional)
        {
            return CreatesStep(conditional.WhenTrue) || CreatesStep(conditional.WhenFalse);
        }
        if (body is SwitchExpressionSyntax match)
        {
            return match.Arms.Any(arm => CreatesStep(arm.Expression));
        }

        // An unbound call can get a recovery type from an unrelated extension before the factory is generated.
        if (body is not InvocationExpressionSyntax factory
            || Model.GetSymbolInfo(factory, CancellationToken).Symbol is not null)
        {
            return false;
        }

        var qualified = _factories.HasFactoryQualifier(factory, out var receiver);
        return (
                qualified
                && receiver is not null
                && factory.Expression is MemberAccessExpressionSyntax member
                && HasVisibleSourceFactory(member.Name, receiver))
            || (!qualified && factory.Expression is SimpleNameSyntax simple && HasVisibleSourceFactory(simple, null));
    }

    private string? FormatType(ITypeSymbol? type)
        => type is { TypeKind: not (TypeKind.Error or TypeKind.Dynamic) }
            ? GeneratedTypeNames.For(Model.Compilation).Format(type)
            : null;
}
