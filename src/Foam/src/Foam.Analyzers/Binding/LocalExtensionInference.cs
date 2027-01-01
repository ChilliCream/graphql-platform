using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Checks a generated extension against the positional record inputs available before generation.
/// </summary>
internal static class LocalExtensionInference
{
    public static IMethodSymbol? FindPrimaryConstructor(INamedTypeSymbol record, CancellationToken cancellationToken)
        => record.InstanceConstructors.FirstOrDefault(constructor =>
            constructor.Parameters.Length > 0
            && constructor.Parameters[0].DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
                is ParameterSyntax { Parent.Parent: RecordDeclarationSyntax }
        );

    public static bool TryConstruct(InspectionContext context, CallInput input, out INamedTypeSymbol constructed)
        => TryConstruct(context, input, evidence: null, out constructed, out _, out _);

    // As C# does for a type parameter, take the argument type that every other one converts to. The
    // last such argument wins, which also decides the nullable annotation.
    public static ITypeSymbol? FindCommonType(Compilation compilation, IReadOnlyList<ITypeSymbol> candidates)
    {
        for (var i = candidates.Count - 1; i >= 0; i--)
        {
            var candidate = candidates[i];
            if (candidates.All(other => compilation.ClassifyCommonConversion(other, candidate).IsImplicit))
            {
                return candidate;
            }
        }
        return null;
    }

    public static ConstructedCallInfo? ReadConditionTypes(
        InspectionContext context,
        CallInput input,
        InferenceEvidence evidence,
        INamedTypeSymbol? selected)
    {
        var record = input.Record;
        if (record.Arity is 0 or > StepIdentityInfo.MaximumArity
            || !TryConstruct(context, input, evidence, out var constructed, out var missing, out var fromChild)
            || missing == (1 << record.Arity) - 1 && !constructed.TypeArguments.Any(OpenConditions.IsErrorType))
        {
            return null;
        }

        if (selected is not null)
        {
            for (var i = 0; i < record.Arity; i++)
            {
                if ((missing & (1 << i)) == 0
                    && !SymbolEqualityComparer.Default.Equals(selected.TypeArguments[i], constructed.TypeArguments[i]))
                {
                    return null;
                }
            }
        }

        return ConstructedCallTypeInspector.Read(
            context.SemanticModel.Compilation,
            context.Symbols,
            context.Substitute(constructed),
            context.CancellationToken,
            context.Type,
            type => (GetTypeParameterMask(type, record) & missing) == 0,
            // The other arguments can add a '?' to the type of the child, so its value does not decide the result type.
            type => (GetTypeParameterMask(type, record) & (missing | fromChild)) == 0);
    }

