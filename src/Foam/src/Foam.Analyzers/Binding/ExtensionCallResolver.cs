using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Binds wrapper extensions against the namespaces and using groups visible at the call.
/// </summary>
internal sealed class ExtensionCallResolver(
    InspectionContext context,
    FactoryNameResolver factories,
    FactoryUsingResolver usings,
    Func<ExpressionSyntax, bool> isStableInferenceSource)
{
    private SemanticModel Model => context.SemanticModel;
    private KnownTypeSymbols Symbols => context.Symbols;
    private INamedTypeSymbol Owner => context.Type;
    private CancellationToken CancellationToken => context.CancellationToken;
    private readonly Compilation _compilation = context.SemanticModel.Compilation;
    private readonly INamedTypeSymbol? _step = context.Symbols.CompilationStep;
    private readonly ImportedStepContracts _imports = ImportedStepContracts.For(context.SemanticModel.Compilation);
    private readonly Dictionary<TextSpan, ITypeSymbol> _receivers = [];
    // The code whose arguments and operands decide the type of a value, by the authored expression.
    private readonly Dictionary<TextSpan, (SemanticModel Model, ExpressionSyntax Code)> _bound = [];
    private INamespaceSymbol[]? _scopes;

    public (ExtensionBindingInfo? Binding, StepContract? Imported, EquatableArray<StepIdentityInfo> Ambiguous) Resolve(
        InvocationExpressionSyntax call,
        PlanOperationInfo source)
    {
        var member = (MemberAccessExpressionSyntax)call.Expression;
        var name = member.Name.Identifier.ValueText;
        var arity = (member.Name as GenericNameSyntax)?.Arity;
        INamedTypeSymbol? record = null;
        IMethodSymbol? factory = null;
        List<StepIdentityInfo>? matches = null;
        foreach (
            var scope in _scopes ??= GetScopes(call)
                .Distinct<INamespaceSymbol>(SymbolEqualityComparer.Default)
                .ToArray())
        {
            CancellationToken.ThrowIfCancellationRequested();
            foreach (
                var type in scope
                    .FindSteps(Symbols.StepAttribute, name)
                    .Concat(usings.FindGroupedWrappers(scope, name)))
            {
                if (!IsSourceType(type)
                    || arity is not null && arity != type.Arity
                    || !_compilation.IsSymbolAccessibleWithin(type, Owner)
                    || type.ContainingType is null
                        && (
                            LocalExtensionInference.FindPrimaryConstructor(type, CancellationToken)
                                is not { } constructor
                            || !constructor.Parameters[0].Type.IsDefinition(Symbols.Step)))
                {
                    continue;
                }
                if (record is not null || factory is not null)
                {
                    (matches ??= StartAmbiguity(record, factory)).Add(type.GetStepIdentity());
                    continue;
                }
                record = type;
            }
            foreach (var candidate in _imports.FindExtensionFactories(scope, name, arity))
            {
                if (candidate.Parameters.Length == 0
                    || !candidate.Parameters[0].Type.IsDefinition(Symbols.Step))
                {
                    continue;
                }
                if (SymbolEqualityComparer.Default.Equals(factory, candidate))
                {
                    continue;
                }
                if (record is not null || factory is not null)
                {
                    (matches ??= StartAmbiguity(record, factory)).Add(
                        ((INamedTypeSymbol)candidate.ReturnType).GetStepIdentity());
                    continue;
                }
                factory = candidate;
            }
        }

        if (matches is not null)
        {
            return (null, null, new(matches));
        }
        if (record is null && factory is null)
        {
            return default;
        }
        var receiver = ReadReceiver(member.Expression, source);
        if (record is not null)
        {
            ConstructedCallInfo? types = null;
            if (LocalExtensionInference.FindPrimaryConstructor(record, CancellationToken) is { } constructor
                && receiver is { } receiverValue
                && LocalExtensionInference.TryConstruct(
                    context,
                    new(call, record, constructor, receiverValue),
                    out var constructed))
            {
                if (GetDeclaredValueType(constructed, Symbols) is { } value)
                {
                    _receivers[call.Span] = value;
                }
                if (constructor.Parameters.Any(parameter =>
                        ConstructedCallTypeInspector.HasCondition(parameter, Symbols)
                    ))
                {
                    types = LocalExtensionInference.ReadConditionTypes(
                        context,
                        new(call, record, constructor, receiverValue),
                        new(
                            isStableInferenceSource(member.Expression)
                                ? LocalExtensionInference.ReceiverEvidence.Stable
                                : LocalExtensionInference.ReceiverEvidence.Unstable,
                            isStableInferenceSource,
                            HasCertainValue),
                        constructed);
                }
            }
            return (new(record.GetStepIdentity(), types), null, default);
        }

        return BindImportedExtension(call, member, factory!, receiver);
    }

    private (
        ExtensionBindingInfo? Binding,
        StepContract? Imported,
        EquatableArray<StepIdentityInfo> Ambiguous) BindImportedExtension(
        InvocationExpressionSyntax call,
        MemberAccessExpressionSyntax member,
        IMethodSymbol factory,
        ITypeSymbol? receiver)
    {
        var selected = Model.GetSymbolInfo(call, CancellationToken).Symbol as IMethodSymbol;
        if (selected is not null
            && SymbolEqualityComparer.Default.Equals((selected.ReducedFrom ?? selected).OriginalDefinition, factory)
            && !ImportedStepContracts.HasUnboundMethodTypeArguments(selected)
            && !selected.TypeArguments.Any(type =>
                ValueExpressionInspector.HasUnboundPart(type) || IsGuess(call, type)
            )
            && !UnboundValues.IsGuessed(Model, call, CancellationToken)
            && !context.IsGuess(call))
        {
            factory = factory!.Arity == 0 ? factory : factory.Construct(selected!.TypeArguments.ToArray());
        }
        else if (member.Name is GenericNameSyntax generic
            && generic.Arity == factory.Arity
            && ReadExplicitTypeArguments(generic) is { } typeArguments)
        {
            factory = factory.Construct(typeArguments);
        }
        else if (receiver is { } receiverValue
            && factory.Arity != 0
            && !call.ArgumentList.Arguments.Any(argument => context.IsGuess(argument.Expression)))
        {
            var receiverStep = _step!.Construct(receiverValue);
            var receiverType =
                GeneratedTypeNames.For(_compilation).WriteAlias(receiverStep, out _) ?? receiverStep.TypeName();
            var receiverArgument = SyntaxFactory.Argument(
                SyntaxFactory.DefaultExpression(SyntaxFactory.ParseTypeName(receiverType)));
            var qualifier = factory.ContainingType.TypeName();
            var invocation = call.WithExpression(SyntaxFactory.ParseExpression(qualifier + "." + member.Name))
                .WithArgumentList(
                    call.ArgumentList.WithArguments(call.ArgumentList.Arguments.Insert(0, receiverArgument)));
            if (Model
                    .GetSpeculativeSymbolInfo(call.SpanStart, invocation, SpeculativeBindingOption.BindAsExpression)
                    .Symbol
                    is IMethodSymbol inferred
                && SymbolEqualityComparer.Default.Equals(inferred.OriginalDefinition, factory))
            {
                factory = inferred;
            }
        }
        if (ImportedStepContracts.HasUnboundMethodTypeArguments(factory!)
            && receiver is { } child
            && factory!.ReturnType is INamedTypeSymbol definition
            && definition.OriginalDefinition.InstanceConstructors.FirstOrDefault(candidate =>
                candidate.Parameters.Length == factory.Parameters.Length
                && candidate.Parameters[0].Type.IsDefinition(Symbols.Step)
            )
                is { } importedConstructor
            && LocalExtensionInference.TryConstruct(
                context,
                new(call, definition.OriginalDefinition, importedConstructor, child),
                out var constructedFactory))
        {
            factory = factory.ConstructedFrom.Construct(constructedFactory.TypeArguments.ToArray());
        }
        var contract = _imports.ReadFactoryContract(factory, Owner);
        if (GetValueType(factory.ReturnType, Symbols) is { } importedValue)
        {
            _receivers[call.Span] = importedValue;
            if (contract is { PreservesChildValue: false }
                && ImportedStepContracts.HasUnboundMethodTypeArguments(factory)
                && SymbolExtensions.HasOpenType(importedValue, TypeParameterKind.Method))
            {
                // The value would be written with the type parameter of the factory.
                contract = contract with { HasUnresolvedFactoryType = true };
            }
        }
        return (new(Target: null) { RetriedError = ReadRetriedError(call, factory) }, contract, default);
    }

    // Foam.Resilience is known by name only, so the analyzer needs no reference to it.
    private ErrorTypeInfo? ReadRetriedError(InvocationExpressionSyntax call, IMethodSymbol factory)
    {
        if (factory.ReturnType is not INamedTypeSymbol { Arity: 2 } retry
            || retry.OriginalDefinition.GetQualifiedMetadataName() != "Foam.Resilience.Retry`2"
            || call.ArgumentList.Arguments.Count != 1)
        {
            return null;
        }

        // The factory stays generic when the value of the child is unknown, so ask the argument first.
        // A target-typed 'new' has no type of its own.
        var when = call.ArgumentList.Arguments[0].Expression;
        var error =
            Model.GetTypeInfo(when, CancellationToken).Type is INamedTypeSymbol { Arity: 1 } retryOn
            && retryOn.OriginalDefinition.GetQualifiedMetadataName() == "Foam.Resilience.RetryOn`1"
                ? retryOn.TypeArguments[0]
                : retry.TypeArguments[1];
        // No step lists object as an error, but a Retry can name it, and it then matches no listed error.
        return error.SpecialType == SpecialType.System_Object || SymbolExtensions.IsConcreteErrorType(error)
            ? ErrorTypeInfo.From(error, _compilation)
            : null;
    }

    private ITypeSymbol[]? ReadExplicitTypeArguments(GenericNameSyntax generic)
    {
        var arguments = new ITypeSymbol[generic.Arity];
        for (var i = 0; i < arguments.Length; i++)
        {
            if (Model.GetTypeInfo(generic.TypeArgumentList.Arguments[i], CancellationToken).Type
                is not { TypeKind: not TypeKind.Error } type)
            {
                return null;
            }
            arguments[i] = type;
        }
        return arguments;
    }

    private static List<StepIdentityInfo> StartAmbiguity(INamedTypeSymbol? record, IMethodSymbol? factory)
        => [(record ?? (INamedTypeSymbol)factory!.ReturnType).GetStepIdentity()];

    public void RecordValue(ExpressionSyntax expression, ITypeSymbol value) => _receivers[expression.Span] = value;

    public ITypeSymbol? ReadStepValue(ExpressionSyntax expression, PlanOperationInfo operation)
        => ReadReceiver(expression, operation) is { } value && HasUsableValue(expression, value) ? value : null;

    /// <summary>
    /// Reports whether the value of a step, which was read before, keeps its type once the steps of the project have
    /// their interfaces and factories. A check counts for no other type.
    /// </summary>
    public bool HasCertainValue(ExpressionSyntax expression)
    {
        // The code of a composition stands for the steps inside of it as well.
        var sources = _bound.Where(source => expression.Span.Contains(source.Key)).ToArray();
        return !sources.Any(source =>
            !sources.Any(outer => outer.Key != source.Key && outer.Key.Contains(source.Key))
            && UnboundValues.IsUncertainResult(source.Value.Model, source.Value.Code, CancellationToken)
        );
    }

    private ITypeSymbol? ReadReceiver(ExpressionSyntax expression, PlanOperationInfo operation)
    {
        expression = SymbolExtensions.Unwrap(expression);
        if (_receivers.TryGetValue(expression.Span, out var receiver))
        {
            return receiver;
        }

        var actual = Model.GetTypeInfo(expression, CancellationToken).Type;
        if (actual is not null
            && GetValueType(actual, Symbols) is { } actualValue
            && HasUsableValue(expression, actualValue)
            && !UnboundValues.IsGuessed(Model, expression, CancellationToken)
            && !context.IsGuess(expression))
        {
            _bound[expression.Span] = (Model, expression);
            return actualValue;
        }
        if (_step is null)
        {
            return null;
        }
        if (operation.Kind == PlanOperationKind.Fallback)
        {
            return FindRecoverySource(expression) is { } source ? ReadReceiver(source, operation.Children[0]) : null;
        }
        if (operation is not CallOperationInfo call)
        {
            if (context.ReadsOuterGuess(expression)
                || new ComposedReceiverType(context, _step, ReadReceiver, HasCertainValue, ReadMethodGroup).Infer(
                    expression,
                    operation,
                    out var bound)
                    is not { } composed
                || GetValueType(composed, Symbols) is not { } composedValue
                || !ComposedReceiverType.IsClosed(composedValue))
            {
                return null;
            }

            if (bound is { } code)
            {
                _bound[expression.Span] = code;
            }
            return composedValue;
        }
        if (call.Constructor is not null)
        {
            return actual is INamedTypeSymbol created && IsSourceType(created)
                ? GetDeclaredValueType(created, Symbols)
                : null;
        }
        if (expression is not InvocationExpressionSyntax invocation || call.Extension is not null)
        {
            return null;
        }

        var value = call.Imported is not null
            ? InferImportedFactory(invocation, call)
            : ReadFactoryValue(invocation, call);
        if (value is not null)
        {
            _receivers[invocation.Span] = value;
        }
        return value;
    }

    private ITypeSymbol? ReadFactoryValue(InvocationExpressionSyntax invocation, CallOperationInfo call)
    {
        if (FindFactoryRecord(call) is not { } record
            || GetDeclaredValueType(record, Symbols) is not { } value)
        {
            return null;
        }
        if (!record.IsGenericType)
        {
            return value;
        }
        if (StepConstructorInspector.FindSourceConstructor(record, CancellationToken) is not { } constructor)
        {
            return null;
        }

        // A generic wrapper has the value of its child. 'IStep<T>' is invariant, so no other argument changes it.
        if (call.FactoryArity is null
            && constructor.Parameters.FirstOrDefault(parameter => IsGenericChild(parameter.Type, value)) is { } input
            && ReadChild(invocation, call, input) is { } child)
        {
            return child;
        }
        _bound[invocation.Span] = (Model, invocation);
        // A fluent call such as Retry on a step that is not generated yet has an open type argument,
        // which cannot be the value here.
        return
            !UnboundValues.IsGuessed(Model, invocation, CancellationToken)
            && LocalExtensionInference.TryConstruct(context, new(invocation, record, constructor), out var constructed)
            && GetDeclaredValueType(constructed, Symbols) is { } constructedValue
            && HasUsableValue(invocation, constructedValue)
            ? constructedValue
            : null;
    }

    private static ExpressionSyntax? FindRecoverySource(ExpressionSyntax expression)
        => expression switch
        {
            InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name: IdentifierNameSyntax name } member
            } when CompositionOperationTable.Has(name.Identifier.ValueText, CompositionOperationFlags.ErrorHandler) =>
                member.Expression,
            _ => null
        };

    private bool IsGuess(ExpressionSyntax expression, ITypeSymbol type)
        => GuessedLoopTypes.Contains(Model, Symbols, expression, type, CancellationToken);

    private bool HasUsableValue(ExpressionSyntax expression, ITypeSymbol value)
    {
        if (value.TypeKind == TypeKind.Error
            || ValueExpressionInspector.HasUnboundPart(value)
            || IsGuess(expression, value))
        {
            return false;
        }
        if (!SymbolExtensions.HasOpenType(value))
        {
            return true;
        }

        // The binding of an unresolved combinator can expose its own method's
        // type parameter, which is distinct from a type parameter in scope here.
        var name = SyntaxFactory.ParseTypeName(value.TypeName());
        var resolved = Model.GetSpeculativeTypeInfo(
            expression.SpanStart,
            name,
            SpeculativeBindingOption.BindAsTypeOrNamespace);
        return SymbolEqualityComparer.Default.Equals(value, resolved.Type);
    }

    private ITypeSymbol? InferImportedFactory(InvocationExpressionSyntax invocation, CallOperationInfo operation)
    {
        if (operation.FactoryArity is not null)
        {
            return null;
        }
        // Use the same candidate that supplied the imported contract.
        var info = Model.GetSymbolInfo(invocation, CancellationToken);
        var symbol = info.Symbol ?? (info.CandidateSymbols.Length == 1 ? info.CandidateSymbols[0] : null);
        if (symbol is not IMethodSymbol { IsStatic: true, ReducedFrom: null, Arity: 1, Parameters.Length: 1 } method
            || !method.HasAttribute(Symbols.StepFactoryAttribute))
        {
            return null;
        }
        var definition = method.ConstructedFrom;
        if (!IsGenericChild(definition.Parameters[0].Type, definition.TypeParameters[0])
            || ReadChild(invocation, operation, definition.Parameters[0]) is not { } child)
        {
            return null;
        }
        var constructed = definition.Construct(child);
        return GetValueType(constructed.ReturnType, Symbols);
    }

    private bool IsGenericChild(ITypeSymbol parameter, ITypeSymbol typeParameter)
        => parameter is INamedTypeSymbol child
        && SymbolEqualityComparer.Default.Equals(child.OriginalDefinition, _step)
        && SymbolEqualityComparer.Default.Equals(child.TypeArguments[0], typeParameter);

    private ITypeSymbol? ReadChild(
        InvocationExpressionSyntax invocation,
        CallOperationInfo operation,
        IParameterSymbol parameter)
    {
        for (var i = 0; i < operation.Arguments.Count; i++)
        {
            var argument = operation.Arguments[i];
            if (argument.Parameter is { } name
                ? CSharpIdentifier.Escape(name) == CSharpIdentifier.GetParameterName(parameter.Name)
                : i == parameter.Ordinal)
            {
                return
                    argument.Computation is { } computation
                    && ReadReceiver(invocation.ArgumentList.Arguments[i].Expression, computation) is { } child
                    && !SymbolExtensions.HasOpenType(child)
                    ? child
                    : null;
            }
        }
        return null;
    }

    private INamedTypeSymbol? FindFactoryRecord(CallOperationInfo operation)
    {
        if (operation.FactoryName is not { } name
            || operation.HasAmbiguousFactory
            || operation.Imported is not null)
        {
            return null;
        }
        INamedTypeSymbol? record = null;
        foreach (var ns in factories.GetFactoryNamespaces(operation.FactoryReceiver))
        {
            if (usings.FindSourceScope(ns) is not { } scope)
            {
                continue;
            }
            foreach (var type in scope.FindSteps(Symbols.StepAttribute, name))
            {
                if ((operation.FactoryArity is null || operation.FactoryArity == type.Arity)
                    && (operation.Overload?.Selected is not { } selected || type.GetStepIdentity() == selected)
                    && (type.ContainingType is null || type.GetFactoryAccessibility() != Accessibility.Private)
                    && _compilation.IsSymbolAccessibleWithin(type, Owner))
                {
                    if (record is not null
                        && !SymbolEqualityComparer.Default.Equals(record, type))
                    {
                        return null;
                    }
                    record = type;
                }
            }
        }
        return record;
    }

    private (ITypeSymbol Input, ITypeSymbol Value)? ReadMethodGroup(CallOperationInfo operation)
        => FindFactoryRecord(operation) is { IsGenericType: false } record
        && StepConstructorInspector.FindSourceConstructor(record, CancellationToken)
            is { Parameters.Length: 1 } constructor
        && GetDeclaredValueType(record, Symbols) is { } value
            ? (constructor.Parameters[0].Type, value)
            : null;

    private bool IsSourceType(INamedTypeSymbol type)
        => SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, _compilation.Assembly);

    internal static ITypeSymbol? GetDeclaredValueType(INamedTypeSymbol record, KnownTypeSymbols symbols)
    {
        var methods = record.GetMembers("Execute");
        if (methods.Length != 1
            || methods[0] is not IMethodSymbol execute
            || execute.IsGenericMethod
            || execute.IsStatic)
        {
            return null;
        }
        var result = execute.ReturnType;
        if (result is INamedTypeSymbol { Arity: 0 }
            && ExecutionMethod.TaskKind(result) != ExecutionMethodKind.Sync)
        {
            return symbols.CompilationUnit;
        }
        if (result.IsTask())
        {
            result = ((INamedTypeSymbol)result).TypeArguments[0];
        }
        if (result is INamedTypeSymbol named
            && (named.IsDefinition(symbols.Step) || named.IsDefinition(symbols.Result)))
        {
            return named.TypeArguments[0];
        }
        return
            ExecutionMethod.TaskKind(result) == ExecutionMethodKind.Sync
            && result.TypeKind is not (TypeKind.Error or TypeKind.Dynamic)
            && GetValueType(result, symbols) is null
            ? execute.ReturnsVoid
                ? symbols.CompilationUnit
                : result
            : null;
    }

    private static ITypeSymbol? GetValueType(ITypeSymbol type, KnownTypeSymbols symbols)
    {
        if (type.IsDefinition(symbols.Step))
        {
            return ((INamedTypeSymbol)type).TypeArguments[0];
        }
        ITypeSymbol? value = null;
        foreach (var item in type.AllInterfaces)
        {
            if (item.IsDefinition(symbols.Step))
            {
                if (value is not null)
                {
                    return null;
                }
                value = item.TypeArguments[0];
            }
        }
        return value;
    }

    private IEnumerable<INamespaceSymbol> GetScopes(InvocationExpressionSyntax call)
    {
        for (var ns = Owner.ContainingNamespace; ns is not null; ns = ns.ContainingNamespace)
        {
            yield return _compilation.GetCompilationNamespace(ns) ?? ns;
        }
        foreach (var scope in Model.GetImportScopes(call.SpanStart, CancellationToken))
        {
            foreach (var import in scope.Imports)
            {
                if (import.NamespaceOrType is INamespaceSymbol ns)
                {
                    yield return ns;
                }
            }
        }
    }
}
