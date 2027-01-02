using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks where a guarded step first acquires a runnable type, or runs without such a conversion.
/// </summary>
internal static partial class GuardedStepUse
{
    public static void Register(CompilationStartAnalysisContext start, KnownTypeSymbols symbols)
    {
        var runnable = symbols.FindRunnableStepTypes();
        RegisterConversions(start, symbols, runnable);
        start.RegisterOperationAction(
            context => CheckMethodReference(context, symbols, runnable),
            OperationKind.MethodReference);
        start.RegisterOperationAction(context => CheckInvocation(context, symbols), OperationKind.Invocation);
    }

    public static bool ReportResolverReturn(
        SyntaxNodeAnalysisContext context,
        IMethodSymbol resolver,
        INamedTypeSymbol step,
        TypeSyntax returned,
        KnownTypeSymbols symbols)
    {
        if (StepRequirement.Read(step, context.Compilation, symbols, context.CancellationToken) is not { } missing)
        {
            return false;
        }

        var name = step.WithNullableAnnotation(NullableAnnotation.None)
            .ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var member = $"{resolver.ContainingType.Name}.{resolver.Name}";
        var diagnostic = CreateDiagnostic(step, returned.GetLocation(), missing)
            .What(string.Format(GuardedStepUse_ReportResolverReturn_What, member, name, FormatRequirements(missing)));
        if (missing.Exists(static item => item.OnResult))
        {
            var onlyResult = missing.TrueForAll(static item => item.OnResult);
            context.ReportDiagnostic(
                diagnostic
                    .Found(
                        onlyResult
                            ? GuardedStepUse_ReportResolverReturn_FoundResult
                            : GuardedStepUse_ReportResolverReturn_FoundConditionsAndResult)
                    .Guide(
                        missing.Exists(static item => item.IsLocalHandwrittenResult)
                            ? StepRequirement_LocalHandwrittenResultGuide
                            : string.Format(
                                onlyResult
                                    ? GuardedStepUse_ReportResolverReturn_GuideResult
                                    : GuardedStepUse_ReportResolverReturn_GuideConditionsAndResult,
                                name))
                    .BuildDiagnostic());
            return true;
        }

        var conditions = FormatConditions(missing.Where(static item => item.Input is not null));
        var scopes = FormatConditions(missing.Where(static item => item.Input is null));
        var guide = (conditions.Length > 0, scopes.Length > 0) switch
        {
            (true, true) => string.Format(
                GuardedStepUse_ReportResolverReturn_GuideConditionsAndScope,
                conditions,
                scopes,
                name),
            (true, false) => string.Format(GuardedStepUse_ReportResolverReturn_GuideConditions, conditions, name),
            _ => string.Format(GuardedStepUse_ReportResolverReturn_GuideScope, scopes, name)
        };
        context.ReportDiagnostic(
            diagnostic
                .Found(
                    missing.Count == 1
                        ? GuardedStepUse_ReportResolverReturn_Found
                        : GuardedStepUse_ReportResolverReturn_FoundMultipleConditions)
                .Guide(guide)
                .Avoid(
                    string.Format(
                        missing.Count == 1
                            ? GuardedStepUse_ReportResolverReturn_AvoidCondition
                            : GuardedStepUse_ReportResolverReturn_AvoidConditions,
                        name))
                .BuildDiagnostic());
        return true;
    }

    private static void CheckMethodReference(
        OperationAnalysisContext context,
        KnownTypeSymbols symbols,
        ImmutableArray<INamedTypeSymbol> runnable)
    {
        var reference = (IMethodReferenceOperation)context.Operation;
        if (reference.Parent is not IDelegateCreationOperation { Type: INamedTypeSymbol target })
        {
            return;
        }

        if (IsStepRun(reference.Method, reference.Instance, symbols))
        {
            var receiver = reference.Instance!;
            Check(context, receiver.Type, receiver.Syntax, receiver, symbols, direct: true);
        }
        else if (reference.Method.ReturnType is INamedTypeSymbol step
            && (
                IsRunnable(target.DelegateInvokeMethod?.ReturnType, runnable)
                || CompositionFactoryCheck.IsFactory(reference.Method, context.Compilation, symbols)))
        {
            Check(context, step, reference.Syntax, value: null, symbols, direct: false);
        }
    }

