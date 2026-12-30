using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Analysis;

internal static class ConstructedCallTypeInspector
{
    public static ConstructedCallInfo? Read(
        Compilation compilation,
        KnownTypeSymbols symbols,
        INamedTypeSymbol type,
        CancellationToken cancellationToken,
        Func<ITypeSymbol, bool>? hasProvenTypeArguments = null,
        Func<ITypeSymbol, bool>? hasProvenResult = null)
    {
        if (!type.IsGenericType
            || StepConstructorInspector.FindSourceConstructor(type, cancellationToken) is not { } constructor)
        {
            return null;
        }

        List<(string, FlowTypeInfo)>? inputs = null;
        foreach (var parameter in constructor.Parameters)
        {
            if (!SymbolEqualityComparer.Default.Equals(parameter.OriginalDefinition.Type, parameter.Type)
                && HasCondition(parameter, symbols)
                && (hasProvenTypeArguments is null || hasProvenTypeArguments(parameter.OriginalDefinition.Type))
                && FlowTypeInspector.Read(compilation, parameter.Type) is { } valueType)
            {
                (inputs ??= []).Add((parameter.Name, valueType));
            }
        }
        var result = ReadConstructedResult(compilation, symbols, type, hasProvenResult);
        var hasOpenConditions = HasOpenConditions(type, constructor, symbols);
        return inputs is null && result is null && !hasOpenConditions
            ? null
            : new(type.GetStepIdentity(), inputs is null ? default : new(inputs))
            {
                Result = result,
                TypeArguments = hasOpenConditions
                    ? new(
                        type.TypeParameters.Select(
                            (parameter, i) =>
                                (
                                    parameter.Name,
                                    OpenConditions.FindFact(type.TypeArguments[i], compilation),
                                    OpenConditions.IsErrorType(type.TypeArguments[i]),
                                    type.TypeArguments[i]
                                        is ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Type } local
                                    && !SymbolEqualityComparer.Default.Equals(local, parameter)
                                        ? local.Name
                                        : null)))
                    : default
            };
    }

    private static FlowTypeInfo? ReadConstructedResult(
        Compilation compilation,
        KnownTypeSymbols symbols,
        INamedTypeSymbol type,
        Func<ITypeSymbol, bool>? hasProvenResult)
    {
        if (type.GetMembers("Execute").FirstOrDefault() is not IMethodSymbol method)
        {
            return null;
        }
        var declared = method.OriginalDefinition.ReturnType;
        var result = method.ReturnType;
        if (ExecutionMethod.TaskKind(declared) != ExecutionMethodKind.Sync
            && declared is INamedTypeSymbol { Arity: 1 } open
            && result is INamedTypeSymbol closed)
        {
            declared = open.TypeArguments[0];
            result = closed.TypeArguments[0];
        }
        if (declared.IsDefinition(symbols.Step)
            && declared is INamedTypeSymbol openStep
            && result is INamedTypeSymbol closedStep)
        {
            declared = openStep.TypeArguments[0];
            result = closedStep.TypeArguments[0].WithNullableAnnotation(closedStep.TypeArgumentNullableAnnotations[0]);
        }
        if (declared.IsDefinition(symbols.Result)
            || SymbolEqualityComparer.IncludeNullability.Equals(declared, result)
            || hasProvenResult is not null && !hasProvenResult(declared))
        {
            return null;
        }

        // A dynamic value passes to the same types as an object.
        var isDynamic = result.TypeKind == TypeKind.Dynamic;
        var flow = FlowTypeInspector.Read(compilation, isDynamic ? compilation.ObjectType : result);
        // The constructed result's display name is also the emitted plan type.
        return flow is not null && (isDynamic || result.NullableAnnotation == NullableAnnotation.Annotated)
            ? flow with { DisplayName = GeneratedTypeNames.For(compilation).Format(result), IsDynamic = isDynamic }
            : flow;
    }

    public static bool HasCondition(IParameterSymbol parameter, KnownTypeSymbols symbols)
        => parameter
            .GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass.IsDefinition(symbols.RequiresAttribute)
                || attribute.AttributeClass.IsDefinition(symbols.EnsuringAttributes)
                || NamesTypeParameter(attribute, symbols)
            );

    private static bool HasOpenConditions(INamedTypeSymbol type, IMethodSymbol constructor, KnownTypeSymbols symbols)
        => constructor.Parameters.Any(parameter =>
            parameter.GetAttributes().Any(attribute => NamesTypeParameter(attribute, symbols)))
        || type.GetMembers("Execute")
            .OfType<IMethodSymbol>()
            .Any(method =>
                method.GetReturnTypeAttributes().Any(attribute => NamesTypeParameter(attribute, symbols)));

    private static bool NamesTypeParameter(AttributeData attribute, KnownTypeSymbols symbols)
        => attribute.AttributeClass.IsDefinition(symbols.RequiresNameAttribute)
        || attribute.AttributeClass.IsDefinition(symbols.ProvesNameAttribute);
}
