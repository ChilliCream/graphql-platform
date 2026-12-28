using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Analyzers;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Reads contracts only from referenced assemblies that use Foam.
/// </summary>
internal sealed class ImportedStepContracts(Compilation compilation)
{
    private readonly KnownTypeSymbols _symbols = KnownTypeSymbols.GetOrCreate(compilation);
    private static readonly ConditionalWeakTable<Compilation, ImportedStepContracts> s_cache = new();

    private readonly bool _hasImports = compilation.SourceModule.ReferencedAssemblySymbols.Any(static assembly =>
        assembly.Modules.Any(static module => module.ReferencedAssemblies.Any(static r => r.Name == "Foam"))
    );
    private readonly ConcurrentDictionary<INamedTypeSymbol, bool> _globalTypes = new(SymbolEqualityComparer.Default);
    private ConcurrentDictionary<INamedTypeSymbol, bool>? _globalErrorTypes;
    private readonly ConcurrentDictionary<string, bool> _sourceSteps = new(StringComparer.Ordinal);

    /// <summary>
    /// Reports whether the project itself declares a step of this name.
    /// </summary>
    public bool HasSourceStep(string name)
        => _sourceSteps.GetOrAdd(
            name,
            key =>
                compilation
                    .GetSymbolsWithName(key, SymbolFilter.Type)
                    .Any(type => ((INamedTypeSymbol)type).HasAttribute(_symbols.StepAttribute)));

    private string? GetExternAlias(INamedTypeSymbol type)
    {
        var reference = compilation.GetMetadataReference(type.ContainingAssembly);
        if (reference is null || reference.Properties.Aliases.IsDefaultOrEmpty)
        {
            return null;
        }

        return GeneratedTypeNames.For(compilation).AliasFor(type.ContainingAssembly)
            ?? reference.Properties.Aliases.FirstOrDefault(static alias => alias != "global");
    }

    private enum NameKind
    {
        Type,
        Error
    }

    public bool CanNameType(ITypeSymbol type) => CanNameType(type, NameKind.Type);

    public bool CanNameErrorType(ITypeSymbol type) => CanNameType(type, NameKind.Error);

    public bool CanNameErrorType(ITypeSymbol type, INamedTypeSymbol owner) => CanNameType(type, NameKind.Error, owner);

