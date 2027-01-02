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
    private readonly ConcurrentDictionary<INamedTypeSymbol, IAssemblySymbol?> _conditionNameCollisions = new(
        SymbolEqualityComparer.Default);
    private ConcurrentDictionary<INamedTypeSymbol, bool>? _globalErrorTypes;
    private readonly ConcurrentDictionary<string, bool> _sourceSteps = new(StringComparer.Ordinal);
    private readonly Dictionary<IAssemblySymbol, ILookup<ITypeSymbol, IMethodSymbol>> _guardedFactories =
    [
        with(SymbolEqualityComparer.Default)
    ];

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

    public bool CanNameCondition(ITypeSymbol type, INamedTypeSymbol? owner)
        => FindConditionNameCollision(type) is null
        && (
            CanNameType(type)
            || owner is { ContainingType: not null }
                && CanNameType(type, NameKind.Type, owner)
                && PrivateConditionScopes.IsVisibleInside(type, owner, compilation));

    private string? FindUnresolvedCondition(ITypeSymbol type, IAssemblySymbol contractAssembly)
    {
        if (type.TypeKind == TypeKind.Error)
        {
            var missing =
                type.ContainingAssembly is { } assembly
                && !SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly)
                && compilation.GetMetadataReference(assembly) is null
                    ? assembly.Name
                    : null;
            return string.Format(
                missing is null
                    ? AnalyzerResources.ImportedStepContracts_UnresolvedContractCondition
                    : AnalyzerResources.ImportedStepContracts_UnresolvedCondition,
                type.ToDisplayString(),
                missing ?? contractAssembly.Name);
        }
        if (type is IArrayTypeSymbol array)
        {
            return FindUnresolvedCondition(array.ElementType, contractAssembly);
        }
        if (type is INamedTypeSymbol named)
        {
            for (var part = named; part is not null; part = part.ContainingType)
            {
                foreach (var argument in part.TypeArguments)
                {
                    if (FindUnresolvedCondition(argument, contractAssembly) is { } message)
                    {
                        return message;
                    }
                }
            }
        }
        return null;
    }

    public (string Message, bool InSource)? FindConditionNameCollision(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return FindConditionNameCollision(array.ElementType);
        }
        if (type is not INamedTypeSymbol { TypeKind: not TypeKind.Error } named)
        {
            return null;
        }
        named = named.TupleUnderlyingType ?? named;
        var imported = !SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, compilation.Assembly);
        var visible = imported && compilation.IsSymbolAccessibleWithin(named.OriginalDefinition, compilation.Assembly);
        for (var part = named; part is not null; part = part.ContainingType)
        {
            var other =
                imported && (visible || SymbolEqualityComparer.Default.Equals(part, named))
                    ? _conditionNameCollisions.GetOrAdd(part.OriginalDefinition, FindConflictingAssembly)
                    : null;
            string? message = null;
            if (other is null
                && visible
                && named.ContainingType is not null
                && part is { Arity: 0, ContainingType: null }
                && GeneratedTypeNames.For(compilation).AliasFor(part.ContainingAssembly) is null)
            {
                other = compilation
                    .GetCompilationNamespace(part.ContainingNamespace)
                    ?.GetMembers(part.Name)
                    .OfType<INamespaceSymbol>()
                    .SelectMany(static scope => scope.ConstituentNamespaces)
                    .FirstOrDefault()
                    ?.ContainingAssembly;
                message = AnalyzerResources.ImportedStepContracts_ConditionNamespaceCollision;
            }
            if (other is not null)
            {
                return (
                    string.Format(
                        message ?? AnalyzerResources.ImportedStepContracts_ConditionNameCollision,
                        part.ToDisplayString(),
                        part.ContainingAssembly.Name,
                        other.Name),
                    SymbolEqualityComparer.Default.Equals(other, compilation.Assembly));
            }
            foreach (var argument in part.TypeArguments)
            {
                if (FindConditionNameCollision(argument) is { } collision)
                {
                    return collision;
                }
            }
        }
        return null;
    }

    private IAssemblySymbol? FindConflictingAssembly(INamedTypeSymbol type)
    {
        var names = GeneratedTypeNames.For(compilation);
        var alias = GetAlias(type);
        // The hidden side must still reject when read from a contract. Only the visible side can ignore it.
        var visible = compilation.IsSymbolAccessibleWithin(type, compilation.Assembly);
        // A nested type and a type in a namespace can have the same C# spelling.
        var name = type.GetQualifiedMetadataName().Replace('+', '.');
        IAssemblySymbol? conflict = null;
        while (true)
        {
            if (alias is null && compilation.Assembly.GetTypeByMetadataName(name) is not null)
            {
                return compilation.Assembly;
            }
            conflict ??= compilation.SourceModule.ReferencedAssemblySymbols.FirstOrDefault(assembly =>
                !SymbolEqualityComparer.Default.Equals(assembly, type.ContainingAssembly)
                && assembly.GetTypeByMetadataName(name) is { } other
                && GetAlias(other) == alias
                && (!visible || compilation.IsSymbolAccessibleWithin(other, compilation.Assembly))
            );
            var separator = name.LastIndexOf('.');
            if (separator < 0)
            {
                return conflict;
            }
            name = name.Substring(0, separator) + "+" + name.Substring(separator + 1);
        }

        string? GetAlias(INamedTypeSymbol candidate)
            => names.HasReferenceAliases && candidate.SpecialType == SpecialType.None
                ? names.AliasFor(candidate.ContainingAssembly)
                : null;
    }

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
        if (!_hasImports)
        {
            return null;
        }

        var factory = FindConstructorFactory(type, _symbols);
        var constructor = type.ContainingType is null ? FindGeneratedConstructor(type, _symbols) : factory?.Constructor;
        return constructor is not null && ReadFactoryContract(factory?.Factory ?? constructor, owner) is { } contract
            ? (constructor, contract)
            : null;
    }

    public StepContract? ReadHandwrittenConstructor(
        IMethodSymbol constructor,
        INamedTypeSymbol owner,
        ObjectCreationExpressionSyntax? creation,
        CancellationToken cancellationToken,
        out (string Reason, string? Factory)? rejection)
    {
        var type = constructor.ContainingType;
        if (constructor.IsVararg)
        {
            rejection = (AnalyzerResources.ImportedStepContracts_ReadHandwrittenConstructor_VariableArguments, null);
            return null;
        }
        if (constructor.Parameters.FirstOrDefault(static parameter => parameter.RefKind != RefKind.None) is
            { } reference)
        {
            rejection = (
                string.Format(
                    AnalyzerResources.ImportedStepContracts_ReadHandwrittenConstructor_ReferenceParameter,
                    reference.Name),
                null);
            return null;
        }
        if (constructor.Parameters.FirstOrDefault(static parameter => parameter.IsParams) is { } variadic)
        {
            rejection = (
                string.Format(
                    AnalyzerResources.ImportedStepContracts_ReadHandwrittenConstructor_ParamsParameter,
                    variadic.Name),
                null);
            return null;
        }
        if (constructor.Parameters.Count(parameter => parameter.Type.IsDefinition(_symbols.Step)) > 1)
        {
            rejection = (
                AnalyzerResources.ImportedStepContracts_ReadHandwrittenConstructor_MultipleStepParameters,
                null);
            return null;
        }
        if (constructor
                .Parameters.Select(parameter => CSharpIdentifier.GetParameterName(parameter.Name))
                .Distinct(StringComparer.Ordinal)
                .Count() != constructor.Parameters.Length)
        {
            rejection = (
                AnalyzerResources.ImportedStepContracts_ReadHandwrittenConstructor_ParameterNameCollision,
                null);
            return null;
        }

        // A generated type can also change the return type of an argument's own overload.
        if (type.InstanceConstructors.Any(other =>
            !StepConstructorInspector.IsSameConstructor(other, constructor)
            && compilation.IsSymbolAccessibleWithin(other, owner)
            && !(type.IsValueType && other.IsImplicitlyDeclared && other.Parameters.IsEmpty)
            && !(type.IsRecord && !type.IsValueType && other.Parameters.Length == 1
                && other.Parameters[0].RefKind == RefKind.None
                && SymbolEqualityComparer.Default.Equals(other.Parameters[0].Type, type))))
        {
            rejection = (
                AnalyzerResources.ImportedStepContracts_ReadHandwrittenConstructor_OtherAccessibleConstructor,
                null);
            return null;
        }

        var primary = FindDeconstructedConstructor(type.OriginalDefinition);
        if ((primary is null || !StepConstructorInspector.IsSameConstructor(primary, constructor))
            && type.InstanceConstructors.Any(other =>
                (primary is not null || !StepConstructorInspector.IsSameConstructor(other, constructor))
                && HasInputRequirements(other, type.TypeParameters)
            ))
        {
            rejection = (
                AnalyzerResources.ImportedStepContracts_ReadHandwrittenConstructor_OtherConstructorRequirements,
                null);
            return null;
        }

        if (FindGuardedFactories(type, cancellationToken)
                .FirstOrDefault(factory => !CarriesFactoryRequirements(constructor, factory)) is
            { } guarded)
        {
            var declaring = guarded.ContainingType;
            var container = declaring.IsExtension ? declaring.ContainingType : declaring;
            var name = $"{container}.{guarded.Name}";
            rejection = (
                string.Format(
                    AnalyzerResources.ImportedStepContracts_ReadHandwrittenConstructor_FactoryRequirements,
                    name),
                name);
            return null;
        }

        rejection = null;
        return ReadContract(type, constructor, owner, out _, creation);
    }

    public IEnumerable<IMethodSymbol> FindGuardedFactories(INamedTypeSymbol step, CancellationToken cancellationToken)
    {
        var assembly = step.ContainingAssembly;
        lock (_guardedFactories)
        {
            if (!_guardedFactories.TryGetValue(assembly, out var factories))
            {
                factories =
                    ReadGuardedFactories(assembly.GlobalNamespace, cancellationToken)
                        .ToLookup<IMethodSymbol, ITypeSymbol>(
                            static method => method.ReturnType.OriginalDefinition,
                            SymbolEqualityComparer.Default);
                _guardedFactories.Add(assembly, factories);
            }
            return factories[step.OriginalDefinition];
        }
    }

    private IEnumerable<IMethodSymbol> ReadGuardedFactories(
        INamespaceOrTypeSymbol scope,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var member in scope.GetMembers())
        {
            if (member is INamespaceOrTypeSymbol child)
            {
                foreach (var method in ReadGuardedFactories(child, cancellationToken))
                {
                    yield return method;
                }
            }
            else if (member is IMethodSymbol { Parameters.IsEmpty: false, ReturnType: INamedTypeSymbol } method
                && method.HasAttribute(_symbols.StepFactoryAttribute)
                && compilation.IsSymbolAccessibleWithin(method, compilation.Assembly)
                && method.Parameters.Any(parameter => ReadRequirements(parameter, method).Any()))
            {
                yield return method;
            }
        }
    }

    private bool CarriesFactoryRequirements(IMethodSymbol constructor, IMethodSymbol factory)
    {
        // Use the factory's type arguments to compare corresponding inputs and open condition names.
        var projected = ((INamedTypeSymbol)factory.ReturnType).InstanceConstructors.FirstOrDefault(candidate =>
            StepConstructorInspector.IsSameConstructor(constructor, candidate)
        );
        if (projected is null || !MatchesInputs(projected, factory))
        {
            return false;
        }

        for (var index = 0; index < factory.Parameters.Length; index++)
        {
            foreach (var condition in ReadRequirements(factory.Parameters[index], factory))
            {
                var input = condition is ITypeParameterSymbol ? projected : constructor;
                if (condition is null
                    || !ReadRequirements(input.Parameters[index], input)
                        .Contains(condition, SymbolEqualityComparer.Default))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private IEnumerable<ITypeSymbol?> ReadRequirements(IParameterSymbol parameter, IMethodSymbol owner)
    {
        foreach (var attribute in parameter.GetAttributes())
        {
            if (attribute.AttributeClass.IsDefinition(_symbols.RequiresAttribute))
            {
                yield return attribute.AttributeClass!.TypeArguments[0];
            }
            else if (attribute.AttributeClass.IsDefinition(_symbols.RequiresNameAttribute))
            {
                // Keep unresolved requirements so they cannot be dropped by calling the constructor.
                yield return OpenConditions.ReadName(attribute) is { } name
                    ? OpenConditions.FindArgument(owner, name)
                    : null;
            }
        }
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
        var chosenDefinition = chosen?.OriginalDefinition;
        IMethodSymbol? factory = null;
        HashSet<IMethodSymbol>? matches = null;
        foreach (var ns in namespaces)
        {
            foreach (var candidate in FindFactories(ns, name, arity))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (chosenDefinition is not null
                    && MapFactoryMember(chosenDefinition, candidate) is null)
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
        var selected = info.Symbol is IMethodSymbol bound
            ? MapFactoryMember(bound, factory)
            : info
                .CandidateSymbols.OfType<IMethodSymbol>()
                .Select(candidate => MapFactoryMember(candidate, factory))
                .FirstOrDefault(static candidate => candidate is not null);
        // The types of the plain arguments are checked with the linked plan. Only a wrapper takes one from its child.
        var isWrapper = factory.Parameters.Any(parameter => parameter.Type.IsDefinition(_symbols.Step));
        if (selected is not null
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
        factory = context.Substitute(inferred ?? factory);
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

    private static IMethodSymbol? MapFactoryMember(IMethodSymbol bound, IMethodSymbol factory)
    {
        var definition = factory.OriginalDefinition;
        var selected = bound.OriginalDefinition;
        if (SymbolEqualityComparer.Default.Equals(selected, definition))
        {
            return bound;
        }

        // A static import binds to the lowered method, not the member of the extension block.
        if (!SymbolEqualityComparer.Default.Equals(
                definition.AssociatedExtensionImplementation?.OriginalDefinition,
                selected))
        {
            return null;
        }

        return bound.IsDefinition
            ? definition
            : definition.Construct(bound.TypeArguments, bound.TypeArgumentNullableAnnotations);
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
        var bound =
            model.GetSpeculativeSymbolInfo(call.SpanStart, invocation, SpeculativeBindingOption.BindAsExpression).Symbol
            as IMethodSymbol;
        return bound is not null
            && MapFactoryMember(bound, factory) is { } inferred
            && !HasUnboundMethodTypeArguments(inferred)
            && inferred.TypeArguments.All(type => CanNameType(type, NameKind.Type, context.Type))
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

    public IEnumerable<IMethodSymbol> FindFactories(FactoryReceiverInfo scope, string name, int? arity)
    {
        if (!_hasImports || scope.ImportedFactory is not { } metadata)
        {
            yield break;
        }
        foreach (var type in compilation.GetTypesByMetadataName(metadata))
        {
            if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)
                || scope.Assemblies.Count > 0 && !scope.Assemblies.Contains(type.ContainingAssembly.Identity))
            {
                continue;
            }
            foreach (var method in ReadFactoryMembers(type, name))
            {
                if ((arity is null || method.Arity == arity)
                    && method.ReturnType.ContainingType?.GetStepPath() == scope.Namespace
                    && IsFactoryOfGroupedStep(method, type))
                {
                    yield return method;
                }
            }
        }
    }

    public IEnumerable<IMethodSymbol> FindExtensionFactories(INamespaceSymbol scope, string name, int? arity)
    {
        if (!_hasImports)
        {
            yield break;
        }

        var containers = _chainedFactories.GetOrAdd(
            scope,
            ns =>
                ns.GetTypeMembers()
                    .Where(type =>
                        IsChainedFactoryContainer(type)
                        && !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)
                    )
                    .ToImmutableArray());
        foreach (var container in containers)
        {
            foreach (var method in container.GetMembers(name).OfType<IMethodSymbol>())
            {
                if ((arity is null || arity == method.Arity)
                    && method.IsExtensionMethod
                    && method.ReturnType is INamedTypeSymbol record
                    && record.Name == method.Name
                    && (!record.HasAttribute(_symbols.StepAttribute)
                        || record.GetStepGroup() is not { } group || group.ChainClass == container.Name)
                    && IsImportedFactory(method, record, container))
                {
                    yield return method;
                }
            }
        }
    }

    private readonly ConcurrentDictionary<INamespaceSymbol, ImmutableArray<INamedTypeSymbol>> _chainedFactories = new(
        SymbolEqualityComparer.Default);

    public static bool IsChainedFactoryContainer(INamedTypeSymbol container)
        => container is { IsStatic: true, Arity: 0, ContainingType: null }
            && container.Name.EndsWith("StepExtensions", StringComparison.Ordinal);

    public IEnumerable<INamedTypeSymbol> FindImportedGroups(INamedTypeSymbol container)
        => ReadFactoryMembers(container, name: null)
            .Where(method => IsFactoryOfGroupedStep(method, container))
            .Select(static method => method.ReturnType.ContainingType)
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default);

    private bool IsFactoryOfGroupedStep(IMethodSymbol method, INamedTypeSymbol container)
        => method.ReturnType is INamedTypeSymbol record
            && record.Name == method.Name
            && record.GetStepGroup()?.FactoryClass == container.Name
            && IsImportedFactory(method, record, container);

    private bool IsImportedFactory(IMethodSymbol method, INamedTypeSymbol record, INamedTypeSymbol container)
        => method.IsStatic
            && (record.Arity == method.Arity || record.Arity > 0 && !record.HasAttribute(_symbols.StepAttribute))
            && method.HasAttribute(_symbols.StepFactoryAttribute)
            && record.HasAttribute(_symbols.StepContractAttribute)
            && SymbolEqualityComparer.Default.Equals(record.ContainingNamespace, container.ContainingNamespace)
            && SymbolEqualityComparer.Default.Equals(record.ContainingAssembly, container.ContainingAssembly)
            && compilation.IsSymbolAccessibleWithin(method, compilation.Assembly);

    private static IEnumerable<IMethodSymbol> ReadFactoryMembers(INamedTypeSymbol container, string? name)
        => container.GetTypeMembers()
            .Where(static type => type.IsExtension)
            .SelectMany(type => name is null ? type.GetMembers() : type.GetMembers(name))
            .OfType<IMethodSymbol>();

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
            foreach (var type in scope.GetTypeMembers())
            {
                if (type is { IsStatic: true, Arity: 0 }
                    && type.Name.EndsWith("Extensions", StringComparison.Ordinal))
                {
                    foreach (var method in ReadFactoryMembers(type, name: null))
                    {
                        if (IsFactoryOfGroupedStep(method, type)
                            && ReadFactoryContract(method) is { IsInvalid: false } grouped)
                        {
                            contracts.Add(grouped);
                        }
                    }
                }
                else if (type.HasAttribute(_symbols.StepContractAttribute)
                    && FindGeneratedConstructor(type, _symbols) is { } constructor
                    && compilation.IsSymbolAccessibleWithin(constructor, compilation.Assembly)
                    && ReadFactoryContract(constructor) is { IsInvalid: false } topLevel)
                {
                    contracts.Add(topLevel);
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
    /// Reads the contract of a step created by a factory or positional constructor.
    /// The <paramref name="owner"/> is the step with the call, which can name its own private types.
    /// </summary>
    public StepContract? ReadFactoryContract(IMethodSymbol method, INamedTypeSymbol? owner = null)
        => ReadContract(
            method.MethodKind == MethodKind.Constructor ? method.ContainingType : (INamedTypeSymbol)method.ReturnType,
            method,
            owner,
            out _);

    public (
        string? Conditions,
        bool ReportMissingInput,
        bool OnResult,
        bool HasLocalHandwrittenResult) ReadComposedRequirements(
        INamedTypeSymbol step,
        INamedTypeSymbol owner,
        CancellationToken cancellationToken,
        bool inheritedOnly)
    {
        var contractType = inheritedOnly ? step.BaseType : step;
        if (StepRequirement.Read(contractType, compilation, _symbols, cancellationToken) is not { } requirements)
        {
            return default;
        }

        if (requirements.Exists(static requirement => requirement.OnResult))
        {
            return (
                GuardedStepUse.FormatRequirements(requirements),
                ReportMissingInput: false,
                OnResult: true,
                HasLocalHandwrittenResult: requirements.Exists(static item => item.IsLocalHandwrittenResult));
        }

        if (!inheritedOnly
            && (
                SymbolEqualityComparer.Default.Equals(step.ContainingAssembly, compilation.Assembly)
                || !step.HasAttribute(_symbols.StepContractAttribute))
            && StepRequirement.Read(step.BaseType, compilation, _symbols, cancellationToken) is null)
        {
            return default;
        }

        var conditions = PlanAnalysisState.DisplayTypes(
            requirements.Select(static requirement => requirement.Condition.ToDisplayString()).Distinct());
        return (
            $"'{conditions}'",
            requirements.All(requirement => CanNameType(requirement.Condition, NameKind.Type, owner)),
            OnResult: false,
            HasLocalHandwrittenResult: false);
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

        var attributes = type.OriginalDefinition.GetAttributes();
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
        var requiredResult = data
            .NamedArguments.FirstOrDefault(static argument => argument.Key == "RequiresResult")
            .Value;
        var declared = type.HasAttribute(_symbols.StepAttribute);
        var grouped = declared && type.ContainingType is not null;
        var stepNamespace = grouped ? type.GetStepIdentity().Namespace : type.NamespaceName();
        var positional =
            declared && !grouped ? FindGeneratedConstructor(type, _symbols) : FindDeconstructedConstructor(type);
        var canonical = grouped ? FindConstructorFactory(type, _symbols, positional) : null;
        var constructor = canonical?.Constructor ?? positional;
        var direct = factory.MethodKind == MethodKind.Constructor;
        var canonicalInputs =
            canonical?.Factory
            ?? (
                declared && !grouped && direct && SymbolEqualityComparer.Default.Equals(factory, positional)
                    ? positional
                    : null);
        var matched =
            direct ? factory
            : constructor is not null && MatchesInputs(constructor, factory) ? constructor : null;
        if (matched is null
            && (
                (
                    !declared || constructor is null
                        ? type.InstanceConstructors.Any(candidate =>
                            HasInputRequirements(candidate, type.TypeParameters)
                        )
                        : HasInputRequirements(constructor, type.TypeParameters))
                || canonical is { Factory: var guard } && HasInputRequirements(guard, guard.TypeParameters)
                || !declared && HasInputRequirements(factory, factory.TypeParameters)))
        {
            return null;
        }

        var definition = direct ? type.OriginalDefinition : (INamedTypeSymbol)factory.OriginalDefinition.ReturnType;
        var forwardsValidatedInputs =
            canonicalInputs is not null
            && (
                SymbolEqualityComparer.Default.Equals(canonicalInputs.OriginalDefinition, factory.OriginalDefinition)
                || grouped && IsChainedFactoryOf(type, factory) && IsGeneratedFactory(factory, _symbols));
        // Read declaration errors before filling in the caller's type arguments.
        string? unresolved = null;
        if (full)
        {
            foreach (var condition in ReadTypes(args[1]).Concat(ReadTypes(args[2])).Concat(ReadTypes(args[3])))
            {
                CheckDefinition(condition);
            }
        }
        foreach (var condition in ReadTypes(requiredResult))
        {
            CheckDefinition(condition);
        }
        foreach (var item in StepScopeRequirements.Read(definition, _symbols))
        {
            CheckDefinition(item.Attribute.AttributeClass!.TypeArguments[0]);
        }
        ReadEnsuredTypeParameters(definition, data, CheckDefinition);
        CheckParameterDefinitions(factory.OriginalDefinition, guarantees: !declared && !direct);
        if (matched is not null)
        {
            CheckParameterDefinitions(matched.OriginalDefinition, guarantees: false);
            CheckParameterDefinitions(canonicalInputs?.OriginalDefinition, guarantees: forwardsValidatedInputs);
        }
        if (unresolved is not null)
        {
            return Reject(unresolved, step.TypeArguments[0].TypeName());
        }

        var conditionCollision = full
            ? ReadTypes(args[1])
                .Concat(ReadTypes(args[2]))
                .Select(condition => FindConditionNameCollision(condition)?.Message)
                .FirstOrDefault(static message => message is not null)
            : null;
        if (ReadValueName(step.TypeArguments[0], owner) is not { } valueName
            || !CanNameTypes(args[0], NameKind.Error)
            || full && conditionCollision is null && (!declared && !CanNameTypes(args[1]) || !CanNameTypes(args[2]))
            || factory.Parameters.Any(parameter => ReadValueName(parameter.Type, owner) is null)
            || !declared
                && !direct
                && factory.Parameters.Any(parameter =>
                    !CanNameGuarantees(parameter.GetAttributes(), ref conditionCollision)
                ))
        {
            hasUnrepresentableTypes = true;
            return null;
        }

        HashSet<(string Fact, string Scope)>? privateConditions = null;
        HashSet<(string Fact, string Scope)>? callerPrivateConditions = null;
        var hasUnresolvedRecordRequirements = false;
        var inputs = new EquatableArray<StepInputInfo>(
            factory.Parameters.Select(
                (parameter, index) =>
                {
                    var input = ReadInput(parameter);
                    TrackInputRequirements(parameter);
                    EquatableArray<string> required = default;
                    EquatableArray<string> openRequired = default;
                    StepInputInfo? canonicalInput = null;
                    if (matched is not null)
                    {
                        var recordInput = matched.Parameters[index];
                        TrackInputRequirements(recordInput);
                        if (declared)
                        {
                            var record = ReadInput(recordInput);
                            required = record.Requires;
                            openRequired = record.OpenRequires;
                        }
                        else
                        {
                            var (namedRequired, unresolved) = OpenConditions.Read(
                                recordInput.ContainingSymbol,
                                recordInput.GetAttributes(),
                                _symbols.RequiresNameAttribute,
                                compilation,
                                writeFact: ReadNamedCondition);
                            hasUnresolvedRecordRequirements |= unresolved.Count != 0;
                            required = new(
                                StepInputInspector
                                    .ReadConditions(recordInput, _symbols.RequiresAttribute, compilation)
                                    .Concat(namedRequired));
                        }
                        if (canonicalInputs is not null)
                        {
                            var canonicalParameter = canonicalInputs.Parameters[index];
                            TrackInputRequirements(canonicalParameter);
                            canonicalInput = ReadInput(canonicalParameter);
                            if (forwardsValidatedInputs)
                            {
                                canonicalInput = ReadPrivateGuarantees(
                                    type,
                                    canonicalParameter,
                                    canonicalInput,
                                    Track,
                                    ReadNamedCondition);
                            }
                        }
                    }
                    var guarantees =
                        forwardsValidatedInputs ? canonicalInput
                        : !declared && !direct ? input : null;
                    return input with
                    {
                        Requires = new(
                            input
                                .Requires.Concat(required)
                                .Concat(canonicalInput?.Requires ?? default)
                                .Distinct(StringComparer.Ordinal)),
                        OpenRequires = new(
                            input
                                .OpenRequires.Concat(
                                    openRequired.Where(name =>
                                        type.TypeParameters.Any(parameter => parameter.Name == name)
                                    ))
                                .Concat(canonicalInput?.OpenRequires ?? default)
                                .Distinct(StringComparer.Ordinal)),
                        Ensures = guarantees?.Ensures ?? default,
                        OpenEnsures = guarantees?.OpenEnsures ?? default,
                        AnswerProofs = guarantees?.AnswerProofs ?? default
                    };
                }));
        if (hasUnresolvedRecordRequirements)
        {
            // An open record parameter name can refer to a different type in the factory.
            return null;
        }

        var scope =
            !type.IsGenericType && inputs.Any(static input => input.IsChild) && CanNameType(type)
                ? GeneratedTypeNames.For(compilation).Format(type, runtime: true)
                : null;
        var open = data.NamedArguments.Any(static argument =>
            argument.Key == "HasOpenErrors" && argument.Value.Value is true
        );
        var alias = GetExternAlias(type);
        var named = ReadEnsuredTypeParameters(type, data, ReadNamedCondition);
        var requires = new EquatableArray<string>(
            StepScopeRequirements
                .Read(type, _symbols)
                .Select(item =>
                {
                    var condition = item.Attribute.AttributeClass!.TypeArguments[0];
                    var fact = GeneratedTypeNames.For(compilation).Format(condition, runtime: true);
                    Track(condition, fact);
                    return fact;
                }));
        if (full)
        {
            foreach (var condition in ReadTypes(args[1]))
            {
                Track(condition, GeneratedTypeNames.For(compilation).Format(condition));
            }
        }
        foreach (var condition in ReadTypes(requiredResult))
        {
            Track(condition, GeneratedTypeNames.For(compilation).Format(condition));
        }
        string? ambiguousSupply = null;
        var supplies = full
            ? new EquatableArray<string>(ReadTypes(args[3]).Where(CanReadSupply).Select(ReadSupply))
            : default;
        if (scope is not null && FindConditionNameCollision(type) is not null)
        {
            scope = null;
        }
        if (conditionCollision is not null)
        {
            return Reject(conditionCollision, valueName);
        }

        return new StepContract(stepNamespace, type.Name, type.Arity, valueName, inputs)
        {
            IsGrouped = grouped,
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
                inputs.Any(static input => input.IsChild)
                && !(declared && direct)
                && !ForwardsPrimaryConstructorInputs(type, factory),
            ResultType = FlowTypeInspector.Read(compilation, step.TypeArguments[0]),
            Ensures = new((full ? Types(args[1]) : default).Concat(named.Facts)),
            RequiresResult = Types(requiredResult),
            OpenEnsures = named.Open,
            Requires = requires,
            PrivateConditions = privateConditions is null
                ? default
                : new(
                    privateConditions
                        .OrderBy(static pair => pair.Fact, StringComparer.Ordinal)
                        .ThenBy(static pair => pair.Scope, StringComparer.Ordinal)),
            CallerPrivateConditions = callerPrivateConditions is null
                ? default
                : new(
                    callerPrivateConditions
                        .OrderBy(static pair => pair.Fact, StringComparer.Ordinal)
                        .ThenBy(static pair => pair.Scope, StringComparer.Ordinal)),
            ScopeType = scope,
            Resources = full ? RuntimeTypes(args[2]) : default,
            Supplies = supplies,
            AmbiguousSupply = ambiguousSupply,
            PreservesChildValue = full && args[4].Value is true,
            ReturnsSuccessfulChildValue = data.NamedArguments.Any(static argument =>
                argument.Key == "ReturnsChildValue" && argument.Value.Value is true
            ),
            HandledChildErrors = data
                .NamedArguments.FirstOrDefault(static argument => argument.Key == "HandledChildErrors")
                .Value
                is { Kind: TypedConstantKind.Array, IsNull: false } handled
                ? new(
                    handled
                        .Values.Select(static item => item.Value)
                        .OfType<ITypeSymbol>()
                        .Select(item =>
                            ErrorTypeInfo.From(item, compilation) with
                            {
                                CannotExportHandledType = !CanNameErrorType(item)
                            }
                        ))
                : default,
            RecoversChild = data.NamedArguments.Any(static argument =>
                argument.Key == "RecoversChild" && argument.Value.Value is true
            ),
            HasImplicitConversion = type.HasImplicitConversion()
        };

        StepContract Reject(string message, string value)
            => new(stepNamespace, type.Name, type.Arity, value, default)
            {
                IsGrouped = grouped,
                IsInvalid = true,
                ConditionNameCollision = message
            };

        string? CheckDefinition(ITypeSymbol condition)
        {
            unresolved ??= FindUnresolvedCondition(condition, type.ContainingAssembly);
            return null;
        }

        void CheckParameterDefinitions(IMethodSymbol? method, bool guarantees)
        {
            if (method is null || unresolved is not null)
            {
                return;
            }

            var conditionOwner = method.MethodKind == MethodKind.Constructor ? (ISymbol)definition : method;
            foreach (var parameter in method.Parameters)
            {
                foreach (var attribute in parameter.GetAttributes())
                {
                    var attributeType = attribute.AttributeClass;
                    if (attributeType.IsDefinition(_symbols.RequiresAttribute)
                        || guarantees && attributeType.IsDefinition(_symbols.EnsuringAttributes))
                    {
                        CheckDefinition(attributeType!.TypeArguments[0]);
                    }
                    else if ((
                            attributeType.IsDefinition(_symbols.RequiresNameAttribute)
                            || guarantees && attributeType.IsDefinition(_symbols.ProvesNameAttribute))
                        && OpenConditions.ReadName(attribute) is { } name
                        && OpenConditions.FindArgument(conditionOwner, name) is { } condition)
                    {
                        CheckDefinition(condition);
                    }
                }
            }
        }

        bool CanReadSupply(ITypeSymbol resource)
        {
            if (FindConditionNameCollision(resource) is { } clash)
            {
                if (clash.InSource || !declared || !inputs.Any(static input => input.IsChild))
                {
                    conditionCollision ??= clash.Message;
                }
                else
                {
                    ambiguousSupply ??= clash.Message;
                }
                return false;
            }
            return CanNameType(resource)
                || FindInaccessibleType(resource)
                    is { ContainingType: null, DeclaredAccessibility: Accessibility.Internal };
        }

        string ReadSupply(ITypeSymbol resource)
        {
            var fact = GeneratedTypeNames.For(compilation).Format(resource, runtime: true);
            Track(resource, fact);
            return fact;
        }

        StepInputInfo ReadInput(IParameterSymbol parameter)
            => StepInputInspector.CreateInput(parameter, compilation, _symbols, writeTypeArgument: ReadNamedCondition);

        string? ReadNamedCondition(ITypeSymbol condition)
        {
            conditionCollision ??= FindConditionNameCollision(condition)?.Message;
            var fact = OpenConditions.FindFact(condition, compilation, owner);
            if (fact is not null)
            {
                foreach (var scope in PrivateConditionScopes.Read(condition, compilation))
                {
                    (callerPrivateConditions ??= []).Add((fact, scope));
                }
            }
            return fact;
        }

        void Track(ITypeSymbol condition, string fact)
        {
            conditionCollision ??= FindConditionNameCollision(condition)?.Message;
            foreach (var privateScope in PrivateConditionScopes.Read(condition, compilation))
            {
                (privateConditions ??= []).Add((fact, privateScope));
            }
        }

        void TrackInputRequirements(IParameterSymbol parameter)
        {
            foreach (var attribute in parameter.GetAttributes())
            {
                if (attribute.AttributeClass is { } definition
                    && definition.IsDefinition(_symbols.RequiresAttribute))
                {
                    var condition = definition.TypeArguments[0];
                    Track(condition, GeneratedTypeNames.For(compilation).Format(condition));
                }
                else if (attribute.AttributeClass.IsDefinition(_symbols.RequiresNameAttribute)
                    && OpenConditions.ReadName(attribute) is { } name
                    && FindConditionArgument(parameter, name) is { } namedCondition
                    && ReadNamedCondition(namedCondition) is null)
                {
                    Track(namedCondition, GeneratedTypeNames.For(compilation).Format(namedCondition, runtime: true));
                }
            }
        }
    }

    private static ITypeSymbol? FindConditionArgument(IParameterSymbol parameter, string name)
    {
        var method = (IMethodSymbol)parameter.ContainingSymbol;
        var parameters = method.IsGenericMethod ? method.TypeParameters : method.ContainingType.TypeParameters;
        var arguments = method.IsGenericMethod ? method.TypeArguments : method.ContainingType.TypeArguments;
        for (var i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].Name == name)
            {
                return arguments[i];
            }
        }
        return null;
    }

    private StepInputInfo ReadPrivateGuarantees(
        INamedTypeSymbol step,
        IParameterSymbol parameter,
        StepInputInfo input,
        Action<ITypeSymbol, string> track,
        Func<ITypeSymbol, string?> readNamedCondition)
    {
        List<string>? facts = null;
        List<AnswerProofInfo>? answerProofs = null;
        var hasEncoded = false;
        foreach (var attribute in parameter.GetAttributes())
        {
            var definition = attribute.AttributeClass;
            if (definition.IsDefinition(_symbols.EnsuringAttributes))
            {
                var type = definition!.TypeArguments[0];
                track(type, GeneratedTypeNames.For(compilation).Format(type));
            }
            else if (definition.IsDefinition(_symbols.ProvesNameAttribute)
                && OpenConditions.ReadName(attribute) is { } name)
            {
                if (!PrivateConditionScopes.IsEncoded(name))
                {
                    if (FindConditionArgument(parameter, name) is { } namedCondition
                        && readNamedCondition(namedCondition) is null)
                    {
                        track(
                            namedCondition,
                            GeneratedTypeNames.For(compilation).Format(namedCondition, runtime: true));
                    }
                    continue;
                }

                hasEncoded = true;
                if (PrivateConditionScopes.Resolve(name, step, compilation) is not { } condition)
                {
                    continue;
                }

                var fact = GeneratedTypeNames.For(compilation).Format(condition);
                track(condition, fact);
                if (attribute.NamedArguments.FirstOrDefault(static argument => argument.Key == "When").Value.Value
                    is bool when)
                {
                    (answerProofs ??= []).Add(new(fact, when));
                }
                else if (!AnswerProofInspector.DependsOnAnswer(attribute))
                {
                    (facts ??= []).Add(fact);
                }
            }
        }

        return !hasEncoded
            ? input
            : input with
            {
                Ensures = facts is null
                    ? input.Ensures
                    : new(input.Ensures.Concat(facts).Distinct(StringComparer.Ordinal)),
                OpenEnsures = new(input.OpenEnsures.Where(static name => !PrivateConditionScopes.IsEncoded(name))),
                AnswerProofs = new(
                    input
                        .AnswerProofs.Where(static proof =>
                            !proof.IsOpen || !PrivateConditionScopes.IsEncoded(proof.Fact)
                        )
                        .Concat(answerProofs ?? [])
                        .Distinct())
            };
    }

    private (EquatableArray<string> Facts, EquatableArray<string> Open) ReadEnsuredTypeParameters(
        INamedTypeSymbol type,
        AttributeData contract,
        Func<ITypeSymbol, string?> writeFact)
        => contract.NamedArguments.FirstOrDefault(static argument => argument.Key == "EnsuresTypeParameters").Value
            is { Kind: TypedConstantKind.Array, IsNull: false } names
            ? OpenConditions.Read(
                names.Values.Select(static name => name.Value).OfType<string>(),
                type.TypeParameters,
                type.TypeArguments,
                compilation,
                skipErrorTypes: true,
                writeFact: writeFact)
            : default;

    private bool ForwardsPrimaryConstructorInputs(INamedTypeSymbol step, IMethodSymbol factory)
    {
        // A matching signature cannot prove what an imported factory passes to the constructor.
        if (step.HasAttribute(_symbols.StepAttribute) && IsGeneratedFactory(factory, _symbols))
        {
            return true;
        }

        foreach (var attribute in factory.GetAttributes())
        {
            if (attribute.AttributeClass is not { } type)
            {
                continue;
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

    private static bool IsChainedFactoryOf(INamedTypeSymbol step, IMethodSymbol method)
        => method.IsExtensionMethod
        && method.Name == step.Name
        && method.ContainingType.Name == step.GetStepGroup()?.ChainClass
        && SymbolEqualityComparer.Default.Equals(method.ContainingNamespace, step.ContainingNamespace)
        && SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, step.ContainingAssembly);

    private static bool IsGeneratedFactory(IMethodSymbol method, KnownTypeSymbols symbols)
        => method
            .GetAttributes()
            .Any(attribute =>
                SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, symbols.GeneratedCodeAttribute)
                && attribute.ConstructorArguments.Length == 2
                && attribute.ConstructorArguments[0].Value is WellKnownTypes.FactoryGenerator
                && attribute.ConstructorArguments[1].Value is WellKnownTypes.FactoryGeneratorVersion
            );

    internal static IMethodSymbol? FindMetadataPositionalConstructor(INamedTypeSymbol type, KnownTypeSymbols symbols)
        => type.HasAttribute(symbols.StepAttribute)
            ? type.ContainingType is null ? FindGeneratedConstructor(type, symbols)
                : FindConstructorFactory(type, symbols)?.Constructor ?? FindDeconstructedConstructor(type)
        : type.HasAttribute(symbols.StepContractAttribute) ? FindDeconstructedConstructor(type) : null;

    private static IMethodSymbol? FindGeneratedConstructor(INamedTypeSymbol type, KnownTypeSymbols symbols)
    {
        if (!type.HasAttribute(symbols.StepAttribute) || !type.HasAttribute(symbols.StepContractAttribute))
        {
            return null;
        }

        // A generated contract already excludes authored secondary and copy constructors.
        IMethodSymbol? positional = null;
        IMethodSymbol? defaultValueType = null;
        foreach (var constructor in type.InstanceConstructors)
        {
            if (!type.IsValueType && type.IsRecord && constructor.Parameters.Length == 1
                && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, type))
            {
                continue;
            }
            if (type.IsValueType && constructor.IsImplicitlyDeclared && constructor.Parameters.IsEmpty)
            {
                defaultValueType = constructor;
                continue;
            }
            if (positional is not null)
            {
                return null;
            }
            positional = constructor;
        }
        return positional ?? defaultValueType;
    }

    private static IMethodSymbol? FindDeconstructedConstructor(INamedTypeSymbol type)
    {
        // An authored constructor need not be positional. When the factory is absent, the compiler's
        // Deconstruct still describes the record inputs by name, type and order.
        var deconstruct = type.GetMembers("Deconstruct")
            .OfType<IMethodSymbol>()
            .FirstOrDefault(static method =>
                method.Arity == 0
                && !method.IsStatic
                && method.ReturnsVoid
                && (
                    method.IsImplicitlyDeclared
                    || method
                        .GetAttributes()
                        .Any(static attribute =>
                            attribute.AttributeClass
                                is { Name: "CompilerGeneratedAttribute", ContainingNamespace: { } ns }
                            && ns.ToDisplayString() == "System.Runtime.CompilerServices"
                        ))
            );
        return deconstruct is null
            ? null
            : type.InstanceConstructors.FirstOrDefault(constructor =>
                constructor.Parameters.Length == deconstruct.Parameters.Length
                && constructor
                    .Parameters.Zip(
                        deconstruct.Parameters,
                        static (input, output) =>
                            input.RefKind == RefKind.None
                            && output.RefKind == RefKind.Out
                            && input.Name == output.Name
                            && SymbolEqualityComparer.Default.Equals(input.Type, output.Type))
                    .All(static matches => matches)
            );
    }

    internal static (IMethodSymbol Factory, IMethodSymbol Constructor)? FindConstructorFactory(
        INamedTypeSymbol type,
        KnownTypeSymbols symbols,
        IMethodSymbol? positionalConstructor = null)
    {
        if (type.GetStepGroup() is not { } group)
        {
            return null;
        }

        IMethodSymbol? factory = null;
        foreach (var container in type.ContainingNamespace.GetTypeMembers(group.FactoryClass, 0))
        {
            foreach (var method in ReadFactoryMembers(container, type.Name))
            {
                if (method.IsStatic
                    && SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, type.ContainingAssembly)
                    && method.ReturnType is INamedTypeSymbol returned
                    && SymbolEqualityComparer.Default.Equals(returned.OriginalDefinition, type.OriginalDefinition)
                    && method.HasAttribute(symbols.StepFactoryAttribute)
                    && (
                        positionalConstructor is null
                        || returned.InstanceConstructors.Any(candidate =>
                            SymbolEqualityComparer.Default.Equals(
                                candidate.OriginalDefinition,
                                positionalConstructor.OriginalDefinition) && MatchesFactory(candidate, method)
                        )))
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

    private bool HasInputRequirements(IMethodSymbol method, ImmutableArray<ITypeParameterSymbol> typeParameters)
        => method.Parameters.Any(parameter =>
            parameter
                .GetAttributes()
                .Any(attribute =>
                    attribute.AttributeClass.IsDefinition(_symbols.RequiresAttribute)
                    || attribute.AttributeClass.IsDefinition(_symbols.RequiresNameAttribute)
                        && OpenConditions.ReadName(attribute) is { } name
                        && typeParameters.Any(typeParameter => typeParameter.Name == name)
                )
        );

    private static bool MatchesInputs(IMethodSymbol constructor, IMethodSymbol factory)
    {
        if (constructor.Parameters.Length != factory.Parameters.Length)
        {
            return false;
        }

        for (var i = 0; i < constructor.Parameters.Length; i++)
        {
            var parameter = constructor.Parameters[i];
            var input = factory.Parameters[i];
            if (parameter.RefKind != input.RefKind
                || !SymbolEqualityComparer.Default.Equals(parameter.Type, input.Type)
                || CSharpIdentifier.GetParameterName(parameter.Name) != CSharpIdentifier.Escape(input.Name))
            {
                return false;
            }
        }
        return true;
    }

    private static bool MatchesFactory(IMethodSymbol constructor, IMethodSymbol factory)
    {
        if (constructor.IsVararg || !MatchesInputs(constructor, factory))
        {
            return false;
        }

        for (var i = 0; i < constructor.Parameters.Length; i++)
        {
            var parameter = constructor.Parameters[i];
            var input = factory.Parameters[i];
            // Factory inputs get a default only if the constructor exposes a value for it.
            if (parameter.RefKind != RefKind.None
                || parameter.IsParams
                || input.IsParams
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

    private bool CanNameGuarantees(ImmutableArray<AttributeData> attributes, ref string? collision)
    {
        foreach (var attribute in attributes)
        {
            var type = attribute.AttributeClass;
            if (type.IsDefinition(_symbols.EnsuringAttributes))
            {
                var condition = type!.TypeArguments[0];
                collision ??= FindConditionNameCollision(condition)?.Message;
                if (collision is null && !CanNameType(condition))
                {
                    return false;
                }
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
    {
        var selected = _symbols.FindVisibleType(definition.GetQualifiedMetadataName());
        // GetTypeByMetadataName includes inaccessible internal duplicates in its ambiguity check.
        return SymbolEqualityComparer.Default.Equals(definition, selected)
            || selected is null
                && definition.DeclaredAccessibility == Accessibility.Public
                && compilation.GetMetadataReference(definition.ContainingAssembly)?.Properties.Aliases is { } aliases
                && (aliases.IsDefaultOrEmpty || aliases.Contains("global"))
                && !HasCollision(definition);
    }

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

    private bool HasCollision(ITypeSymbol type) => FindConditionNameCollision(type) is not null;

    private static IEnumerable<ITypeSymbol> ReadTypes(TypedConstant value)
        => value is { Kind: TypedConstantKind.Array, IsNull: false }
            ? value.Values.Select(static item => item.Value).OfType<ITypeSymbol>()
            : [];

    private EquatableArray<string> Types(TypedConstant value)
        => new(ReadTypes(value).Select(type => GeneratedTypeNames.For(compilation).Format(type)));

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
