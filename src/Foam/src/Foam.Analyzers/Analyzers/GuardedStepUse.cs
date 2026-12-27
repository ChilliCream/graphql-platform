using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks where a guarded step first acquires a runnable type, or runs without such a conversion.
/// </summary>
internal static partial class GuardedStepUse
{
    public static void Register(CompilationStartAnalysisContext start, KnownTypeSymbols symbols)
    {
        RegisterConversions(start, symbols);
        start.RegisterOperationAction(context => CheckMethodReference(context, symbols), OperationKind.MethodReference);
        start.RegisterOperationAction(context => CheckInvocation(context, symbols), OperationKind.Invocation);
    }

    public static bool ReportResolverReturn(
        SyntaxNodeAnalysisContext context,
        IMethodSymbol resolver,
        INamedTypeSymbol step,
        TypeSyntax returned,
        KnownTypeSymbols symbols)
    {
        if (ReadRequirements(step, symbols, context.CancellationToken) is not { } missing)
        {
            return false;
        }

        var name = step.WithNullableAnnotation(NullableAnnotation.None)
            .ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var member = $"{resolver.ContainingType.Name}.{resolver.Name}";
        var conditions = FormatConditions(missing.Where(static item => item.Input is not null));
        var scopes = FormatConditions(missing.Where(static item => item.Input is null));
        var remedy = (conditions.Length > 0, scopes.Length > 0) switch
        {
            (true, true) => $"establishes {conditions} and provides the scope {scopes} before calling '{name}'.",
            (true, false) => $"establishes {conditions} first and then calls '{name}'.",
            _ => $"provides the scope {scopes} first and then calls '{name}'."
        };
        context.ReportDiagnostic(
            CreateDiagnostic(step, returned.GetLocation(), missing)
                .What($"'{member}' returns '{name}', which requires {FormatRequirements(missing)}.")
                .Found(
                    missing.Count == 1
                        ? "Hot Chocolate runs the step without proving it."
                        : "Hot Chocolate runs the step without proving its conditions.")
                .Guide($"Return a [Step] whose Execute {remedy}")
                .Avoid($"Do not remove the {(missing.Count == 1 ? "condition" : "conditions")} from '{name}'.")
                .BuildDiagnostic());
        return true;
    }

    private static void CheckMethodReference(OperationAnalysisContext context, KnownTypeSymbols symbols)
    {
        var reference = (IMethodReferenceOperation)context.Operation;
        if (reference.Parent is not IDelegateCreationOperation)
        {
            return;
        }

        if (IsStepRun(reference.Method, reference.Instance, symbols))
        {
            var receiver = reference.Instance!;
            Check(context, receiver.Type, receiver.Syntax, receiver, symbols, direct: true);
        }
        else if (reference.Method.ReturnType is INamedTypeSymbol step
            && CompositionFactoryCheck.IsFactory(reference.Method, context.Compilation, symbols))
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
            Check(context, value.Type, value.Syntax, value, symbols, direct: true);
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
        if (method.Name != "RunAsync"
            || instance?.Type is not INamedTypeSymbol receiver
            || !receiver.HasAttribute(symbols.StepAttribute))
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
            || !step.HasAttribute(symbols.StepAttribute)
            || IsCompositionExecute(context, site, symbols)
            || context.IsGeneratedCode
                && GeneratedTree.IsFromFoam(site.SyntaxTree, "Foam.PlanNodes.", context.CancellationToken)
            || context.IsGeneratedCode
                && IsInStepType(context.ContainingSymbol, step)
                && GeneratedTree.IsFromFoam(site.SyntaxTree, "Foam.", context.CancellationToken))
        {
            return;
        }