    private static void CheckInvocation(OperationAnalysisContext context, KnownTypeSymbols symbols)
    {
        var call = (IInvocationOperation)context.Operation;
        var method = call.TargetMethod;
        if (method.Name is not ("RunAsync" or "ExecuteAsync" or "CallAsync"))
        {
            return;
        }

        IOperation? value = null;
        if (method is { Name: "CallAsync", Arity: 2, Parameters.Length: 3 }
            && method.ContainingType.IsDefinition(symbols.StepContext))
        {
            value = CallArgument(call, ordinal: 0);
        }
        else if (method.ContainingType.IsDefinition(symbols.StepRuntime)
            && method is { Arity: 2, Parameters.Length: 3 }
            && method.Parameters[0].Type.IsDefinition(symbols.Plan))
        {
            value = CallArgument(call, ordinal: 1);
        }
        else if (IsStepRun(method, call.Instance, symbols))
        {
            value = call.Instance;
            if (value is IConditionalAccessInstanceOperation placeholder)
            {
                value = ConditionalReceiver(placeholder);
            }
        }
        if (value is not null)
        {
            CheckRunnableValue(context, value, symbols, direct: true);
        }
    }

    private static IOperation? CallArgument(IInvocationOperation call, int ordinal)
    {
        foreach (var argument in call.Arguments)
        {
            if (argument.Parameter?.Ordinal == ordinal)
            {
                return argument.Value;
            }
        }
        return null;
    }

    private static bool IsStepRun(IMethodSymbol method, IOperation? instance, KnownTypeSymbols symbols)
    {
        if (method.Name != "RunAsync" || instance?.Type is not INamedTypeSymbol receiver)
        {
            return false;
        }

        foreach (var contract in symbols.Step)
        {
            if (method.ImplementsInterfaceMethod(receiver, contract))
            {
                return true;
            }
        }
        return false;
    }

    private static IOperation? ConditionalReceiver(IConditionalAccessInstanceOperation instance)
    {
        for (IOperation arm = instance; arm.Parent is { } parent; arm = parent)
        {
            // A nested access can contain this placeholder in its receiver, not its guarded arm.
            if (parent is IConditionalAccessOperation access && access.WhenNotNull == arm)
            {
                return access.Operation;
            }
        }
        return null;
    }