    // Has a flag in 'missing' for each type argument that is not certain, and in 'fromChild' for each one that only the
    // value of the child makes certain.
    private static bool TryConstruct(
        InspectionContext context,
        CallInput input,
        InferenceEvidence? evidence,
        out INamedTypeSymbol constructed,
        out int missing,
        out int fromChild)
    {
        var (call, record, constructor, receiverValue) = input;
        var model = context.SemanticModel;
        var cancellationToken = context.CancellationToken;
        var isStableInferenceSource = evidence?.IsStableSource;
        constructed = record;
        missing = 0;
        fromChild = 0;
        if (record.Arity == 0)
        {
            return true;
        }

        // A method group is the target itself.
        var invocation = call as InvocationExpressionSyntax;
        var target = invocation?.Expression ?? call;
        var name = target is MemberAccessExpressionSyntax member ? member.Name : target;
        var types = new ITypeSymbol[record.Arity];
        var hasExplicitNullableArgument = false;
        if (name is GenericNameSyntax generic)
        {
            if (generic.Arity != record.Arity)
            {
                return false;
            }
            for (var i = 0; i < generic.Arity; i++)
            {
                var syntax = generic.TypeArgumentList.Arguments[i];
                if (model.GetTypeInfo(syntax, cancellationToken).Type is not { } argument
                    || argument.TypeKind == TypeKind.Error && evidence is null)
                {
                    return false;
                }
                if (argument.TypeKind == TypeKind.Error)
                {
                    missing |= 1 << i;
                }
                // TypeInfo.Type on a written type argument omits its top-level annotation.
                if (syntax is NullableTypeSyntax
                    && (argument.IsReferenceType || argument.TypeKind == TypeKind.TypeParameter)
                    && (model.GetNullableContext(syntax.SpanStart) & NullableContext.AnnotationsEnabled) != 0)
                {
                    argument = argument.WithNullableAnnotation(NullableAnnotation.Annotated);
                    hasExplicitNullableArgument = true;
                }
                types[i] = argument;
            }
        }
        else if (invocation is null)
        {
            return false;
        }
        else
        {
            var inference = new TypeInference(context.Symbols, record, types, evidence);
            var offset = receiverValue is null ? 0 : 1;
            if (receiverValue is not null)
            {
                var child = (INamedTypeSymbol)constructor.Parameters[0].Type;
                inference.Infer(
                    child.TypeArguments[0],
                    evidence?.Receiver == ReceiverEvidence.Unstable ? null : receiverValue);
                if (evidence?.HasCertainValue(((MemberAccessExpressionSyntax)target).Expression) == true)
                {
                    inference.InferChild(child.TypeArguments[0], receiverValue);
                }
            }
            var arguments = invocation.ArgumentList.Arguments;
            for (var i = 0; i < arguments.Count; i++)
            {
                var argument = arguments[i];
                var parameter =
                    argument.NameColon is { } named ? FindParameter(constructor, named.Name.Identifier.ValueText)
                    : i + offset < constructor.Parameters.Length ? constructor.Parameters[i + offset] : null;
                if (parameter is null
                    || isStableInferenceSource is not null && GetTypeParameterMask(parameter.Type, record) == 0)
                {
                    continue;
                }
                var actual = context.IsGuess(argument.Expression)
                    ? null
                    : model.GetTypeInfo(argument.Expression, cancellationToken).Type;
                if (isStableInferenceSource is not null
                    && (
                        actual is { TypeKind: TypeKind.Dynamic }
                        || actual is { TypeKind: not TypeKind.Error } && !isStableInferenceSource(argument.Expression)))
                {
                    actual = null;
                }
                var isUnknown = evidence is null && actual is null or { TypeKind: TypeKind.Error };
                if ((isUnknown || evidence is not null)
                    && parameter.Type.IsDefinition(context.Symbols.Step)
                    && input.ReadChildValue?.Invoke(i) is { } childValue
                    && evidence?.HasCertainValue(argument.Expression) != false)
                {
                    inference.InferChild(((INamedTypeSymbol)parameter.Type).TypeArguments[0], childValue);
                }
                if (!isUnknown)
                {
                    inference.Infer(parameter.Type, actual);
                }
            }
            inference.FixCandidates(model.Compilation);
            fromChild = inference.FixFromChild();
            for (var i = 0; i < types.Length; i++)
            {
                var flag = 1 << i;
                if (types[i] is null || (inference.Uncertain & flag) != 0)
                {
                    if (isStableInferenceSource is null)
                    {
                        return false;
                    }
                    missing |= flag;
                    types[i] = record.TypeParameters[i];
                }
            }
        }

        constructed = hasExplicitNullableArgument
            ? record.Construct(
                types.ToImmutableArray(),
                types.Select(static type => type.NullableAnnotation).ToImmutableArray())
            : record.Construct(types);
        return true;
    }

    /// <summary>
    /// The call of a step, or a method group of its factory.
    /// </summary>
    internal readonly record struct CallInput(
        ExpressionSyntax Call,
        INamedTypeSymbol Record,
        IMethodSymbol Constructor,
        ITypeSymbol? ReceiverValue = null)
    {
        /// <summary>
        /// Reads the value of the child step at an argument index. C# has no type for a child whose factory is not
        /// generated yet.
        /// </summary>
        public Func<int, ITypeSymbol?>? ReadChildValue { get; init; }
    }

    /// <summary>
    /// Tells which types a condition can count on. <paramref name="HasCertainValue"/> answers for a child step whose value
    /// was read before.
    /// </summary>
    internal readonly record struct InferenceEvidence(
        ReceiverEvidence Receiver,
        Func<ExpressionSyntax, bool> IsStableSource,
        Func<ExpressionSyntax, bool> HasCertainValue)
    {
        public static InferenceEvidence ForFactory(
            Func<ExpressionSyntax, bool> isStableSource,
            Func<ExpressionSyntax, bool> hasCertainValue)
            => new(ReceiverEvidence.Unstable, isStableSource, hasCertainValue);
    }

    internal enum ReceiverEvidence
    {
        Stable,
        Unstable
    }

