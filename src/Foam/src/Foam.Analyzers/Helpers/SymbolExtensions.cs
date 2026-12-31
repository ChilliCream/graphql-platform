using System.Collections.Immutable;
using System.Text;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

internal static class SymbolExtensions
{
    internal static readonly SymbolDisplayFormat s_typeFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
                | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    internal static readonly SymbolDisplayFormat s_runtimeTypeFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
                | SymbolDisplayMiscellaneousOptions.ExpandValueTuple);

    /// <summary>
    /// Writes a type without the nullability of its reference types.
    /// </summary>
    internal static readonly SymbolDisplayFormat s_obliviousTypeFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    /// <summary>
    /// Writes a type without its namespace but with its containing types, which can hold the open type parameter.
    /// </summary>
    internal static readonly SymbolDisplayFormat s_nestedTypeFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
            | SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public static string TypeName(this ITypeSymbol type)
        => type.SpecialType switch
        {
            SpecialType.System_Int32 => "global::System.Int32",
            SpecialType.System_Int64 => "global::System.Int64",
            SpecialType.System_Boolean => "global::System.Boolean",
            SpecialType.System_String => type.NullableAnnotation == NullableAnnotation.Annotated
                ? "global::System.String?"
                : "global::System.String",
            _ => type.ToDisplayString(s_typeFormat)
        };

    public static string NamespaceName(this ISymbol symbol)
        => symbol.ContainingNamespace switch
        {
            { IsGlobalNamespace: true } => "",
            { ContainingNamespace.IsGlobalNamespace: true } ns => CSharpIdentifier.Escape(ns.Name),
            var ns => ns.ToDisplayString()
        };

    public static StepIdentityInfo GetStepIdentity(this INamedTypeSymbol type)
        => new(
            type.ContainingType?.GetStepPath() ?? type.NamespaceName(),
            type.Name,
            type.Arity,
            IsGrouped: type.ContainingType is not null);

    public static string GetStepPath(this INamedTypeSymbol type)
    {
        var prefix = type.ContainingType?.GetStepPath() ?? type.NamespaceName();
        var name = CSharpIdentifier.Escape(type.Name);
        return prefix.Length == 0 ? name : prefix + "." + name;
    }

    public static IEnumerable<INamedTypeSymbol> FindSteps(
        this INamespaceOrTypeSymbol scope,
        ImmutableArray<INamedTypeSymbol> marker,
        string? name = null)
        => (name is null ? scope.GetTypeMembers() : scope.GetTypeMembers(name)).Where(type =>
            type.IsRecord && type.HasAttribute(marker)
        );

    public static INamespaceOrTypeSymbol? FindMemberScope(this INamespaceOrTypeSymbol scope, string name)
        => (scope as INamespaceSymbol)?.GetNamespaceMembers().FirstOrDefault(ns => ns.Name == name)
        ?? (INamespaceOrTypeSymbol?)scope.GetTypeMembers(name, 0).FirstOrDefault();

    public static INamedTypeSymbol? FindSourceStep(this Compilation compilation, StepIdentityInfo identity)
    {
        if (compilation.Assembly.GetTypeByMetadataName(identity.GetMetadataName()) is { } topLevel)
        {
            return topLevel;
        }
        INamespaceOrTypeSymbol? scope = compilation.Assembly.GlobalNamespace;
        foreach (var part in identity.Namespace.Split('.'))
        {
            scope = scope?.FindMemberScope(part.TrimStart('@'));
        }
        return (scope as INamedTypeSymbol)?.GetTypeMembers(identity.Name, identity.Arity).FirstOrDefault();
    }

    public static StepGroupInfo? GetStepGroup(this INamedTypeSymbol type)
    {
        if (type.ContainingType is null)
        {
            return null;
        }

        var containers = new Stack<ContainingTypeInfo>();
        for (var container = type.ContainingType; container is not null; container = container.ContainingType)
        {
            containers.Push(new(container.Name, container.IsRecord));
        }
        return new(type.NamespaceName(), new(containers));
    }

    public static Accessibility GetFactoryAccessibility(this INamedTypeSymbol type)
    {
        var access = Accessibility.Public;
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility
                is Accessibility.Private
                    or Accessibility.Protected
                    or Accessibility.ProtectedAndInternal)
            {
                return Accessibility.Private;
            }
            if (current.DeclaredAccessibility != Accessibility.Public)
            {
                access = Accessibility.Internal;
            }
        }
        return access;
    }

    public static bool IsSystemType(this ITypeSymbol? type, string name, int arity = 0)
        => type
            is INamedTypeSymbol
        {
            ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
        } named
        && named.Name == name
        && named.Arity == arity;

    public static bool IsScalar(this ITypeSymbol? type)
        => type?.SpecialType
            is SpecialType.System_Boolean
                or SpecialType.System_Char
                or SpecialType.System_SByte
                or SpecialType.System_Byte
                or SpecialType.System_Int16
                or SpecialType.System_UInt16
                or SpecialType.System_Int32
                or SpecialType.System_UInt32
                or SpecialType.System_Int64
                or SpecialType.System_UInt64
                or SpecialType.System_Decimal
                or SpecialType.System_Single
                or SpecialType.System_Double
                or SpecialType.System_String
                or SpecialType.System_IntPtr
                or SpecialType.System_UIntPtr;

    public static bool HasImplicitConversion(this INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (!current.GetMembers("op_Implicit").IsEmpty)
            {
                return true;
            }
        }
        return false;
    }

    public static bool IsInternalVisibleTo(this ISymbol symbol, Compilation compilation)
        => symbol.ContainingAssembly.GivesAccessTo(compilation.Assembly);

    public static string GetQualifiedMetadataName(this INamedTypeSymbol type)
        => type.ContainingType is { } parent ? parent.GetQualifiedMetadataName() + "+" + type.MetadataName
        : type.ContainingNamespace.IsGlobalNamespace ? type.MetadataName
        : GetNamespaceMetadataName(type.ContainingNamespace) + "." + type.MetadataName;

    private static string GetNamespaceMetadataName(INamespaceSymbol symbol)
        => symbol.ContainingNamespace.IsGlobalNamespace
            ? symbol.MetadataName
            : GetNamespaceMetadataName(symbol.ContainingNamespace) + "." + symbol.MetadataName;

    public static bool IsDefinition(this ITypeSymbol? type, ImmutableArray<INamedTypeSymbol> definitions)
    {
        if (type is not INamedTypeSymbol named)
        {
            return false;
        }
        foreach (var definition in definitions)
        {
            if (SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, definition))
            {
                return true;
            }
        }
        return false;
    }

    public static bool HasAttribute(this ISymbol symbol, ImmutableArray<INamedTypeSymbol> definitions)
        => symbol.GetAttributes().Any(attribute => attribute.AttributeClass.IsDefinition(definitions));

    public static bool ImplementsInterfaceMethod(
        this IMethodSymbol method,
        ITypeSymbol? receiver,
        INamedTypeSymbol? contract)
    {
        if (contract is null || method.IsStatic)
        {
            return false;
        }

        var comparer = SymbolEqualityComparer.Default;
        if (comparer.Equals(method.ContainingType.OriginalDefinition, contract))
        {
            return true;
        }

        var type = receiver as INamedTypeSymbol ?? method.ContainingType;
        foreach (var implemented in type.AllInterfaces)
        {
            if (!comparer.Equals(implemented.OriginalDefinition, contract))
            {
                continue;
            }

            foreach (var member in implemented.GetMembers(method.Name))
            {
                if (type.FindImplementationForInterfaceMember(member) is IMethodSymbol implementation
                    && comparer.Equals(GetOverrideSlot(method), GetOverrideSlot(implementation)))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static IMethodSymbol GetOverrideSlot(IMethodSymbol method)
    {
        while (method.OverriddenMethod is { } overridden)
        {
            method = overridden;
        }
        return method.OriginalDefinition;
    }

    public static EquatableArray<string> GetAttributeTypes(
        this ISymbol symbol,
        ImmutableArray<INamedTypeSymbol> attribute)
    {
        var attributes = symbol.GetAttributes();
        return attributes.IsEmpty ? default : GetAttributeTypes(attributes, attribute);
    }

    public static EquatableArray<string> GetAttributeTypes(
        IEnumerable<AttributeData> attributes,
        ImmutableArray<INamedTypeSymbol> attribute)
    {
        List<string>? result = null;
        foreach (var item in attributes)
        {
            if (item.AttributeClass is { } type
                && type.IsDefinition(attribute)
                && !AnswerProofInspector.DependsOnAnswer(item))
            {
                (result ??= []).Add(type.TypeArguments[0].TypeName());
            }
        }
        return result is null ? default : new(result);
    }

    public static string? DefaultFor(IParameterSymbol parameter, string? typeName = null)
    {
        if (!parameter.HasExplicitDefaultValue)
        {
            return null;
        }
        if (parameter.ExplicitDefaultValue is not { } value)
        {
            return "default";
        }

        var literal = value switch
        {
            float f when float.IsNaN(f) => "float.NaN",
            float.PositiveInfinity => "float.PositiveInfinity",
            float.NegativeInfinity => "float.NegativeInfinity",
            float f => SyntaxFactory.Literal(f).Text,
            double d when double.IsNaN(d) => "double.NaN",
            double.PositiveInfinity => "double.PositiveInfinity",
            double.NegativeInfinity => "double.NegativeInfinity",
            double d => SyntaxFactory.Literal(d).Text,
            decimal m => SyntaxFactory.Literal(m).Text,
            _ => SymbolDisplay.FormatPrimitive(value, quoteStrings: true, useHexadecimalNumbers: false)
        };
        return parameter.Type.TypeKind == TypeKind.Enum
            ? "(" + (typeName ?? parameter.Type.TypeName()) + ")" + literal
            : literal;
    }

    public static string NameOf(ExpressionSyntax syntax)
        => syntax switch
        {
            SimpleNameSyntax name => name.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            _ => ""
        };

    public static ExpressionSyntax ArgumentFor(SeparatedSyntaxList<ArgumentSyntax> arguments, int index, string name)
    {
        if (arguments[index].NameColon is { } named && named.Name.Identifier.ValueText != name)
        {
            foreach (var argument in arguments)
            {
                if (argument.NameColon?.Name.Identifier.ValueText == name)
                {
                    return argument.Expression;
                }
            }
        }
        return arguments[index].Expression;
    }

    public static ExpressionSyntax Unwrap(ExpressionSyntax syntax)
    {
        while (syntax is ParenthesizedExpressionSyntax parentheses)
        {
            syntax = parentheses.Expression;
        }
        return syntax;
    }

    public static bool IsTask(this ITypeSymbol type)
        => type is INamedTypeSymbol { Arity: 1, Name: "ValueTask" or "Task" }
        && type.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks";

    public static ITypeSymbol? FindErrorType(
        SemanticModel model,
        ExpressionSyntax expression,
        CancellationToken cancellationToken)
    {
        if (expression is ObjectCreationExpressionSyntax creation)
        {
            // An explicit type in new E(...) has the same type lookup scope as
            // the enclosing non-generic method. Avoid binding its entire body.
            if (creation.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } method)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = model.GetSpeculativeTypeInfo(
                    method.SpanStart,
                    creation.Type,
                    SpeculativeBindingOption.BindAsTypeOrNamespace);
                if (info.Type is { TypeKind: not TypeKind.Error } type)
                {
                    return type;
                }
            }
            expression = creation.Type;
        }
        return model.GetTypeInfo(expression, cancellationToken).Type;
    }

    public static string? ErrorType(ITypeSymbol? type)
        => type is not null && IsConcreteErrorType(type) ? type.RuntimeErrorName() : null;

    public static bool IsConcreteErrorType(ITypeSymbol type)
        => type.TypeKind is not (TypeKind.Error or TypeKind.Dynamic or TypeKind.TypeParameter)
        && type.SpecialType != SpecialType.System_Object
        && !type.IsAnonymousType
        && !HasOpenType(type);

    public static string RuntimeErrorName(this ITypeSymbol type) => type.RuntimeTypeName();

    public static string RuntimeTypeName(this ITypeSymbol type)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_Int32:
            case SpecialType.System_Int64:
            case SpecialType.System_Boolean:
                return type.TypeName();
            case SpecialType.System_String:
                return "global::System.String";
        }

        if (!ContainsDynamic(type))
        {
            return type.ToDisplayString(s_runtimeTypeFormat);
        }

        var name = new StringBuilder();
        foreach (var part in type.ToDisplayParts(s_runtimeTypeFormat))
        {
            name.Append(part.Symbol is IDynamicTypeSymbol ? "global::System.Object" : part.ToString());
        }
        return name.ToString();
    }

    public static bool HaveSameRuntimeErrorType(ITypeSymbol left, ITypeSymbol right)
    {
        if (SymbolEqualityComparer.Default.Equals(left, right))
        {
            return true;
        }
        if (left is IDynamicTypeSymbol || right is IDynamicTypeSymbol)
        {
            return left.SpecialType == SpecialType.System_Object || right.SpecialType == SpecialType.System_Object;
        }
        if (left is IArrayTypeSymbol leftArray && right is IArrayTypeSymbol rightArray)
        {
            return leftArray.Rank == rightArray.Rank
                && leftArray.IsSZArray == rightArray.IsSZArray
                && HaveSameRuntimeErrorType(leftArray.ElementType, rightArray.ElementType);
        }
        if (left is not INamedTypeSymbol leftNamed || right is not INamedTypeSymbol rightNamed)
        {
            return false;
        }

        leftNamed = leftNamed.TupleUnderlyingType ?? leftNamed.NativeIntegerUnderlyingType ?? leftNamed;
        rightNamed = rightNamed.TupleUnderlyingType ?? rightNamed.NativeIntegerUnderlyingType ?? rightNamed;
        if (!SymbolEqualityComparer.Default.Equals(leftNamed.OriginalDefinition, rightNamed.OriginalDefinition))
        {
            return false;
        }
        for (var i = 0; i < leftNamed.TypeArguments.Length; i++)
        {
            if (!HaveSameRuntimeErrorType(leftNamed.TypeArguments[i], rightNamed.TypeArguments[i]))
            {
                return false;
            }
        }
        return leftNamed.ContainingType is null
            || HaveSameRuntimeErrorType(leftNamed.ContainingType, rightNamed.ContainingType);
    }

    public static bool ContainsDynamic(ITypeSymbol type)
    {
        switch (type)
        {
            case IDynamicTypeSymbol:
                return true;
            case IArrayTypeSymbol array:
                return ContainsDynamic(array.ElementType);
            case INamedTypeSymbol named when named.IsGenericType:
                foreach (var argument in named.TypeArguments)
                {
                    if (ContainsDynamic(argument))
                    {
                        return true;
                    }
                }
                return named.ContainingType is { } parent && ContainsDynamic(parent);
            default:
                return false;
        }
    }

    public static bool HasOpenType(ITypeSymbol type, TypeParameterKind? parameterKind = null)
    {
        if (type is ITypeParameterSymbol parameter)
        {
            return parameterKind is null || parameter.TypeParameterKind == parameterKind;
        }
        if (type is IArrayTypeSymbol array)
        {
            return HasOpenType(array.ElementType, parameterKind);
        }
        if (type is IPointerTypeSymbol pointer)
        {
            return HasOpenType(pointer.PointedAtType, parameterKind);
        }
        if (type is INamedTypeSymbol { IsGenericType: true } named)
        {
            foreach (var argument in named.TypeArguments)
            {
                if (HasOpenType(argument, parameterKind))
                {
                    return true;
                }
            }
            return named.ContainingType is { } parent && HasOpenType(parent, parameterKind);
        }
        return false;
    }

    /// <summary>
    /// Gets whether the type is the <c>Error</c> or <c>Result</c> type that Foam generates in a step. C# does not know
    /// it before the generator runs, but generated code can name it.
    /// </summary>
    public static bool IsGeneratedUnion(this ITypeSymbol type, KnownTypeSymbols symbols)
        => type
            is IErrorTypeSymbol
        {
            Name: "Error" or "Result",
            Arity: 0,
            CandidateSymbols.IsEmpty: true,
            ContainingType: { } step
        }
        && step.HasAttribute(symbols.StepAttribute);

    /// <summary>
    /// Gets whether the type, one of its array elements or one of its type arguments matches.
    /// </summary>
    public static bool HasTypePart(ITypeSymbol type, Func<ITypeSymbol, bool> matches)
        => matches(type)
        || type is IArrayTypeSymbol array && HasTypePart(array.ElementType, matches)
        || type is INamedTypeSymbol named && named.TypeArguments.Any(item => HasTypePart(item, matches));

    /// <summary>
    /// Finds the first matching type among those in the name of the type: the type of the array elements, the type
    /// itself, its containing types and its type arguments.
    /// </summary>
    public static INamedTypeSymbol? FindPart(this ITypeSymbol type, Func<INamedTypeSymbol, bool> matches)
        => type switch
        {
            IArrayTypeSymbol array => array.ElementType.FindPart(matches),
            INamedTypeSymbol named when matches(named) => named,
            INamedTypeSymbol named =>
                named.ContainingType?.FindPart(matches)
                ?? named
                    .TypeArguments.Select(argument => argument.FindPart(matches))
                    .FirstOrDefault(static part => part is not null),
            _ => null
        };

    public static string? FailureType(
        SemanticModel model,
        InvocationExpressionSyntax call,
        CancellationToken cancellationToken)
        => ErrorType(FindFailureType(model, call, cancellationToken));

    public static ITypeSymbol? FindFailureType(
        SemanticModel model,
        InvocationExpressionSyntax call,
        CancellationToken cancellationToken)
    {
        var method = call.Expression is MemberAccessExpressionSyntax access ? access.Name : call.Expression;
        if (method is GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 } generic)
        {
            return FindErrorType(model, generic.TypeArgumentList.Arguments[0], cancellationToken);
        }
        return call.ArgumentList.Arguments.Count == 1
            ? FindErrorType(model, call.ArgumentList.Arguments[0].Expression, cancellationToken)
            : null;
    }
}