        if (ReadRequirements(step, symbols, context.CancellationToken) is not { } missing)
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
                hasAssumption = RemoveAssumed(context, value, missing, symbols);
                if (missing.Count == 0)
                {
                    return;
                }
            }
        }

        Report(context, step, site, missing, hasAssumption);
    }

    private static bool IsCompositionExecute(
        OperationAnalysisContext context,
        SyntaxNode site,
        KnownTypeSymbols symbols)
        => site.FirstAncestorOrSelf<MethodDeclarationSyntax>()
            is { Identifier.ValueText: "Execute", Parent: RecordDeclarationSyntax } declaration
        && (context.Operation.SemanticModel ?? context.Compilation.GetSemanticModel(site.SyntaxTree)).GetDeclaredSymbol(
            declaration,
            context.CancellationToken)
            is IMethodSymbol method
        && method.ContainingType.HasAttribute(symbols.StepAttribute)
        && method.ReturnType.IsDefinition(symbols.Step);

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
                    && !IsWritten(context, reference, reference.Parameter, lambda.Syntax)
                    && !IsWritten(context, reference, fn.Parameters[1], lambda.Syntax);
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
        OperationAnalysisContext context,
        IOperation value,
        List<Requirement> missing,
        KnownTypeSymbols symbols)
    {
        var hasAssumption = false;
        while (true)
        {
            if (value is IInvocationOperation call
                && CompositionOperations.IsAssumption(call.TargetMethod, symbols, context.CancellationToken))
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
                && ReadLocalInitializer(context, local) is { } initializer)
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
        OperationAnalysisContext context,
        ILocalReferenceOperation reference)
    {
        if (reference.Local.RefKind != RefKind.None
            || reference.Local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(context.CancellationToken)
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
        return IsWritten(context, reference, reference.Local, scope)
            ? null
            : (
                reference.SemanticModel!.GetOperation(initializer, context.CancellationToken)
                as IVariableInitializerOperation)?.Value;
    }

    private static bool IsWritten(
        OperationAnalysisContext context,
        IOperation reference,
        ISymbol symbol,
        SyntaxNode scope)
    {
        var model = reference.SemanticModel!;
        foreach (var node in scope.DescendantNodes())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (node is not IdentifierNameSyntax name
                || name.Identifier.ValueText != symbol.Name)
            {
                continue;
            }

            var place = VariableUse.Unwrap(name);
            var writable =
                VariableUse.FindAssignment(place) is not null || place.Parent.IsKind(SyntaxKind.AddressOfExpression);
            if ((writable || place.Parent is ArgumentSyntax or MemberAccessExpressionSyntax)
                && SymbolEqualityComparer.Default.Equals(
                    symbol,
                    model.GetSymbolInfo(name, context.CancellationToken).Symbol)
                && (
                    writable
                    || place.Parent is MemberAccessExpressionSyntax member
                        && member.Expression == place
                        && model.GetSymbolInfo(member, context.CancellationToken).Symbol
                            is IMethodSymbol { ReducedFrom: { } extension }
                        && extension.Parameters[0].RefKind == RefKind.Ref
                    || ReferenceFlow.Writes(place, model, isWrite: null, context.CancellationToken) != false))
            {
                return true;
            }
        }
        return false;
    }

    private static List<Requirement>? ReadRequirements(
        INamedTypeSymbol step,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        List<Requirement>? requirements = null;
        Read(step, input: null);
        foreach (var constructor in step.InstanceConstructors)
        {
            if (constructor.Parameters.Any(parameter =>
                    parameter.HasAttribute(symbols.RequiresAttribute)
                    || parameter.HasAttribute(symbols.RequiresNameAttribute)
                ) && IsPositional(constructor, step, symbols, cancellationToken))
            {
                foreach (var input in constructor.Parameters)
                {
                    Read(input, input.Name);
                }
                break;
            }
        }
        return requirements;

        void Read(ISymbol owner, string? input)
        {
            foreach (var attribute in owner.GetAttributes())
            {
                ITypeSymbol? condition = null;
                if (attribute.AttributeClass is { } type
                    && type.IsDefinition(symbols.RequiresAttribute))
                {
                    condition = type.TypeArguments[0];
                }
                else if (attribute.AttributeClass.IsDefinition(symbols.RequiresNameAttribute)
                    && attribute.ConstructorArguments.FirstOrDefault().Value is string name)
                {
                    for (var i = 0; i < step.Arity; i++)
                    {
                        if (step.TypeParameters[i].Name == name)
                        {
                            condition = step.TypeArguments[i];
                            break;
                        }
                    }
                }
                if (condition is { TypeKind: not TypeKind.Error })
                {
                    (requirements ??= []).Add(new(condition, input));
                }
            }
        }
    }

    private static bool IsPositional(
        IMethodSymbol constructor,
        INamedTypeSymbol step,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (constructor.Parameters[0].DeclaringSyntaxReferences.FirstOrDefault() is { } declaration)
        {
            return declaration.GetSyntax(cancellationToken)
                is ParameterSyntax { Parent.Parent: RecordDeclarationSyntax };
        }

        // Metadata does not distinguish a positional constructor from an authored one. Match the emitted factory.
        foreach (var container in step.ContainingNamespace.GetTypeMembers("Steps", 0))
        {
            foreach (var member in container.GetMembers(step.Name))
            {
                if (member is not IMethodSymbol method
                    || !CompositionOperations.IsFactory(method, symbols)
                    || method.ReturnType is not INamedTypeSymbol returned
                    || !SymbolEqualityComparer.Default.Equals(returned.OriginalDefinition, step.OriginalDefinition)
                    || method.Parameters.Length != constructor.Parameters.Length)
                {
                    continue;
                }
                foreach (var candidate in returned.InstanceConstructors)
                {
                    if (SymbolEqualityComparer.Default.Equals(
                            candidate.OriginalDefinition,
                            constructor.OriginalDefinition)
                        && candidate
                            .Parameters.Zip(
                                method.Parameters,
                                static (input, factory) =>
                                    CSharpIdentifier.GetParameterName(input.Name)
                                        == CSharpIdentifier.Escape(factory.Name)
                                    && SymbolEqualityComparer.Default.Equals(input.Type, factory.Type))
                            .All(static match => match))
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    private static void Report(
        OperationAnalysisContext context,
        INamedTypeSymbol step,
        SyntaxNode site,
        List<Requirement> missing,
        bool hasAssumption)
    {
        var name = step.Name;
        var diagnostic = CreateDiagnostic(step, site.GetLocation(), missing);
        var conditions = FormatConditions(missing);
        if (hasAssumption)
        {
            var assumptions = string.Join(
                ", ",
                missing
                    .Select(static item =>
                        $"'.Assume<{item.Condition.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}>()'"
                    )
                    .Distinct());
            var inputs = missing.Select(static item => item.Input).OfType<string>().Distinct().ToArray();
            var input = inputs.Length switch
            {
                0 => "",
                1 => $" on input '{inputs[0]}'",
                _ => $" on inputs {string.Join(", ", inputs.Select(static name => $"'{name}'"))}"
            };
            if (input.Length > 0 && missing.Any(static item => item.Input is null))
            {
                input += " and in the surrounding scope";
            }
            diagnostic
                .What($"'{site}' does not name {conditions}, which '{name}' requires{input}.")
                .Guide($"If this test runs '{name}' on its own, add {assumptions}.");
        }
        else
        {
            if (missing.All(static item => item.Input is null))
            {
                diagnostic
                    .What($"'{site}' requires the scope {conditions}.")
                    .Guide($"Call '{name}' inside that scope in a [Step], and run that step.");
            }
            else
            {
                diagnostic
                    .What($"'{site}' requires {FormatRequirements(missing)}.")
                    .Guide($"Call '{name}' in a [Step] that establishes {conditions} first, and run that step.");
            }
            diagnostic
                .Found("Foam verifies this only in the Execute of a composition.")
                .Avoid($"Do not remove the condition from '{name}'.");
        }
        context.ReportDiagnostic(diagnostic.BuildDiagnostic());
    }

    private static FoamDiagnosticBuilder CreateDiagnostic(
        INamedTypeSymbol step,
        Location location,
        List<Requirement> missing)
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

    private static string FormatConditions(IEnumerable<Requirement> requirements)
        => string.Join(", ", requirements.Select(static item => $"'{item.Condition}'").Distinct());

    private static string FormatRequirements(List<Requirement> requirements)
        => string.Join(
            ", ",
            requirements
                .GroupBy(static item => item.Input)
                .Select(static group =>
                {
                    var facts = FormatConditions(group);
                    return group.Key is { } input ? $"{facts} on input '{input}'" : $"the scope {facts}";
                }));

    private readonly record struct Requirement(ITypeSymbol Condition, string? Input);
}