    private sealed class TypeInference(
        KnownTypeSymbols symbols,
        INamedTypeSymbol record,
        ITypeSymbol[] types,
        InferenceEvidence? evidence)
    {
        // Without stability evidence, FixCandidates decides between all the argument types.
        private readonly List<ITypeSymbol>?[] _candidates = new List<ITypeSymbol>?[record.Arity];
        private (int Ordinal, ITypeSymbol Value)? _child;

        public int Uncertain { get; private set; }

        public void InferChild(ITypeSymbol parameter, ITypeSymbol value)
        {
            if (parameter is ITypeParameterSymbol variable)
            {
                _child = (variable.Ordinal, value);
            }
        }

        public void Infer(ITypeSymbol parameter, ITypeSymbol? actual)
        {
            if (actual is null
                || evidence is not null && actual.TypeKind is TypeKind.Error or TypeKind.Dynamic)
            {
                Uncertain |= evidence is null ? 0 : GetTypeParameterMask(parameter, record);
                return;
            }
            if (parameter is ITypeParameterSymbol variable
                && SymbolEqualityComparer.Default.Equals(variable.ContainingSymbol, record))
            {
                if (evidence is null)
                {
                    (_candidates[variable.Ordinal] ??= []).Add(actual);
                }
                else if (types[variable.Ordinal] is not { } existing)
                {
                    types[variable.Ordinal] = actual;
                }
                else if (!SymbolEqualityComparer.Default.Equals(existing, actual))
                {
                    Uncertain |= 1 << variable.Ordinal;
                }
                return;
            }

            if (parameter is INamedTypeSymbol { IsGenericType: true } pattern)
            {
                if (pattern.IsDefinition(symbols.Step) && !actual.IsDefinition(symbols.Step))
                {
                    actual =
                        (
                            evidence is null
                                ? actual.AllInterfaces.FirstOrDefault(type => type.IsDefinition(symbols.Step))
                                : FindStepInterface(actual, symbols)) ?? actual;
                }
                if (actual is INamedTypeSymbol named
                    && SymbolEqualityComparer.Default.Equals(pattern.OriginalDefinition, named.OriginalDefinition))
                {
                    for (var i = 0; i < pattern.Arity; i++)
                    {
                        Infer(pattern.TypeArguments[i], named.TypeArguments[i]);
                    }
                    if (evidence is not null && pattern.ContainingType is { } containing)
                    {
                        Uncertain |= GetTypeParameterMask(containing, record);
                    }
                    return;
                }
            }
            Uncertain |= evidence is null ? 0 : GetTypeParameterMask(parameter, record);
        }

        public void FixCandidates(Compilation compilation)
        {
            for (var i = 0; i < _candidates.Length; i++)
            {
                if (_candidates[i] is not { } candidates)
                {
                    continue;
                }

                // 'IStep<T>' is invariant, so the child fixes the type. The other arguments can only add the '?'.
                if (_child is { } child && child.Ordinal == i)
                {
                    types[i] =
                        child.Value.IsReferenceType
                        && candidates.Any(static type => type.NullableAnnotation == NullableAnnotation.Annotated)
                            ? child.Value.WithNullableAnnotation(NullableAnnotation.Annotated)
                            : child.Value;
                }
                else if (FindCommonType(compilation, candidates) is { } common)
                {
                    types[i] = common;
                }
            }
        }

        /// <summary>
        /// Takes the type argument that no other argument makes certain from the value of the child, and returns its flag.
        /// </summary>
        public int FixFromChild()
        {
            if (evidence is null
                || _child is not { } child
                || types[child.Ordinal] is not null && (Uncertain & (1 << child.Ordinal)) == 0)
            {
                return 0;
            }

            types[child.Ordinal] = child.Value;
            Uncertain &= ~(1 << child.Ordinal);
            return 1 << child.Ordinal;
        }
    }

    private static int GetTypeParameterMask(ITypeSymbol type, INamedTypeSymbol record)
    {
        switch (type)
        {
            case ITypeParameterSymbol variable
                when SymbolEqualityComparer.Default.Equals(variable.ContainingSymbol, record):
                return 1 << variable.Ordinal;
            case IArrayTypeSymbol array:
                return GetTypeParameterMask(array.ElementType, record);
            case IPointerTypeSymbol pointer:
                return GetTypeParameterMask(pointer.PointedAtType, record);
            case IFunctionPointerTypeSymbol pointer:
                var signature = pointer.Signature;
                var parameters = GetTypeParameterMask(signature.ReturnType, record);
                foreach (var argument in signature.Parameters)
                {
                    parameters |= GetTypeParameterMask(argument.Type, record);
                }
                return parameters;
            case INamedTypeSymbol { IsGenericType: true } named:
                var types = named.ContainingType is { } containing ? GetTypeParameterMask(containing, record) : 0;
                foreach (var argument in named.TypeArguments)
                {
                    types |= GetTypeParameterMask(argument, record);
                }
                return types;
            default:
                return 0;
        }
    }

    private static INamedTypeSymbol? FindStepInterface(ITypeSymbol type, KnownTypeSymbols symbols)
    {
        INamedTypeSymbol? match = null;
        foreach (var candidate in type.AllInterfaces)
        {
            if (candidate.IsDefinition(symbols.Step))
            {
                if (match is not null)
                {
                    return null;
                }
                match = candidate;
            }
        }
        return match;
    }

    private static IParameterSymbol? FindParameter(IMethodSymbol constructor, string name)
        => constructor.Parameters.FirstOrDefault(p =>
            CSharpIdentifier.GetParameterName(p.Name) == CSharpIdentifier.Escape(name)
        );
}