    private static ITypeSymbol? UnwrapNullable(ITypeSymbol? type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;

    private static void Check(
        OperationAnalysisContext context,
        ITypeSymbol? type,
        SyntaxNode site,
        IOperation? value,
        KnownTypeSymbols symbols,
        bool direct)
    {
        if (UnwrapNullable(type) is not INamedTypeSymbol step
            || !StepRequirement.HasContract(step, context.Compilation, symbols)
            || IsCompositionExecute(
                context.Operation.SemanticModel ?? context.Compilation.GetSemanticModel(site.SyntaxTree),
                site,
                symbols,
                context.CancellationToken)
            || context.IsGeneratedCode
                && GeneratedTree.IsFromFoam(site.SyntaxTree, "Foam.PlanNodes.", context.CancellationToken)
            || context.IsGeneratedCode
                && IsInStepType(context.ContainingSymbol, step)
                && GeneratedTree.IsFromFoam(site.SyntaxTree, "Foam.", context.CancellationToken))
        {
            return;
        }

        if (StepRequirement.Read(step, context.Compilation, symbols, context.CancellationToken) is not { } missing
            || !direct && IsOperandOfRejectedPrivateMethod(context, site, symbols))
        {
            return;
        }

        var hasAssumption = false;
        if (value is not null)
        {
            if (IsReplacementUse(context, value, symbols, direct))
            {
                return;
            }
            if (!IsInCompositionType(context.ContainingSymbol, symbols))
            {
                hasAssumption = RemoveAssumed(value, missing, symbols, context.CancellationToken);
                if (missing.Count == 0)
                {
                    return;
                }
            }
        }

        Report(context, step, site, missing, hasAssumption);
    }

    private static bool IsCompositionExecute(
        SemanticModel model,
        SyntaxNode site,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => site.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { Parent: RecordDeclarationSyntax } declaration
        && model.GetDeclaredSymbol(declaration, cancellationToken) is IMethodSymbol method
        && method.ContainingType.HasAttribute(symbols.StepAttribute)
        && (
            method.Name == "Execute" && method.ReturnType.IsDefinition(symbols.Step)
            || StepExecution.IsPrivateComposition(method, symbols, cancellationToken, includeRejected: true));

    private static bool IsOperandOfRejectedPrivateMethod(
        OperationAnalysisContext context,
        SyntaxNode site,
        KnownTypeSymbols symbols)
    {
        var token = context.CancellationToken;
        var model = context.Operation.SemanticModel ?? context.Compilation.GetSemanticModel(site.SyntaxTree);
        if (site.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { Parent: RecordDeclarationSyntax } declaration
            || model.GetDeclaredSymbol(declaration, token) is not IMethodSymbol method
            || !PrivateMethodDiagnostics.IsPrivateStepMethod(method, method.ContainingType, symbols)
            || !method.ContainingType.HasAttribute(symbols.StepAttribute)
            || !new PlanPositionCheck(model, declaration, symbols, token).Contains(site))
        {
            return false;
        }
        var owner = method.ContainingType;
        var invalidRecord = owner
            .GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass.IsDefinition(symbols.StepAttribute)
                && attribute.ApplicationSyntaxReference?.GetSyntax(token).Parent?.Parent
                    is RecordDeclarationSyntax record
                && !DeclarationInspector.HasSupportedRecordShape(owner, record)
            );
        var rejected = PrivateMethodDiagnostics.Declaration(method, owner, symbols);
        var hasMarker = rejected is { } issue && HasRejectionMarker(owner, issue, token);
        var rejectsOverloads = hasMarker && PrivateMethodDiagnostics.HasOverloads(method);
        return (invalidRecord || hasMarker)
            && HasOnlyPlanCalls(context.Compilation, method, symbols, rejectsOverloads, token);
    }

    private static bool HasRejectionMarker(INamedTypeSymbol owner, DiagnosticInfo issue, CancellationToken token)
    {
        var marker = RejectedPlanFileBuilder.PrivateDeclarationMarker(issue.Location.Path, issue.Location.Span.Start);
        return owner.DeclaringSyntaxReferences.Any(reference =>
            GeneratedTree.IsFromFoam(reference.SyntaxTree, "Foam.RejectedPlan.", token)
            && reference.SyntaxTree.GetText(token).Lines.Any(line => line.ToString() == marker)
        );
    }

    private static bool HasOnlyPlanCalls(
        Compilation compilation,
        IMethodSymbol method,
        KnownTypeSymbols symbols,
        bool allowUnused,
        CancellationToken token)
    {
        var owner = method.ContainingType;
        var names = owner
            .DeclaringSyntaxReferences.Where(part => !GeneratedTree.IsFromFoam(part.SyntaxTree, "Foam.", token))
            .SelectMany(part => part.GetSyntax(token).DescendantNodes().OfType<SimpleNameSyntax>())
            .ToLookup(static name => name.Identifier.ValueText, StringComparer.Ordinal);
        var pending = new Stack<IMethodSymbol>();
        var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var found = false;
        pending.Push(method);
        while (pending.Count != 0)
        {
            var current = pending.Pop();
            var definition = current.PartialDefinitionPart ?? current.OriginalDefinition;
            if (!visited.Add(definition))
            {
                continue;
            }

            foreach (var name in names[current.Name])
            {
                token.ThrowIfCancellationRequested();
                var model = compilation.GetSemanticModel(name.SyntaxTree);
                var target = name.Parent switch
                {
                    MemberAccessExpressionSyntax member when member.Name == name => (ExpressionSyntax)member,
                    MemberBindingExpressionSyntax member when member.Name == name => member,
                    _ => name
                };
                var use = target.Parent is InvocationExpressionSyntax call && call.Expression == target ? call : target;
                if (target.FirstAncestorOrSelf<ArgumentSyntax>()?.Parent?.Parent is InvocationExpressionSyntax nameOf
                    && nameOf.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" }
                    && OperationBinding.Read(model, nameOf, token) is INameOfOperation)
                {
                    continue;
                }
                var selected = model.GetSymbolInfo(use, token).Symbol;
                if (selected is null)
                {
                    return false;
                }
                if (selected is not IMethodSymbol picked
                    || !SymbolEqualityComparer.Default.Equals(
                        picked.PartialDefinitionPart ?? picked.OriginalDefinition,
                        definition))
                {
                    continue;
                }
                // A separate ordinary call or an unrecognised use could still run the step without a plan.
                if (use.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } caller
                    || model.GetDeclaredSymbol(caller, token) is not IMethodSymbol parent
                    || !SymbolEqualityComparer.Default.Equals(parent.ContainingType, owner)
                    || !parent.ReturnType.IsDefinition(symbols.Step)
                    || PrivateMethodDiagnostics.HasOtherReceiver(use, picked)
                    || !new PlanPositionCheck(model, caller, symbols, token).Contains(use))
                {
                    return false;
                }
                if (parent.Name == "Execute")
                {
                    found = true;
                }
                else if (PrivateMethodDiagnostics.IsPrivateStepMethod(parent, owner, symbols))
                {
                    pending.Push(parent);
                }
                else
                {
                    return false;
                }
            }
        }
        return found || allowUnused;
    }

