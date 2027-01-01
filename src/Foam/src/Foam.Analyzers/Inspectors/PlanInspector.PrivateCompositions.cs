using Foam.Analyzers.Analysis;
using Foam.Analyzers.Analyzers;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class PlanInspector
{
    private CallOperationInfo? ReadPrivateCompositionCall(InvocationExpressionSyntax call)
    {
        if (privateCompositions is null)
        {
            return null;
        }
        var found = privateCompositions.Find(call, context, overloads, out var rejection);
        if (rejection is { } issue)
        {
            return RejectHelper(call, issue);
        }
        if (found is not { } composition)
        {
            return null;
        }

        var operands = OperandInspector.ReadCall(call, _methodStart);
        var args = call.ArgumentList.Arguments;
        var arguments = new CallArgumentInfo[args.Count];
        for (var i = 0; i < args.Count; i++)
        {
            var argument = args[i];
            var value = argument.Expression;
            var variable = _values.FindReference(value);
            arguments[i] = new(
                At(value),
                argument.NameColon?.Name.Identifier.ValueText,
                variable,
                variable is not null || value is LiteralExpressionSyntax ? null : Read(value),
                Value: _values.Read(value))
            {
                Source = Source(value),
                Operand = operands.Arguments[i]
            };
        }
        return new(At(call), call.Expression.ToString(), new(arguments), _calls++)
        {
            PrivateComposition = composition.Identity,
            PrivateConstruction = composition.Construction,
            ConstructedTypes = ReadPrivateResult(composition.Method, composition.Identity),
            PrivateTypeArguments = ReadPrivateTypeArguments(composition.Method),
            ExpressionOperands = operands,
            Source = Source(call)
        };
    }

    private PlanOperationInfo? RejectPrivateProjectionGroup(
        InvocationExpressionSyntax call,
        ExpressionSyntax source,
        ExpressionSyntax argument,
        string? name)
    {
        var group = SymbolExtensions.Unwrap(argument);
        if (name is not ("Map" or "Select")
            || group is not (SimpleNameSyntax or MemberAccessExpressionSyntax)
            || !Model
                .GetMemberGroup(group, CancellationToken)
                .OfType<IMethodSymbol>()
                .Any(method => PrivateMethodDiagnostics.IsPrivateStepMethod(method, Owner, Symbols)))
        {
            return null;
        }

        var projection =
            Model.GetSymbolInfo(call, CancellationToken).Symbol as IMethodSymbol
            ?? overloads.BindInvocation(call, CancellationToken);
        var method =
            Model.GetSymbolInfo(group, CancellationToken).Symbol as IMethodSymbol
            ?? overloads.BindMethod(group, CancellationToken);
        if (projection is null
            || !PlanPositionCheck.IsFrameworkOperation(projection, Symbols)
            || method is null
            || !PrivateMethodDiagnostics.IsPrivateStepMethod(method, method.ContainingType, Symbols)
            || method.ContainingType.GetStepIdentity() != Owner.GetStepIdentity())
        {
            return null;
        }

        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.PrivateMethodUsage, group.GetLocation())
            .Step(Owner.GetStepIdentity().DisplayName)
            .What(string.Format(PlanInspector_PrivateProjectionGroup_What, method.Name, name))
            .Guide(PlanInspector_PrivateProjectionGroup_Guide)
            .Build();
        return new ContinuationOperationInfo(
            PlanOperationKind.Bind,
            At(call),
            new([Read(source), RejectHelper(group, diagnostic)]));
    }

    private CallOperationInfo? RejectPrivateNullOperator(ExpressionSyntax expression)
    {
        string message;
        LocationInfo[] sites;
        if (expression is ConditionalAccessExpressionSyntax access)
        {
            var operand = SymbolExtensions.Unwrap(access.WhenNotNull);
            while (operand is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member })
            {
                operand = SymbolExtensions.Unwrap(member.Expression);
            }
            if (ReadCall(operand) is not { } call)
            {
                return null;
            }
            var name = (call.Expression as MemberBindingExpressionSyntax)?.Name.Identifier.ValueText;
            message = string.Format(PlanInspector_PrivateNullOperator_Conditional, name ?? Source(call.Expression));
            sites = [At(call)];
        }
        else if (expression is BinaryExpressionSyntax binary
            && binary.IsKind(SyntaxKind.CoalesceExpression))
        {
            var left = ReadCall(binary.Left);
            var right = ReadCall(binary.Right);
            if (left is null && right is null)
            {
                return null;
            }
            message = left is null
                ? string.Format(PlanInspector_PrivateNullOperator_CoalesceFallback, DiagnosticSource.Quote(right!))
                : string.Format(PlanInspector_PrivateNullOperator_Coalesce, DiagnosticSource.Quote(left));
            sites =
                left is null ? [At(right!)]
                : right is null ? [At(left)] : [At(left), At(right)];
        }
        else
        {
            return null;
        }

        var step = Owner.GetStepIdentity().DisplayName;
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.UnrecognizedPlanConstruct, expression.GetLocation())
            .Step(step)
            .What(message)
            .PlanRejection(PrivateMethodDiagnostics.NullOperatorRejection, step)
            .Build();
        return RejectHelper(expression, diagnostic with { AdditionalLocations = new(sites) });

        InvocationExpressionSyntax? ReadCall(ExpressionSyntax operand)
            => SymbolExtensions.Unwrap(operand) is InvocationExpressionSyntax call
            && Model.GetSymbolInfo(call, CancellationToken).Symbol is IMethodSymbol method
            && PrivateMethodDiagnostics.IsPrivateStepMethod(method, Owner, Symbols)
                ? call
                : null;
    }

    private CallOperationInfo? RejectResultMethodGroup(
        ExpressionSyntax expression,
        DiagnosticDescriptor descriptor,
        bool projection = false)
    {
        expression = SymbolExtensions.Unwrap(expression);
        if (expression is not (SimpleNameSyntax or MemberAccessExpressionSyntax))
        {
            return null;
        }
        var binding = Model.GetSymbolInfo(expression, CancellationToken);
        if ((binding.Symbol ?? (binding.CandidateSymbols.Length == 1 ? binding.CandidateSymbols[0] : null))
                is not IMethodSymbol method
            || !PrivateResultMethods.IsCandidate(method, Owner, Symbols))
        {
            return null;
        }

        var step = Owner.GetStepIdentity().DisplayName;
        var diagnostic = FoamDiagnosticBuilder
            .Create(descriptor, expression.GetLocation())
            .Step(step)
            .What(string.Format(PlanInspector_PrivateResultMethodGroup_What, method.Name, step))
            .Guide(
                projection
                    ? PlanInspector_PrivateResultMethodGroup_GuideProjection
                    : PlanInspector_PrivateResultMethodGroup_Guide)
            .PlanRejection(PrivateResultMethods.MethodGroupRejection, step)
            .Build();
        return RejectHelper(expression, diagnostic);
    }

    private CallOperationInfo RejectHelper(ExpressionSyntax expression, DiagnosticInfo issue)
        => new(At(expression), null, default, _calls++)
        {
            Source = Source(expression),
            BindingDiagnostic =
                issue.AdditionalLocations.Count == 0
                    ? issue with { AdditionalLocations = new([At(expression)]) }
                    : issue
        };

    private string? ReadPrivateTypeArguments(IMethodSymbol method)
    {
        if (method.Arity == 0)
        {
            return null;
        }

        var names = GeneratedTypeNames.For(Model.Compilation);
        return "<"
            + string.Join(
                ", ",
                method.TypeArguments.Select(
                    (argument, index) =>
                        names.Format(argument.WithNullableAnnotation(method.TypeArgumentNullableAnnotations[index]))))
            + ">";
    }

    private EquatableArray<ConstructedCallInfo> ReadPrivateResult(IMethodSymbol method, StepIdentityInfo identity)
        => identity.Arity != 0
        && context.Substitute(method).ReturnType is INamedTypeSymbol { Arity: 1 } step
        && FlowTypeInspector.Read(Model.Compilation, step.TypeArguments[0], Owner) is { } result
            ? new([new ConstructedCallInfo(identity, default) { Result = result }])
            : default;

    private ContinuationOperationInfo? ReadPrivateCompositionGroup(
        PlanOperationKind kind,
        LocationInfo site,
        ExpressionSyntax expression,
        PlanOperationInfo first,
        ContinuationOperandsInfo operands)
    {
        if (privateCompositions is null)
        {
            return null;
        }
        var found = privateCompositions.Find(expression, context, overloads, out var rejection);
        if (rejection is { } issue)
        {
            return new(kind, site, new([first, RejectHelper(expression, issue)]));
        }
        if (found is not { } composition)
        {
            var rejected = RejectResultMethodGroup(expression, Errors.UnexpectedOperation);
            return rejected is null ? null : new(kind, site, new([first, rejected]));
        }

        var factoryOperands = OperandInspector.ReadCall(expression, _methodStart);
        var input = Declare(expression.GetFirstToken(), "$input", PlanRole.Source, 1);
        var argument = new CallArgumentInfo(At(expression), null, input.Reference, null)
        {
            Operand = factoryOperands.Expression
        };
        var call = new CallOperationInfo(At(expression), expression.ToString(), new([argument]), _calls++)
        {
            ExpressionOperands = factoryOperands,
            PrivateComposition = composition.Identity,
            PrivateConstruction = composition.Construction,
            ConstructedTypes = ReadPrivateResult(composition.Method, composition.Identity),
            PrivateTypeArguments = ReadPrivateTypeArguments(composition.Method),
            IsFactoryMethodGroup = true
        };
        return new(kind, site, new([first, call]), input.Name)
        {
            Syntax = new() { Form = PlanForm.MethodGroup, Locals = new([input]) },
            AuthoredOperands = operands
        };
    }
}