    private bool CanNameType(ITypeSymbol type, NameKind kind, INamedTypeSymbol? within = null)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                return CanNameType(array.ElementType, kind, within);
            case IPointerTypeSymbol pointer:
                return CanNameType(pointer.PointedAtType, kind, within);
            case IDynamicTypeSymbol when kind == NameKind.Error:
                return CanNameNamedType(compilation.GetSpecialType(SpecialType.System_Object), kind, within);
            case INamedTypeSymbol named when named.TypeKind != TypeKind.Error:
                return CanNameNamedType(named, kind, within);
            case INamedTypeSymbol generated when kind == NameKind.Type && generated.IsGeneratedUnion(_symbols):
                return CanNameNamedType(generated.ContainingType, kind, within);
            default:
                return type.TypeKind is TypeKind.Dynamic or TypeKind.TypeParameter;
        }
    }

    public (IMethodSymbol Constructor, StepContract Contract)? ReadPositionalConstructor(
        INamedTypeSymbol type,
        INamedTypeSymbol owner)
    {
        return
            _hasImports
            && FindConstructorFactory(type) is { } match
            && ReadContract(type, match.Factory, owner, out _) is { } contract
            ? (match.Constructor, contract)
            : null;
    }

    public (
        StepContract? Contract,
        EquatableArray<StepIdentityInfo> Ambiguous,
        ITypeSymbol? ChildWrapperValue,
        INamedTypeSymbol? InaccessibleError) ReadFactory(
        InspectionContext context,
        ExpressionSyntax expression,
        IEnumerable<FactoryReceiverInfo> namespaces,
        string name,
        int? arity,
        Func<int, ITypeSymbol?>? readChildValue,
        IMethodSymbol? chosen)
    {
        if (!_hasImports)
        {
            return default;
        }
        var cancellationToken = context.CancellationToken;
        IMethodSymbol? factory = null;
        HashSet<IMethodSymbol>? matches = null;
        foreach (var ns in namespaces)
        {
            foreach (var candidate in FindFactories(ns, "Steps", name, arity))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (chosen is not null
                    && !SymbolEqualityComparer.Default.Equals(chosen.OriginalDefinition, candidate))
                {
                    continue;
                }
                if (factory is not null
                    && !SymbolEqualityComparer.Default.Equals(factory, candidate))
                {
                    (matches ??= [with(SymbolEqualityComparer.Default), factory]).Add(candidate);
                    continue;
                }
                factory = candidate;
            }
        }
        if (matches is not null)
        {
            return (
                null,
                new(
                    matches
                        .Select(static method => ((INamedTypeSymbol)method.ReturnType).GetStepIdentity())
                        .Distinct()
                        .OrderBy(static step => step.DisplayName, StringComparer.Ordinal)
                        .ThenBy(static step => step.Arity)),
                null,
                null);
        }
        if (factory is null)
        {
            return default;
        }
        var info = context.SemanticModel.GetSymbolInfo(expression, cancellationToken);
        var selected =
            info.Symbol as IMethodSymbol
            ?? info.CandidateSymbols.OfType<IMethodSymbol>()
                .FirstOrDefault(candidate =>
                    SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, factory)
                );
        // The types of the plain arguments are checked with the linked plan. Only a wrapper takes one from its child.
        var isWrapper = factory.Parameters.Any(parameter => parameter.Type.IsDefinition(_symbols.Step));
        if (selected is not null
            && SymbolEqualityComparer.Default.Equals(selected.OriginalDefinition, factory)
            && (
                arity is not null
                // C# does not see a child step of the project, so a tuple here has the names of the value alone.
                || !(isWrapper && info.Symbol is null && selected.TypeArguments.Any(HasTuple))
                && !(
                    isWrapper
                        ? UnboundValues.IsGuessed(context.SemanticModel, expression, cancellationToken)
                        : UnboundValues.ReadsHelper(context.SemanticModel, expression, cancellationToken))
                    && !context.IsGuess(expression)
                    && !selected.TypeArguments.Any(type =>
                        GuessedLoopTypes.Contains(context.SemanticModel, _symbols, expression, type, cancellationToken)
                    )))
        {
            factory = selected;
        }
        var hasUnnameableChild = false;
        var hasUntypedValue = false;
        var inferred =
            HasUnboundMethodTypeArguments(factory)
            && expression is InvocationExpressionSyntax call
            && readChildValue is not null
                ? InferFactory(
                    context,
                    call,
                    factory,
                    readChildValue,
                    out hasUnnameableChild,
                    out hasUntypedValue)
                : null;
        factory = inferred ?? factory;
        var returned = (INamedTypeSymbol)factory.ReturnType;
        var contract = ReadContract(returned, factory, context.Type, out var hasUnrepresentableTypes, expression);
        if (contract is { HasChild: true } or { OmitTypeArgumentsExample: true }
            && HasUnboundMethodTypeArguments(factory))
        {
            contract = contract with
            {
                HasUnresolvedFactoryType = true,
                OmitTypeArgumentsExample = hasUnnameableChild || contract.OmitTypeArgumentsExample
            };
        }
        // A value without a type can still change the names in a tuple, so only the linked plan can write this type.
        else if (contract is not null && inferred is not null && !hasUntypedValue)
        {
            contract = contract with
            {
                ImportedTypeName = ReadCallType(factory.ReturnType, expression, contract.ExternAlias)
            };
        }
        // Reuse the result of rebinding a wrapper when it is itself an argument.
        var value =
            inferred is not null && contract?.HasChild == true
                ? inferred.ReturnType.AllInterfaces.FirstOrDefault(i => i.IsDefinition(_symbols.Step))?.TypeArguments[0]
                : null;
        return (contract, default, value, hasUnrepresentableTypes ? FindInaccessibleError(returned) : null);

        static bool HasTuple(ITypeSymbol type)
            => SymbolExtensions.HasTypePart(type, static part => part is INamedTypeSymbol { IsTupleType: true });
    }

    private IMethodSymbol? InferFactory(
        InspectionContext context,
        InvocationExpressionSyntax call,
        IMethodSymbol factory,
        Func<int, ITypeSymbol?> readChildValue,
        out bool hasUnnameableChild,
        out bool hasUntypedValue)
    {
        hasUnnameableChild = false;
        hasUntypedValue = false;
        var model = context.SemanticModel;
        var arguments = call.ArgumentList.Arguments;
        List<ArgumentSyntax>? substituted = null;
        ITypeSymbol?[]? aliasArguments = null;
        var names = GeneratedTypeNames.For(compilation);
        var canConstruct =
            names.HasReferenceAliases
            && arguments.Count == factory.Parameters.Length
            && factory.TypeParameters.All(static item =>
                !item.HasReferenceTypeConstraint
                && !item.HasValueTypeConstraint
                && !item.HasUnmanagedTypeConstraint
                && !item.HasNotNullConstraint
                && !item.HasConstructorConstraint
                && item.ConstraintTypes.IsEmpty
            );
        var usesAlias = false;
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            var parameter = argument.NameColon is { } named
                ? factory.Parameters.FirstOrDefault(candidate => candidate.Name == named.Name.Identifier.ValueText)
                : factory.Parameters.ElementAtOrDefault(i);
            if (parameter is null
                || !parameter.Type.IsDefinition(_symbols.Step)
                || readChildValue(i) is not { } value)
            {
                canConstruct = false;
                // The value of an earlier step has no type yet. It cannot decide a type argument here, but without a
                // type C# does not bind the call. 'default!' leaves the type argument and its '?' to the child.
                if (parameter is not null
                    && SymbolExtensions.HasOpenType(parameter.Type, TypeParameterKind.Method))
                {
                    if (context.IsGuess(argument.Expression)
                        || UnboundValues.IsGuessed(model, argument.Expression, context.CancellationToken))
                    {
                        if (SymbolExtensions.HasTypePart(parameter.Type, IsOpenWithoutChild))
                        {
                            return null;
                        }

                        hasUntypedValue = true;
                        substituted ??= arguments.ToList();
                        substituted[i] = argument.WithExpression(
                            SyntaxFactory.PostfixUnaryExpression(
                                SyntaxKind.SuppressNullableWarningExpression,
                                SyntaxFactory.LiteralExpression(SyntaxKind.DefaultLiteralExpression)));
                    }
                }
                else if (parameter is not null
                    && model.GetTypeInfo(argument.Expression).Type is { } unbound
                    && (ValueExpressionInspector.IsUnbound(unbound) || context.IsGuess(argument.Expression))
                    && ReadValueName(parameter.Type) is { } parameterName)
                {
                    substituted ??= arguments.ToList();
                    substituted[i] = argument.WithExpression(
                        SyntaxFactory.DefaultExpression(SyntaxFactory.ParseTypeName(parameterName)));
                }
                continue;
            }
            // The call is generated inside the owner, which can name its private types.
            if (ReadValueName(value, context.Type) is not { } valueName)
            {
                hasUnnameableChild = true;
                canConstruct = false;
                continue;
            }

            if (canConstruct
                && parameter.Type is INamedTypeSymbol { TypeArguments.Length: 1 } input
                && input.TypeArguments[0] is ITypeParameterSymbol variable
                && SymbolEqualityComparer.Default.Equals(
                    variable.ContainingSymbol.OriginalDefinition,
                    factory.OriginalDefinition))
            {
                aliasArguments ??= new ITypeSymbol?[factory.Arity];
                var previous = aliasArguments[variable.Ordinal];
                canConstruct = previous is null || SymbolEqualityComparer.IncludeNullability.Equals(previous, value);
                aliasArguments[variable.Ordinal] = value;
                usesAlias |= names.WriteAlias(value, out _) is not null;
            }
            else
            {
                canConstruct = false;
            }

            // Generated children do not implement IStep<T> in the input compilation yet.
            substituted ??= arguments.ToList();
            var type = SyntaxFactory.ParseTypeName($"global::Foam.IStep<{valueName}>");
            substituted[i] = argument.WithExpression(SyntaxFactory.DefaultExpression(type));
        }
        if (substituted is null)
        {
            return null;
        }

        var invocation = call.WithArgumentList(
            call.ArgumentList.WithArguments(SyntaxFactory.SeparatedList(substituted)));
        return model
                .GetSpeculativeSymbolInfo(call.SpanStart, invocation, SpeculativeBindingOption.BindAsExpression)
                .Symbol
                is IMethodSymbol inferred
            && !HasUnboundMethodTypeArguments(inferred)
            && inferred.TypeArguments.All(type => CanNameType(type, NameKind.Type, context.Type))
            && SymbolEqualityComparer.Default.Equals(inferred.OriginalDefinition, factory.OriginalDefinition)
                ? inferred
            : canConstruct
            && usesAlias
            && aliasArguments is not null
            && Array.TrueForAll(aliasArguments, static item => item is not null)
                ? factory.ConstructedFrom.Construct(aliasArguments.Select(static item => item!).ToArray()) : null;

        // Only the values decide this type argument, so each of them needs its type.
        bool IsOpenWithoutChild(ITypeSymbol type)
            => type is ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method }
            && !factory.Parameters.Any(child =>
                child.Type.IsDefinition(_symbols.Step)
                && SymbolExtensions.HasTypePart(
                    child.Type,
                    part => SymbolEqualityComparer.Default.Equals(part, type))
            );
    }

    public string? VerifyExplicitTypeArguments(
        SemanticModel model,
        InvocationExpressionSyntax call,
        CancellationToken cancellationToken)
    {
        var info = model.GetSymbolInfo(call, cancellationToken);
        var candidate = info.Symbol ?? (info.CandidateSymbols.Length == 1 ? info.CandidateSymbols[0] : null);
        // A plain leaf can acquire the extension receiver interface from generation.
        var access = call.Expression as MemberAccessExpressionSyntax;
        var receiverProxy =
            (candidate is null || candidate is IMethodSymbol { IsExtensionMethod: true })
            && access?.Name is IdentifierNameSyntax
            && ReadPlainLeafValue(model, access.Expression, cancellationToken) is { } receiverValue
                ? SyntaxFactory.DefaultExpression(
                    SyntaxFactory.ParseTypeName($"global::Foam.IStep<{receiverValue.TypeName()}, global::Foam.Never>"))
                : null;
        if (candidate is null
            && receiverProxy is not null
            && call.ArgumentList.Arguments.Count == 0)
        {
            var withReceiver = call.WithExpression(access!.WithExpression(receiverProxy));
            candidate = model
                .GetSpeculativeSymbolInfo(call.SpanStart, withReceiver, SpeculativeBindingOption.BindAsExpression)
                .Symbol;
        }

        if (candidate is not IMethodSymbol { IsGenericMethod: true } factory
            || !(factory.ReducedFrom ?? factory).HasAttribute(_symbols.StepFactoryAttribute)
            || call.Expression
                is not (IdentifierNameSyntax or MemberAccessExpressionSyntax { Name: IdentifierNameSyntax }))
        {
            return null;
        }

        var definition = (factory.ReducedFrom ?? factory).OriginalDefinition;
        if (factory.ReducedFrom is not null && receiverProxy is null)
        {
            return null;
        }

        var arguments = call.ArgumentList.Arguments;
        List<ArgumentSyntax>? substituted = null;
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            var parameter = argument.NameColon is { } named
                ? factory.Parameters.FirstOrDefault(item => item.Name == named.Name.Identifier.ValueText)
                : factory.Parameters.ElementAtOrDefault(i);
            if (parameter?.Type is not INamedTypeSymbol step
                || !step.IsDefinition(_symbols.Step)
                    && !step.AllInterfaces.Any(item => item.IsDefinition(_symbols.Step))
                || ReadPlainLeafValue(model, argument.Expression, cancellationToken) is not { } value)
            {
                continue;
            }

            // A generated plain-value leaf implements the closed error interface with Never.
            substituted ??= arguments.ToList();
            var error = step.Arity == 2 ? ", global::Foam.Never" : "";
            var type = SyntaxFactory.ParseTypeName($"global::Foam.IStep<{value.TypeName()}{error}>");
            substituted[i] = argument.WithExpression(SyntaxFactory.DefaultExpression(type));
        }

        var probe = substituted is null
            ? call
            : call.WithArgumentList(call.ArgumentList.WithArguments(SyntaxFactory.SeparatedList(substituted)));
        if (receiverProxy is not null
            && probe.Expression is MemberAccessExpressionSyntax member)
        {
            probe = probe.WithExpression(member.WithExpression(receiverProxy));
        }
        if (Bind(probe) is not { } inferred
            || inferred.TypeArguments.Any(type => !CanNameType(type) || SymbolExtensions.HasOpenType(type)))
        {
            return null;
        }

        var typeArguments = string.Join(
            ", ",
            inferred.TypeArguments.Select(type => type.ToMinimalDisplayString(model, call.SpanStart)));
        var explicitTarget = SyntaxFactory.ParseExpression($"{call.Expression}<{typeArguments}>");
        var repair = call.WithExpression(explicitTarget);
        var verification =
            receiverProxy is not null && repair.Expression is MemberAccessExpressionSyntax reduced
                ? repair.WithExpression(reduced.WithExpression(receiverProxy))
                : repair;
        return VerifyRepairInComposition(model, call, verification, definition, cancellationToken)
            ? repair.ToString()
            : null;

        IMethodSymbol? Bind(InvocationExpressionSyntax expression)
            => model
                .GetSpeculativeSymbolInfo(call.SpanStart, expression, SpeculativeBindingOption.BindAsExpression)
                .Symbol
                is IMethodSymbol bound
            && SymbolEqualityComparer.Default.Equals((bound.ReducedFrom ?? bound).OriginalDefinition, definition)
                ? bound
                : null;
    }

    private bool VerifyRepairInComposition(
        SemanticModel model,
        InvocationExpressionSyntax call,
        InvocationExpressionSyntax repair,
        IMethodSymbol expected,
        CancellationToken cancellationToken)
    {
        // Probe the connected factory chain, not the containing query or operator.
        // Those expressions are bound by the plan, and may lack their generated inputs here.
        var region = call;
        while (ReadEnclosingFactory(region) is { } parent)
        {
            if (FactoryName(parent.Expression) is not GenericNameSyntax
                && ReadMethod(parent) is { Arity: > 1 })
            {
                // A leaf proxy can make an enclosing factory infer additional type arguments
                // that the plan cannot infer from the repaired child alone.
                return false;
            }
            region = parent;
        }

        var marker = new SyntaxAnnotation();
        var probe = region.ReplaceNodes(
            region
                .DescendantNodesAndSelf()
                .Where(node => node == call || node is ObjectCreationExpressionSyntax { Parent: ArgumentSyntax }),
            (original, updated) =>
                original == call
                    ? ((InvocationExpressionSyntax)updated)
                        .WithExpression(repair.Expression)
                        .WithAdditionalAnnotations(marker)
                : original is ObjectCreationExpressionSyntax creation
                && ReadPlainLeafValue(model, creation, cancellationToken) is { } value
                    ? SyntaxFactory.DefaultExpression(
                        SyntaxFactory.ParseTypeName($"global::Foam.IStep<{value.TypeName()}, global::Foam.Never>"))
                : updated);
        if (!model.TryGetSpeculativeSemanticModel(
                region.SpanStart,
                SyntaxFactory.ExpressionStatement(probe),
                out var speculative))
        {
            return false;
        }

        var boundRegion = ((ExpressionStatementSyntax)speculative.SyntaxTree.GetRoot(cancellationToken)).Expression;
        if (boundRegion.GetAnnotatedNodes(marker).SingleOrDefault() is not InvocationExpressionSyntax replaced
            || speculative.GetSymbolInfo(replaced, cancellationToken).Symbol is not IMethodSymbol selected
            || !SymbolEqualityComparer.Default.Equals((selected.ReducedFrom ?? selected).OriginalDefinition, expected)
            || !CompositionFactoryCheck.IsFactory(selected, compilation, _symbols)
            || HasNullableConstraintMismatch(selected))
        {
            return false;
        }

        if (speculative.GetTypeInfo(boundRegion, cancellationToken).Type is not { TypeKind: not TypeKind.Error } result
            || !boundRegion
                .DescendantNodesAndSelf()
                .OfType<InvocationExpressionSyntax>()
                .All(invocation =>
                    speculative.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol bound
                    && PlanNodeSemanticInspector.CanNameHere(speculative, bound.ReturnType, invocation.SpanStart)
                    && (
                        !bound.HasAttribute(_symbols.StepFactoryAttribute)
                        || CompositionFactoryCheck.IsFactory(bound, compilation, _symbols))
                ))
        {
            return false;
        }

        // Binding a previously unresolved operand can expose a discard or catch-all
        // fallback diagnostic. Do not offer the repair as sufficient in these contexts.
        var operand = OuterOperand(region);
        var callback = operand.Parent as LambdaExpressionSyntax;
        var throughCallback = callback?.Body == operand;
        var argument = throughCallback ? OuterOperand(callback!) : operand;
        if (argument.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax operation }
            && FactoryName(operation.Expression)?.Identifier.ValueText is { } operationName
            && (
                !throughCallback && operationName == "OrElse"
                || operationName == "Do"
                    && result.AllInterfaces.FirstOrDefault(i => i.IsDefinition(_symbols.Step))?.TypeArguments[0]
                        is { } value
                    && !value.IsDefinition(_symbols.Unit))
            && (
                ReadMethod(operation) is not { } operatorMethod
                || SymbolEqualityComparer.Default.Equals(
                    operatorMethod.ContainingAssembly,
                    _symbols.Step[0].ContainingAssembly)))
        {
            return false;
        }

        // A direct return additionally has to implement the composition's declared result.
        var method = call.FirstAncestorOrSelf<MethodDeclarationSyntax>();
        var returned =
            method?.ExpressionBody?.Expression
            ?? (
                method?.Body?.Statements is { Count: 1 } statements && statements[0] is ReturnStatementSyntax statement
                    ? statement.Expression
                    : null);
        return returned is null
            || SymbolExtensions.Unwrap(returned) != region
            || model.GetTypeInfo(method!.ReturnType, cancellationToken).Type is { } expectedResult
                && compilation.ClassifyConversion(result, expectedResult).IsImplicit;

        static SyntaxNode OuterOperand(SyntaxNode operand)
        {
            while (operand.Parent is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax)
            {
                operand = operand.Parent!;
            }
            return operand;
        }

        IMethodSymbol? ReadMethod(InvocationExpressionSyntax invocation)
        {
            var info = model.GetSymbolInfo(invocation, cancellationToken);
            return info.Symbol as IMethodSymbol
                ?? (info.CandidateSymbols.Length == 1 ? info.CandidateSymbols[0] as IMethodSymbol : null);
        }

        InvocationExpressionSyntax? ReadEnclosingFactory(InvocationExpressionSyntax current)
        {
            SyntaxNode operand = current;
            while (
                operand.Parent is ParenthesizedExpressionSyntax
                || operand.Parent is PostfixUnaryExpressionSyntax suppression
                    && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression)
            )
            {
                operand = operand.Parent!;
            }
            return
                operand.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax parent }
                && ReadMethod(parent) is { } factory
                && factory.HasAttribute(_symbols.StepFactoryAttribute)
                && !SymbolEqualityComparer.Default.Equals(factory.ContainingAssembly, compilation.Assembly)
                ? parent
                : null;
        }

        static SimpleNameSyntax? FactoryName(ExpressionSyntax target)
            => target switch
            {
                MemberAccessExpressionSyntax member => member.Name,
                SimpleNameSyntax simple => simple,
                _ => null
            };
    }

    private static bool HasNullableConstraintMismatch(IMethodSymbol method)
    {
        for (var i = 0; i < method.TypeParameters.Length; i++)
        {
            var parameter = method.TypeParameters[i];
            if (method.TypeArguments[i].NullableAnnotation == NullableAnnotation.Annotated
                && (
                    parameter.HasNotNullConstraint
                    || parameter.HasReferenceTypeConstraint
                        && parameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.NotAnnotated))
            {
                return true;
            }
        }
        return false;
    }

    private ITypeSymbol? ReadPlainLeafValue(
        SemanticModel model,
        ExpressionSyntax expression,
        CancellationToken cancellationToken)
    {
        if (SymbolExtensions.Unwrap(expression) is not ObjectCreationExpressionSyntax creation
            || model.GetTypeInfo(creation, cancellationToken).Type is not INamedTypeSymbol { IsSealed: true } record
            || !SymbolEqualityComparer.Default.Equals(record.ContainingAssembly, compilation.Assembly)
            || !record.HasAttribute(_symbols.StepAttribute)
            || record.AllInterfaces.Any(item => item.IsDefinition(_symbols.Step))
            || record.InstanceConstructors.Any(constructor =>
                constructor.Parameters.Any(parameter =>
                    parameter.Type.IsDefinition(_symbols.Step)
                    || parameter.Type.AllInterfaces.Any(item => item.IsDefinition(_symbols.Step))
                )
            ))
        {
            return null;
        }

        var methods = record.GetMembers("Execute");
        if (methods.Length != 1
            || methods[0]
                is not IMethodSymbol
                {
                    IsStatic: false,
                    IsGenericMethod: false,
                    ReturnsVoid: false,
                    RefKind: RefKind.None
                } execute)
        {
            return null;
        }

        var value = execute.ReturnType;
        if (ExecutionMethod.TaskKind(value) != ExecutionMethodKind.Sync)
        {
            if (value is not INamedTypeSymbol { TypeArguments.Length: 1 } asyncReturn)
            {
                return null;
            }
            value = asyncReturn.TypeArguments[0];
        }
        return
            !value.IsDefinition(_symbols.Result)
            && !value.IsDefinition(_symbols.Step)
            && !value.AllInterfaces.Any(item => item.IsDefinition(_symbols.Step))
            && CanNameType(value)
            && !SymbolExtensions.HasOpenType(value)
            ? value
            : null;
    }

    internal static bool HasUnboundMethodTypeArguments(IMethodSymbol factory)
        => factory.IsGenericMethod
        && factory.TypeArguments.Any(static type =>
            type is ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method }
        );

    public IEnumerable<IMethodSymbol> FindFactories(
        FactoryReceiverInfo scope,
        string container,
        string name,
        int? arity)
    {
        if (!_hasImports)
        {
            yield break;
        }
        var ns = scope.Namespace;
        var metadata = ns.Length == 0 ? container : $"{ns.Replace("@", "")}.{container}";
        foreach (var type in compilation.GetTypesByMetadataName(metadata))
        {
            if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)
                || scope.Assemblies.Count > 0 && !scope.Assemblies.Contains(type.ContainingAssembly.Identity))
            {
                continue;
            }
            foreach (var method in type.GetMembers(name).OfType<IMethodSymbol>())
            {
                if ((arity is null || method.Arity == arity)
                    && method.IsStatic
                    && method.HasAttribute(_symbols.StepFactoryAttribute)
                    && method.ReturnType is INamedTypeSymbol record
                    && record.Name == name
                    && record.Arity == method.Arity
                    && SymbolEqualityComparer.Default.Equals(record.ContainingNamespace, type.ContainingNamespace)
                    && SymbolEqualityComparer.Default.Equals(record.ContainingAssembly, type.ContainingAssembly)
                    && record.HasAttribute(_symbols.StepContractAttribute)
                    && compilation.IsSymbolAccessibleWithin(method, compilation.Assembly))
                {
                    yield return method;
                }
            }
        }
    }

    public RepairContracts GetRepairContracts(CancellationToken cancellationToken)
        => _hasImports
            ? s_repairContracts.GetValue(compilation, _ => ReadRepairContracts(cancellationToken))
            : RepairContracts.Empty;

    private static readonly ConditionalWeakTable<Compilation, RepairContracts> s_repairContracts = new();

    private RepairContracts ReadRepairContracts(CancellationToken cancellationToken)
    {
        var global = new List<StepContract>();
        var aliasOnly = new List<StepContract>();
        var pending = new Stack<RepairScope>();
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            if (assembly.Modules.Any(static module =>
                    module.ReferencedAssemblies.Any(static reference => reference.Name == "Foam")
                ) && compilation.GetMetadataReference(assembly)?.Properties.Aliases is { } aliases)
            {
                var contracts = aliases.IsDefaultOrEmpty || aliases.Contains("global") ? global : aliasOnly;
                pending.Push(new(assembly.GlobalNamespace, contracts));
            }
        }
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (scope, contracts) = pending.Pop();
            foreach (var child in scope.GetNamespaceMembers())
            {
                pending.Push(new(child, contracts));
            }
            foreach (var factory in scope.GetTypeMembers("Steps", 0))
            {
                foreach (var method in factory.GetMembers().OfType<IMethodSymbol>())
                {
                    if (method.IsStatic
                        && method.HasAttribute(_symbols.StepFactoryAttribute)
                        && method.ReturnType is INamedTypeSymbol record
                        && record.HasAttribute(_symbols.StepContractAttribute)
                        && compilation.IsSymbolAccessibleWithin(method, compilation.Assembly)
                        && ReadFactoryContract(method) is { } contract)
                    {
                        contracts.Add(contract);
                    }
                }
            }
        }
        return new(new(global), new(aliasOnly));
    }

    private readonly record struct RepairScope(INamespaceSymbol Namespace, List<StepContract> Contracts);

    public sealed record RepairContracts(EquatableArray<StepContract> Global, EquatableArray<StepContract> AliasOnly)
    {
        public static RepairContracts Empty { get; } = new(default, default);
    }

    public INamedTypeSymbol? FindInaccessibleError(INamedTypeSymbol step)
    {
        if (SymbolEqualityComparer.Default.Equals(step.ContainingAssembly, compilation.Assembly))
        {
            return null;
        }

        foreach (var attribute in step.GetAttributes())
        {
            if (!attribute.AttributeClass.IsDefinition(_symbols.StepContractAttribute)
                || attribute.ConstructorArguments.Length is not (1 or 5)
                || attribute.ConstructorArguments[0] is not { Kind: TypedConstantKind.Array, IsNull: false } errors)
            {
                continue;
            }

            foreach (var item in errors.Values)
            {
                if (item.Value is ITypeSymbol error
                    && FindInaccessibleType(error) is { } nested)
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private INamedTypeSymbol? FindInaccessibleType(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return FindInaccessibleType(array.ElementType);
        }
        if (type is INamedTypeSymbol named && type.TypeKind != TypeKind.Error)
        {
            if (named.DeclaredAccessibility != Accessibility.Public
                && !compilation.IsSymbolAccessibleWithin(named.OriginalDefinition, compilation.Assembly))
            {
                return named;
            }

            if (named.ContainingType is { } parent
                && FindInaccessibleType(parent) is { } inaccessible)
            {
                return inaccessible;
            }

            foreach (var argument in named.TypeArguments)
            {
                if (FindInaccessibleType(argument) is { } nested)
                {
                    return nested;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the contract of the step that a factory creates. The <paramref name="owner"/> is the step with the call,
    /// which can name its own private types.
    /// </summary>
    public StepContract? ReadFactoryContract(IMethodSymbol method, INamedTypeSymbol? owner = null)
        => ReadContract((INamedTypeSymbol)method.ReturnType, method, owner, out _);

    public (string? Conditions, bool CanName) ReadComposedRequirements(
        INamedTypeSymbol step,
        INamedTypeSymbol owner,
        CancellationToken cancellationToken)
    {
        if (SymbolEqualityComparer.Default.Equals(step.ContainingAssembly, compilation.Assembly)
            || !step.HasAttribute(_symbols.StepContractAttribute)
            || StepRequirement.Read(step, _symbols, cancellationToken) is not { } requirements)
        {
            return default;
        }

        return (
            PlanAnalysisState.DisplayTypes(
                requirements.Select(static requirement => requirement.Condition.ToDisplayString()).Distinct()),
            requirements.All(requirement => CanNameType(requirement.Condition, NameKind.Type, owner)));
    }

    private StepContract? ReadContract(
        INamedTypeSymbol type,
        IMethodSymbol factory,
        INamedTypeSymbol? owner,
        out bool hasUnrepresentableTypes,
        SyntaxNode? site = null)
    {
        hasUnrepresentableTypes = false;
        if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
        {
            return null;
        }

        var attributes = type.GetAttributes();
        AttributeData? data = null;
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeClass.IsDefinition(_symbols.StepContractAttribute))
            {
                if (data is not null)
                {
                    return null;
                }
                data = attribute;
            }
        }
        var step = type.AllInterfaces.FirstOrDefault(i => i.IsDefinition(_symbols.Step));
        if (data is null || step is null || data.ConstructorArguments.Length is not (1 or 5))
        {
            return null;
        }

        var args = data.ConstructorArguments;
        var full = args.Length == 5;
        if (ReadValueName(step.TypeArguments[0], owner) is not { } valueName
            || !CanNameTypes(args[0], NameKind.Error)
            || full && (!CanNameTypes(args[1]) || !CanNameTypes(args[2]))
            || !CanNameConditions(attributes)
            || factory.Parameters.Any(parameter =>
                ReadValueName(parameter.Type, owner) is null || !CanNameConditions(parameter.GetAttributes())
            ))
        {
            hasUnrepresentableTypes = true;
            return null;
        }

        var inputs = new EquatableArray<StepInputInfo>(
            factory.Parameters.Select(parameter => StepInputInspector.CreateInput(parameter, compilation, _symbols)));
        var scope =
            !type.IsGenericType && inputs.Any(static input => input.IsChild) && CanNameType(type)
                ? type.TypeName()
                : null;
        var open = data.NamedArguments.Any(static argument =>
            argument.Key == "HasOpenErrors" && argument.Value.Value is true
        );
        var alias = GetExternAlias(type);
        var named = ReadEnsuredTypeParameters(type, data);
        return new StepContract(type.NamespaceName(), type.Name, type.Arity, valueName, inputs)
        {
            HasOpenErrorContract = open,
            HasUnknownCalleeErrors = open,
            Errors = RuntimeTypes(args[0]),
            ErrorTypes = ReadErrorTypes(data),
            ExternAlias = alias,
            IsReferenced = true,
            ImportedMetadataName = type.ContainingType is null
                ? null
                : type.OriginalDefinition.GetQualifiedMetadataName(),
            ImportedTypeName = type.ContainingType is null ? null : ReadCallType(type, site, alias),
            HasUnresolvedFactoryType = type.ContainingType is not null && HasUnboundMethodTypeArguments(factory),
            OmitTypeArgumentsExample =
                HasUnboundMethodTypeArguments(factory)
                && (
                    factory.TypeParameters.Any(static parameter =>
                        parameter.HasValueTypeConstraint
                        || parameter.HasReferenceTypeConstraint
                        || parameter.HasUnmanagedTypeConstraint
                        || parameter.HasNotNullConstraint
                        || parameter.HasConstructorConstraint
                        || !parameter.ConstraintTypes.IsEmpty
                    )
                    || factory.Parameters.Any(parameter =>
                        parameter.Type is INamedTypeSymbol { Arity: > 1 } named
                        && named.AllInterfaces.Any(i => i.IsDefinition(_symbols.Step))
                    )),
            HasUnknownServices = true,
            HasUncertainChildInputOrder =
                inputs.Any(static input => input.IsChild) && !ForwardsPrimaryConstructorInputs(type, factory),
            ResultType = FlowTypeInspector.Read(compilation, step.TypeArguments[0]),
            Ensures = new((full ? Types(args[1]) : default).Concat(named.Facts)),
            OpenEnsures = named.Open,
            Requires = StepInputInspector.ReadConditions(type, _symbols.RequiresAttribute, compilation, runtime: true),
            ScopeType = scope,
            Resources = full ? RuntimeTypes(args[2]) : default,
            // RuntimeTypes leaves out the types that this project cannot name. No step that it can call needs one.
            Supplies = full ? RuntimeTypes(args[3]) : default,
            PreservesChildValue = full && args[4].Value is true,
            HandledChildErrors = data
                .NamedArguments.FirstOrDefault(static argument => argument.Key == "HandledChildErrors")
                .Value
                is { Kind: TypedConstantKind.Array, IsNull: false } handled
                ? new(
                    handled
                        .Values.Select(static item => item.Value)
                        .OfType<ITypeSymbol>()
                        .Select(item => ErrorTypeInfo.From(item, compilation)))
                : default,
            RecoversChild = data.NamedArguments.Any(static argument =>
                argument.Key == "RecoversChild" && argument.Value.Value is true
            ),
            HasImplicitConversion = type.HasImplicitConversion()
        };
    }

    private (EquatableArray<string> Facts, EquatableArray<string> Open) ReadEnsuredTypeParameters(
        INamedTypeSymbol type,
        AttributeData contract)
        => contract.NamedArguments.FirstOrDefault(static argument => argument.Key == "EnsuresTypeParameters").Value
            is { Kind: TypedConstantKind.Array, IsNull: false } names
            ? OpenConditions.Read(
                names.Values.Select(static name => name.Value).OfType<string>(),
                type.TypeParameters,
                type.TypeArguments,
                compilation,
                skipErrorTypes: true)
            : default;

    private bool ForwardsPrimaryConstructorInputs(INamedTypeSymbol step, IMethodSymbol factory)
    {
        // A matching signature cannot prove what an imported factory passes to the constructor.
        // Foam emits the generated factory body, and Resilience declares forwarding at its factories.
        foreach (var attribute in factory.GetAttributes())
        {
            if (attribute.AttributeClass is not { } type)
            {
                continue;
            }
            if (SymbolEqualityComparer.Default.Equals(type, _symbols.GeneratedCodeAttribute)
                && attribute.ConstructorArguments.Length == 2
                && attribute.ConstructorArguments[0].Value is WellKnownTypes.FactoryGenerator
                && attribute.ConstructorArguments[1].Value is WellKnownTypes.FactoryGeneratorVersion
                && step.HasAttribute(_symbols.StepAttribute))
            {
                return true;
            }
            var producer = factory.ContainingAssembly;
            if (producer.Name == WellKnownTypes.ResilienceAssembly
                && SymbolEqualityComparer.Default.Equals(
                    type,
                    producer.GetTypeByMetadataName(WellKnownTypes.ResilienceForwardingAttribute)))
            {
                return true;
            }
        }
        return false;
    }

    private (IMethodSymbol Factory, IMethodSymbol Constructor)? FindConstructorFactory(INamedTypeSymbol type)
    {
        IMethodSymbol? factory = null;
        foreach (var container in type.ContainingNamespace.GetTypeMembers("Steps", 0))
        {
            foreach (var member in container.GetMembers(type.Name))
            {
                if (member is IMethodSymbol { IsStatic: true } method
                    && SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, type.ContainingAssembly)
                    && SymbolEqualityComparer.Default.Equals(
                        method.ReturnType.OriginalDefinition,
                        type.OriginalDefinition)
                    && method.HasAttribute(_symbols.StepFactoryAttribute))
                {
                    if (factory is not null)
                    {
                        return null;
                    }
                    factory = method.OriginalDefinition;
                }
            }
        }
        if (factory is null
            || factory.Arity != type.Arity
            || factory.IsVararg
            || factory.ReturnType is not INamedTypeSymbol returnType
            || !Enumerable.SequenceEqual<ITypeSymbol>(
                returnType.TypeArguments,
                factory.TypeParameters,
                SymbolEqualityComparer.Default))
        {
            return null;
        }

        // Match before substituting the type arguments, which can make two
        // distinct constructors have otherwise identical parameter lists.
        IMethodSymbol? positional = null;
        foreach (var candidate in returnType.InstanceConstructors)
        {
            if (!MatchesFactory(candidate, factory))
            {
                continue;
            }
            if (positional is not null)
            {
                return null;
            }
            positional = candidate.OriginalDefinition;
        }
        if (positional is null)
        {
            return null;
        }

        if (factory.IsGenericMethod)
        {
            factory = factory.Construct(type.TypeArguments.ToArray());
        }
        if (!SymbolEqualityComparer.Default.Equals(factory.ReturnType, type))
        {
            return null;
        }
        var constructor = type.InstanceConstructors.FirstOrDefault(candidate =>
            SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, positional)
        );
        return constructor is null ? null : (factory, constructor);
    }

    private static bool MatchesFactory(IMethodSymbol constructor, IMethodSymbol factory)
    {
        if (constructor.IsVararg || constructor.Parameters.Length != factory.Parameters.Length)
        {
            return false;
        }

        for (var i = 0; i < constructor.Parameters.Length; i++)
        {
            var parameter = constructor.Parameters[i];
            var input = factory.Parameters[i];
            // Factory inputs get a default only if the constructor exposes a value for it.
            if (parameter.RefKind != RefKind.None
                || input.RefKind != RefKind.None
                || parameter.IsParams
                || input.IsParams
                || !SymbolEqualityComparer.Default.Equals(parameter.Type, input.Type)
                || CSharpIdentifier.GetParameterName(parameter.Name) != CSharpIdentifier.Escape(input.Name)
                || parameter.HasExplicitDefaultValue != input.IsOptional
                || parameter.HasExplicitDefaultValue != input.HasExplicitDefaultValue
                || parameter.HasExplicitDefaultValue
                    && !Equals(parameter.ExplicitDefaultValue, input.ExplicitDefaultValue))
            {
                return false;
            }
        }
        return true;
    }

    private bool CanNameTypes(TypedConstant value, NameKind kind = NameKind.Type)
        => value.Kind != TypedConstantKind.Array
        || value.IsNull
        || value.Values.All(item => item.Value is not ITypeSymbol type || CanNameType(type, kind));

    private bool CanNameConditions(ImmutableArray<AttributeData> attributes)
    {
        foreach (var attribute in attributes)
        {
            var type = attribute.AttributeClass;
            if ((type.IsDefinition(_symbols.RequiresAttribute) || type.IsDefinition(_symbols.EnsuringAttributes))
                && !CanNameType(type!.TypeArguments[0]))
            {
                return false;
            }
        }
        return true;
    }

    private string? ReadValueName(ITypeSymbol type, INamedTypeSymbol? within = null)
        => CanNameType(type, NameKind.Type, within) ? GeneratedTypeNames.For(compilation).Format(type) : null;

    private string ReadCallType(ITypeSymbol type, SyntaxNode? site, string? alias)
    {
        if (site is not null
            && GeneratedTypeNames.For(compilation).Write(type, out _, out var aliases) is { } name)
        {
            var prefix =
                alias is not null
                && type.ContainingAssembly is { } assembly
                && aliases?.TryGetValue(assembly, out var authored) == true
                    ? CSharpIdentifier.Escape(authored) + "::"
                    : null;
            return prefix is not null && name.StartsWith(prefix, StringComparison.Ordinal)
                ? "global::" + name.Substring(prefix.Length)
                : name;
        }
        return type.TypeName();
    }

    private bool CanNameNamedType(INamedTypeSymbol type, NameKind kind, INamedTypeSymbol? within)
    {
        var definition = (type.TupleUnderlyingType ?? type).OriginalDefinition;
        if (!_globalTypes.TryGetValue(definition, out var nameable))
        {
            nameable =
                HasGlobalName(definition) && compilation.IsSymbolAccessibleWithin(definition, compilation.Assembly);
            _globalTypes.TryAdd(definition, nameable);
        }
        if (!nameable && within is not null)
        {
            // Authored errors are emitted inside the owning step, not at assembly scope.
            nameable = HasGlobalName(definition) && compilation.IsSymbolAccessibleWithin(definition, within);
        }
        var alias =
            !nameable
            && GeneratedTypeNames.For(compilation).HasReferenceAliases
            && GeneratedTypeNames.For(compilation).AliasFor(definition.ContainingAssembly) is not null
            && compilation.IsSymbolAccessibleWithin(definition, (ISymbol?)within ?? compilation.Assembly);
        if ((!nameable && !alias)
            || definition.IsFileLocal
            // Roslyn does not report a type of a referenced assembly as file-local. Its metadata name is
            // '<File>F0__Name'.
            || definition.MetadataName.StartsWith("<", StringComparison.Ordinal)
            || type.ContainingType is { } parent && !CanNameNamedType(parent, kind, within))
        {
            return false;
        }
        foreach (var argument in type.TypeArguments)
        {
            if (!CanNameType(argument, kind, within))
            {
                return false;
            }
        }
        return kind != NameKind.Error || alias || CanNameErrorDefinition(type, definition);
    }

    private bool HasGlobalName(INamedTypeSymbol definition)
        => SymbolEqualityComparer.Default.Equals(
            definition,
            _symbols.FindVisibleType(definition.GetQualifiedMetadataName()));

    private bool CanNameErrorDefinition(INamedTypeSymbol type, INamedTypeSymbol definition)
    {
        var cache = LazyInitializer.EnsureInitialized(
            ref _globalErrorTypes,
            static () => new ConcurrentDictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default))!;
        if (cache.TryGetValue(type, out var nameable))
        {
            return nameable;
        }

        nameable =
            SymbolEqualityComparer.Default.Equals(definition.ContainingAssembly, compilation.Assembly)
            || !HasNamespaceCollision(definition);
        cache.TryAdd(type, nameable);
        return nameable;
    }

    private bool HasNamespaceCollision(INamedTypeSymbol definition)
    {
        var outer = definition;
        while (outer.ContainingType is { } parent)
        {
            outer = parent;
        }

        return HasNamespaceCollision(outer.ContainingNamespace, out var scope)
            || outer.Arity == 0 && scope!.GetMembers(outer.Name).Any(static member => member is INamespaceSymbol);
    }

    private bool HasNamespaceCollision(INamespaceSymbol path, out INamespaceSymbol? scope)
    {
        if (path.IsGlobalNamespace)
        {
            scope = compilation.GlobalNamespace;
            return false;
        }

        // A single-module namespace can retain its original parent even in the merged namespace tree.
        var collision = HasNamespaceCollision(path.ContainingNamespace, out var parent);
        scope = null;
        if (parent is not null)
        {
            foreach (var member in parent.GetMembers(path.Name))
            {
                if (member is INamespaceSymbol child)
                {
                    scope = child;
                }
                else if (member is INamedTypeSymbol { Arity: 0, IsFileLocal: false })
                {
                    collision = true;
                }
            }
        }
        return collision || scope is null;
    }

    private EquatableArray<string> Types(TypedConstant value)
        => value.Kind != TypedConstantKind.Array || value.IsNull
            ? default
            : new(
                value
                    .Values.Where(static item => item.Value is ITypeSymbol)
                    .Select(item => GeneratedTypeNames.For(compilation).Format((ITypeSymbol)item.Value!)));

    /// <summary>
    /// Reads the declared errors of a step from its <c>[StepContract]</c> attribute, without those that generated code
    /// of this project cannot name.
    /// </summary>
    public EquatableArray<ErrorTypeInfo> ReadErrorTypes(AttributeData contract)
    {
        var bounds = contract
            .NamedArguments.FirstOrDefault(static argument => argument.Key == "RuntimeTagBounds")
            .Value;
        var boundEntries = bounds.Kind == TypedConstantKind.Array && !bounds.IsNull ? bounds.Values : [];
        return new(
            ReadDeclaredErrors(contract)
                .Where(CanNameErrorType)
                .Select(item =>
                {
                    var isBound = boundEntries.Any(bound =>
                        bound.Value is ITypeSymbol { TypeKind: not TypeKind.Error } boundType
                        && SymbolEqualityComparer.Default.Equals(boundType, item)
                    );
                    var error = ErrorTypeInfo.From(item, compilation);
                    return isBound ? error with { IsRuntimeTagBound = true } : error;
                }));
    }

    /// <summary>
    /// Reads all errors that a <c>[StepContract]</c> attribute declares.
    /// </summary>
    public static IEnumerable<ITypeSymbol> ReadDeclaredErrors(AttributeData contract)
        => contract.ConstructorArguments.FirstOrDefault() is { Kind: TypedConstantKind.Array, IsNull: false } errors
            ? errors.Values.Select(static item => item.Value).OfType<ITypeSymbol>()
            : [];

    private EquatableArray<string> RuntimeTypes(TypedConstant value)
        => value.Kind != TypedConstantKind.Array || value.IsNull
            ? default
            : new(
                value
                    .Values.Where(item => item.Value is ITypeSymbol type && CanNameType(type))
                    .Select(item =>
                        GeneratedTypeNames.For(compilation).Format((ITypeSymbol)item.Value!, runtime: true)
                    ));

    public static ImportedStepContracts For(Compilation compilation)
        => s_cache.GetValue(compilation, static c => new(c));
}