    private static bool IsInStepType(ISymbol symbol, INamedTypeSymbol step)
    {
        for (var owner = symbol.ContainingType; owner is not null; owner = owner.ContainingType)
        {
            if (SymbolEqualityComparer.Default.Equals(owner.OriginalDefinition, step.OriginalDefinition))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsInCompositionType(ISymbol symbol, KnownTypeSymbols symbols)
    {
        for (var owner = symbol.ContainingType; owner is not null; owner = owner.ContainingType)
        {
            if (!owner.HasAttribute(symbols.StepAttribute))
            {
                continue;
            }
            foreach (var member in owner.GetMembers("Execute"))
            {
                if (member is IMethodSymbol method
                    && method.ReturnType.IsDefinition(symbols.Step))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool IsReplacementUse(
        OperationAnalysisContext context,
        IOperation value,
        KnownTypeSymbols symbols,
        bool direct)
    {
        if (value
                is not IParameterReferenceOperation
                {
                    Parameter:
                    { Ordinal: 0, ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.AnonymousFunction } fn }
                } reference
            || fn.Parameters.Length != 2)
        {
            return false;
        }

        if (direct)
        {
            if (context.Operation
                    is not IInvocationOperation { TargetMethod.Name: "RunAsync", Arguments.Length: 1 } call
                || call.Arguments[0].Value is not IParameterReferenceOperation argument
                || !SymbolEqualityComparer.Default.Equals(argument.Parameter, fn.Parameters[1]))
            {
                return false;
            }
        }
        else if (context.Operation.Parent
                is not IArgumentOperation
                {
                    Parent: IInvocationOperation
                    {
                        TargetMethod.Name: "InvokeAsync",
                        Instance: IParameterReferenceOperation receiver
                    } call
                }
            || !call.TargetMethod.ContainingType.IsDefinition(symbols.StepContext)
            || !SymbolEqualityComparer.Default.Equals(receiver.Parameter, fn.Parameters[1]))
        {
            return false;
        }

        for (var parent = reference.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is IAnonymousFunctionOperation lambda
                && SymbolEqualityComparer.Default.Equals(lambda.Symbol, fn))
            {
                var argument = (lambda.Parent as IDelegateCreationOperation)?.Parent as IArgumentOperation;
                var replace = (argument?.Parent as IInvocationOperation)?.TargetMethod;
                return replace is { Name: "Replace", IsStatic: true, Parameters.Length: 1 }
                    && SymbolEqualityComparer.Default.Equals(replace.ContainingType, reference.Type)
                    && IsReplacementMethod(replace, symbols)
                    && !IsWritten(reference, reference.Parameter, lambda.Syntax, context.CancellationToken)
                    && !IsWritten(reference, fn.Parameters[1], lambda.Syntax, context.CancellationToken);
            }
        }
        return false;
    }

    private static bool IsReplacementMethod(IMethodSymbol method, KnownTypeSymbols symbols)
    {
        var owner = method.ContainingType;
        if (!method.ReturnType.IsDefinition(symbols.StepReplacement)
            || owner
                .GetAttributes()
                .FirstOrDefault(attribute => attribute.AttributeClass.IsDefinition(symbols.StepContractAttribute))
                is not { } contract)
        {
            return false;
        }

        if (method.DeclaringSyntaxReferences.FirstOrDefault() is { } declaration)
        {
            return declaration.SyntaxTree == contract.ApplicationSyntaxReference?.SyntaxTree;
        }

        // A referenced step has no source tree. Its generated overload has the exact delegate signature.
        var comparer = SymbolEqualityComparer.Default;
        if (method.Parameters[0].Type is not INamedTypeSymbol { TypeArguments.Length: 3 } callback
            || !comparer.Equals(callback.OriginalDefinition, symbols.ReplacementCallback)
            || !comparer.Equals(callback.TypeArguments[0], owner)
            || !callback.TypeArguments[1].IsDefinition(symbols.StepContext)
            || callback.TypeArguments[2] is not INamedTypeSymbol { TypeArguments.Length: 1 } task
            || !comparer.Equals(
                task.OriginalDefinition,
                symbols.ValueTask?.ContainingAssembly.GetTypeByMetadataName(WellKnownTypes.ValueTask + "`1")))
        {
            return false;
        }

        if (owner.AllInterfaces.FirstOrDefault(type => type.IsDefinition(symbols.Step)) is not { } step)
        {
            return false;
        }

        var typedStep = step.ContainingAssembly.GetTypeByMetadataName(WellKnownTypes.TypedStep);
        var typed = owner.AllInterfaces.FirstOrDefault(type => comparer.Equals(type.OriginalDefinition, typedStep));
        return typed is not null
            ? comparer.Equals(typed.TypeArguments[1], task.TypeArguments[0])
            : task.TypeArguments[0] is INamedTypeSymbol result
                && result.IsDefinition(symbols.Result)
                && comparer.Equals(result.TypeArguments[0], step.TypeArguments[0]);
    }

    private static bool RemoveAssumed(
        IOperation value,
        List<StepRequirement> missing,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        var hasAssumption = false;
        while (true)
        {
            if (value is IInvocationOperation call
                && CompositionOperations.IsAssumption(call.TargetMethod, symbols, cancellationToken))
            {
                hasAssumption = true;
                var named = call.TargetMethod.TypeArguments[0];
                missing.RemoveAll(requirement => SymbolEqualityComparer.Default.Equals(requirement.Condition, named));
                if (missing.Count == 0)
                {
                    break;
                }

                if ((call.Instance ?? call.Arguments.FirstOrDefault()?.Value) is not { } receiver)
                {
                    break;
                }
                value = receiver;
            }
            else if (value is IConditionalAccessOperation access)
            {
                // The null path produces no step. Only the non-null path can be run.
                value = access.WhenNotNull;
            }
            else if (value is IConditionalAccessInstanceOperation instance
                && ConditionalReceiver(instance) is { } guarded)
            {
                value = guarded;
            }
            else if (value is IConversionOperation { Conversion.IsNullable: true } conversion
                && SymbolEqualityComparer.Default.Equals(
                    UnwrapNullable(value.Type),
                    UnwrapNullable(conversion.Operand.Type)))
            {
                value = conversion.Operand;
            }
            else if (value is IPropertyReferenceOperation { Property.Name: "Value", Instance: { } nullable } property
                && property.Property.ContainingType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                value = nullable;
            }
            else if (value is ICoalesceOperation coalesce
                && coalesce.WhenNull is IThrowOperation or IConversionOperation { Operand: IThrowOperation }
                && SymbolEqualityComparer.Default.Equals(UnwrapNullable(coalesce.Value.Type), coalesce.Type))
            {
                value = coalesce.Value;
            }
            else if (value is ILocalReferenceOperation local
                && ReadLocalInitializer(local, cancellationToken) is { } initializer)
            {
                value = initializer;
            }
            else
            {
                break;
            }
        }
        return hasAssumption;
    }

    private static IOperation? ReadLocalInitializer(
        ILocalReferenceOperation reference,
        CancellationToken cancellationToken)
    {
        if (reference.Local.RefKind != RefKind.None
            || reference.Local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
                is not VariableDeclaratorSyntax { Initializer: { } initializer } declaration
            || initializer.Span.End > reference.Syntax.SpanStart)
        {
            return null;
        }

        var scope = declaration
            .Ancestors()
            .First(static node =>
                node
                    is AnonymousFunctionExpressionSyntax
                        or LocalFunctionStatementSyntax
                        or BaseMethodDeclarationSyntax
                        or AccessorDeclarationSyntax
                        or CompilationUnitSyntax
            );
        return IsWritten(reference, reference.Local, scope, cancellationToken)
            ? null
            : (
                OperationBinding.Read(reference.SemanticModel!, initializer, cancellationToken)
                as IVariableInitializerOperation)?.Value;
    }

    private static bool IsWritten(
        IOperation reference,
        ISymbol symbol,
        SyntaxNode scope,
        CancellationToken cancellationToken)
    {
        var model = reference.SemanticModel!;
        foreach (var node in scope.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is not IdentifierNameSyntax name
                || name.Identifier.ValueText != symbol.Name)
            {
                continue;
            }

            var place = VariableUse.Unwrap(name);
            var writable =
                VariableUse.FindAssignment(place) is not null || place.Parent.IsKind(SyntaxKind.AddressOfExpression);
            if ((writable || place.Parent is ArgumentSyntax or MemberAccessExpressionSyntax)
                && SymbolEqualityComparer.Default.Equals(symbol, model.GetSymbolInfo(name, cancellationToken).Symbol)
                && (
                    writable
                    || place.Parent is MemberAccessExpressionSyntax member
                        && member.Expression == place
                        && model.GetSymbolInfo(member, cancellationToken).Symbol
                            is IMethodSymbol { ReducedFrom: { } extension }
                        && extension.Parameters[0].RefKind == RefKind.Ref
                    || ReferenceFlow.Writes(place, model, isWrite: null, cancellationToken) != false))
            {
                return true;
            }
        }
        return false;
    }

    private static void Report(
        OperationAnalysisContext context,
        INamedTypeSymbol step,
        SyntaxNode site,
        List<StepRequirement> missing,
        bool hasAssumption)
    {
        var name = step.Name;
        var diagnostic = CreateDiagnostic(step, site.GetLocation(), missing);
        var conditions = FormatConditions(missing);
        var call = DiagnosticSource.Quote(site);
        var hasResult = missing.Exists(static item => item.OnResult);
        var onlyResult = hasResult && missing.TrueForAll(static item => item.OnResult);
        if (hasAssumption)
        {
            var assumptions = string.Join(
                ", ",
                missing
                    .Where(static item =>
                        item.Condition.FindPart(static part => part.TypeKind == TypeKind.Error) is null
                    )
                    .Select(static item =>
                        $"'.Assume<{item.Condition.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}>()'"
                    )
                    .Distinct());
            if (hasResult)
            {
                diagnostic.What(
                    onlyResult
                        ? string.Format(GuardedStepUse_Report_WhatResultAssumption, call, conditions, name)
                        : string.Format(
                            GuardedStepUse_Report_WhatMixedAssumption,
                            call,
                            name,
                            FormatRequirements(missing)));
            }
            else
            {
                var inputs = missing.Select(static item => item.Input).OfType<string>().Distinct().ToArray();
                var scoped = missing.Exists(static item => item.IsScope);
                var template = (inputs.Length, scoped) switch
                {
                    (0, _) => GuardedStepUse_Report_WhatAssumption,
                    (1, false) => GuardedStepUse_Report_WhatInputAssumption,
                    (1, true) => GuardedStepUse_Report_WhatInputAndScopeAssumption,
                    (_, false) => GuardedStepUse_Report_WhatInputsAssumption,
                    _ => GuardedStepUse_Report_WhatInputsAndScopeAssumption
                };
                var input =
                    inputs.Length == 1 ? inputs[0] : string.Join(", ", inputs.Select(static item => $"'{item}'"));
                diagnostic.What(string.Format(template, call, conditions, name, input));
            }
            if (assumptions.Length > 0)
            {
                diagnostic.Guide(string.Format(GuardedStepUse_Report_Guide, name, assumptions));
            }
        }
        else if (missing.Exists(static item => item.IsLocalHandwrittenResult))
        {
            diagnostic
                .What(string.Format(GuardedStepUse_Report_WhatConditions, call, FormatRequirements(missing)))
                .Guide(StepRequirement_LocalHandwrittenResultGuide);
        }
        else
        {
            if (missing.TrueForAll(static item => item.IsScope))
            {
                diagnostic
                    .What(string.Format(GuardedStepUse_Report_What, call, conditions))
                    .Guide(string.Format(GuardedStepUse_Report_GuideScopeConditions, name));
            }
            else
            {
                var guide =
                    onlyResult ? GuardedStepUse_Report_GuideResult
                    : hasResult ? GuardedStepUse_Report_GuideConditionsAndResult
                    : GuardedStepUse_Report_GuideInputConditions;
                diagnostic
                    .What(string.Format(GuardedStepUse_Report_WhatConditions, call, FormatRequirements(missing)))
                    .Guide(string.Format(guide, name, conditions));
            }
            diagnostic.Found(GuardedStepUse_Report_Found);
            if (!hasResult)
            {
                diagnostic.Avoid(string.Format(GuardedStepUse_Report_Avoid, name));
            }
        }
        context.ReportDiagnostic(diagnostic.BuildDiagnostic());
    }

    private static FoamDiagnosticBuilder CreateDiagnostic(
        INamedTypeSymbol step,
        Location location,
        List<StepRequirement> missing)
    {
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.GuardedStepOutsideComposition, location)
            .Step(step.ToDisplayString());
        if (missing.Count == 1)
        {
            diagnostic.Input(missing[0].Input ?? "").Fact(missing[0].Condition.ToDisplayString());
        }
        return diagnostic;
    }

    private static string FormatConditions(IEnumerable<StepRequirement> requirements)
        => string.Join(", ", requirements.Select(static item => $"'{item.Condition}'").Distinct());

    internal static string FormatRequirements(List<StepRequirement> requirements)
        => string.Join(
            ", ",
            requirements
                .GroupBy(static item => (item.Input, item.OnResult))
                .Select(static group =>
                {
                    var facts = FormatConditions(group);
                    return group.Key switch
                    {
                        ({ } input, _) => string.Format(
                            GuardedStepUse_FormatRequirements_RequirementInput,
                            facts,
                            input),
                        (_, true) => string.Format(GuardedStepUse_FormatRequirements_RequirementResult, facts),
                        _ => string.Format(GuardedStepUse_FormatRequirements_RequirementScope, facts)
                    };
                }));
}
