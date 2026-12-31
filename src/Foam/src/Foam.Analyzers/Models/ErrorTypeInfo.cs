using System.Text;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Models;

internal sealed record ErrorTypeInfo(string Name, EquatableArray<string> Bases, bool IsClass)
{
    private const string ObjectName = "global::System.Object";

    /// <summary>
    /// The type that stands for every error, also for one that no contract lists.
    /// </summary>
    public static ErrorTypeInfo Object { get; } = new(ObjectName, default, IsClass: true);

    public bool IsObject => TypeKey == ObjectName;

    public EquatableArray<ErrorAccessScope> AccessScopes { get; init; }

    public bool IsRuntimeTagBound { get; init; }

    public bool CanContainBoxedFailure { get; init; }

    public bool CannotExportHandledType { get; init; }

    /// <summary>
    /// Gets the name of the type without its namespace, its containing types and its type arguments.
    /// </summary>
    public string ShortName { get; init; } = "";

    /// <summary>
    /// Gets whether the name was chosen for the error. The name of a <c>string</c>, an array or a tuple says nothing.
    /// </summary>
    public bool HasDescriptiveName { get; init; }

    public bool IsInterface { get; init; }

    /// <summary>
    /// Gets whether the error has a text for the caller in a public <c>Message</c> property. The message of an
    /// exception is written for a log and does not count, and neither does a property with <c>[GraphQLIgnore]</c>.
    /// </summary>
    public bool HasMessage { get; init; }

    /// <summary>
    /// Gets whether <c>Message</c> alone gives the GraphQL type of the error the field <c>message: String!</c>.
    /// </summary>
    public bool HasRequiredMessage { get; init; }

    /// <summary>
    /// Gets whether the compiler or an analyzer reports the name of the type, for example because it is obsolete.
    /// </summary>
    public bool IsUseReported { get; init; }

    /// <summary>
    /// Gets whether the error can be an object type of a GraphQL schema.
    /// </summary>
    public bool CanBeGraphQLObject { get; init; }

    private ErrorVisibility Visibility { get; init; }

    // Carried through recovery so only an escaping occurrence can report FOAM222.
    public LocationInfo? InaccessibleSite { get; private init; }

    private enum ErrorVisibility
    {
        Public,
        Internal,
        Restricted
    }

    public ErrorTypeInfo AtExposure(string stepVisibility, LocationInfo site)
        => Visibility == ErrorVisibility.Restricted
        || stepVisibility == "public" && Visibility == ErrorVisibility.Internal
            ? this with { InaccessibleSite = site }
            : this;

    public ErrorTypeInfo AsRuntimeTag() => this with { IsRuntimeTagBound = Identity != IdentityKind.Exact };

    public ErrorTypeInfo Join(ErrorTypeInfo other)
    {
        // The occurrence carrying the runtime bound may not be the one that exposes the type.
        var type = IsRuntimeTagBound || !other.IsRuntimeTagBound && InaccessibleSite is not null ? this : other;
        var site = InaccessibleSite ?? other.InaccessibleSite;
        return type.InaccessibleSite == site ? type : type with { InaccessibleSite = site };
    }

    public readonly record struct ErrorAccessScope(string DeclaringType, bool AllowsDerived);

    public bool Covers(ErrorTypeInfo error) => HasSameType(error) || IsBaseOf(error);

    // The bases of an interface do not list object.
    public bool IsBaseOf(ErrorTypeInfo error) => !HasSameType(error) && (IsObject || error.Bases.Contains(TypeKey));

    public bool HasSameType(ErrorTypeInfo other) => TypeKey == other.TypeKey;

    public bool CanMatch(ErrorTypeInfo error) => !IsClass || !error.IsClass || Covers(error) || error.Covers(this);

    private IdentityKind Identity { get; init; }

    private string TypeKey { get; init; } = Name;

    private string? VariantInterfaceDefinition { get; init; }

    private EquatableArray<string> ImplementedVariantInterfaces { get; init; }

    // A concrete class can occur itself, not just as a subclass that matches another pattern.
    public bool CanMatchDeclaredCase(ErrorTypeInfo pattern)
        => Identity == IdentityKind.ConcreteClass
        || Identity == IdentityKind.Exact && pattern.VariantInterfaceDefinition is not null
            ? pattern.Covers(this)
            : CanShareInstanceWith(pattern);

    public bool CanShareInstanceWith(ErrorTypeInfo other)
    {
        if (HasSameType(other)
            || Identity == IdentityKind.Unknown
            || other.Identity == IdentityKind.Unknown)
        {
            return true;
        }

        if (Identity == IdentityKind.Exact)
        {
            return IsAssignableTo(other);
        }

        if (other.Identity == IdentityKind.Exact)
        {
            return other.IsAssignableTo(this);
        }

        // Two open classes must have a common inheritance chain. A subclass can add interfaces.
        return Identity == IdentityKind.Interface
            || other.Identity == IdentityKind.Interface
            || Covers(other)
            || other.Covers(this);
    }

    private bool IsAssignableTo(ErrorTypeInfo other)
        => other.Covers(this)
        // Constructed interface names alone cannot rule out variance.
        || other.VariantInterfaceDefinition is { } definition && ImplementedVariantInterfaces.Contains(definition);

    private enum IdentityKind
    {
        Unknown,
        Exact,
        ConcreteClass,
        AbstractClass,
        Interface
    }

    private static IdentityKind ReadIdentity(ITypeSymbol type)
        => !SymbolExtensions.IsConcreteErrorType(type)
            ? IdentityKind.Unknown
            : type.TypeKind switch
            {
                TypeKind.Struct or TypeKind.Enum => IdentityKind.Exact,
                TypeKind.Class when type.IsSealed => IdentityKind.Exact,
                TypeKind.Class => type.IsAbstract ? IdentityKind.AbstractClass : IdentityKind.ConcreteClass,
                TypeKind.Interface => IdentityKind.Interface,
                _ => IdentityKind.Unknown
            };

    private static string? ReadVariantInterfaceDefinition(ITypeSymbol type)
        => type is INamedTypeSymbol { TypeKind: TypeKind.Interface } named
        && named.OriginalDefinition.TypeParameters.Any(static parameter => parameter.Variance != VarianceKind.None)
            ? $"{named.ContainingAssembly.Identity}:{named.OriginalDefinition.GetQualifiedMetadataName()}"
            : null;

    private static string ReadTypeKey(ITypeSymbol type, Compilation compilation)
    {
        if (type.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType)
        {
            return type.RuntimeTypeName();
        }

        var identity = new StringBuilder(type.RuntimeTypeName());
        foreach (var part in type.ToDisplayParts(SymbolExtensions.s_runtimeTypeFormat))
        {
            var symbol =
                part.Symbol is IDynamicTypeSymbol ? compilation.GetSpecialType(SpecialType.System_Object) : part.Symbol;
            if (symbol is INamedTypeSymbol { ContainingAssembly: { } assembly })
            {
                identity.Append('[').Append(assembly.Identity).Append(']');
            }
        }
        return identity.ToString();
    }

    private static EquatableArray<ErrorAccessScope> ReadAccessScopes(ITypeSymbol type, Compilation compilation)
    {
        List<ErrorAccessScope>? scopes = null;
        Collect(type);
        return scopes is null ? default : new(scopes);

        void Collect(ITypeSymbol current)
        {
            if (current is IArrayTypeSymbol array)
            {
                Collect(array.ElementType);
            }
            else if (current is INamedTypeSymbol named)
            {
                if (named.ContainingType is { } containing)
                {
                    if (named.DeclaredAccessibility
                            is Accessibility.Private
                                or Accessibility.Protected
                                or Accessibility.ProtectedAndInternal
                        || IsForeignProtectedInternal(named, compilation))
                    {
                        (scopes ??= []).Add(
                            new(
                                containing.OriginalDefinition.GetQualifiedMetadataName(),
                                named.DeclaredAccessibility != Accessibility.Private));
                    }
                    Collect(containing);
                }

                foreach (var argument in named.TypeArguments)
                {
                    Collect(argument);
                }
            }
        }
    }

    // Outside its assembly and friends, protected internal grants only the protected half.
    private static bool IsForeignProtectedInternal(INamedTypeSymbol type, Compilation compilation)
        => type.DeclaredAccessibility == Accessibility.ProtectedOrInternal && !type.IsInternalVisibleTo(compilation);

    private static ErrorVisibility ReadVisibility(ITypeSymbol type, Compilation compilation)
    {
        if (type is IArrayTypeSymbol array)
        {
            return ReadVisibility(array.ElementType, compilation);
        }
        if (type is not INamedTypeSymbol named)
        {
            return ErrorVisibility.Public;
        }

        var visibility = named.DeclaredAccessibility switch
        {
            Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal =>
                ErrorVisibility.Restricted,
            Accessibility.ProtectedOrInternal when IsForeignProtectedInternal(named, compilation) =>
                ErrorVisibility.Restricted,
            Accessibility.Internal or Accessibility.ProtectedOrInternal => ErrorVisibility.Internal,
            _ => ErrorVisibility.Public
        };
        if (named.ContainingType is { } containing)
        {
            visibility = Narrower(visibility, ReadVisibility(containing, compilation));
        }
        foreach (var argument in named.TypeArguments)
        {
            visibility = Narrower(visibility, ReadVisibility(argument, compilation));
        }
        return visibility;

        static ErrorVisibility Narrower(ErrorVisibility left, ErrorVisibility right) => left > right ? left : right;
    }

    private static string ReadShortName(ITypeSymbol type)
        => type is IArrayTypeSymbol array ? ReadShortName(array.ElementType) + "[]" : type.Name;

    private static bool ReadHasDescriptiveName(ITypeSymbol type)
        => type is INamedTypeSymbol { IsTupleType: false, OriginalDefinition.SpecialType: SpecialType.None };

    // A property with another name or type is not the field 'message: String!'. A deprecated one cannot be the field of
    // the error interface.
    private static bool IsRequiredMessage(IPropertySymbol message)
        => message.NullableAnnotation == NullableAnnotation.NotAnnotated
        && !message.GetAttributes().Any(static attribute =>
            attribute.AttributeClass is { } type
            && (type.ToDisplayString() == WellKnownTypes.GraphQLNameAttribute
                || type.ToDisplayString() == WellKnownTypes.GraphQLDeprecatedAttribute
                || type.ToDisplayString() == WellKnownTypes.GraphQLTypeAttribute
                || type.BaseType?.ToDisplayString() == WellKnownTypes.GraphQLTypeAttribute)
        );

    /// <summary>
    /// Finds the property with the text for the caller, also when the compiler or an analyzer reports reading it.
    /// </summary>
    public static IPropertySymbol? FindMessage(ITypeSymbol type, Compilation compilation)
    {
        var exception = compilation.GetTypeByMetadataName("System.Exception");
        ISymbol? message = null;
        for (var current = type; current is not null; current = current.BaseType)
        {
            // A base type from an assembly that the project does not reference can be an exception too.
            if (current.TypeKind == TypeKind.Error || SymbolEqualityComparer.Default.Equals(current, exception))
            {
                return null;
            }
            message ??= current.GetMembers("Message").FirstOrDefault();
        }

        if (type.TypeKind == TypeKind.Interface)
        {
            // C# needs every base interface to find a property, also when the interface declares it itself.
            if (type.AllInterfaces.Any(static item => item.TypeKind == TypeKind.Error))
            {
                return null;
            }

            if (message is null)
            {
                // C# cannot choose between the properties of two interfaces.
                var inherited = type.AllInterfaces.SelectMany(static item => item.GetMembers("Message")).ToArray();
                message = inherited.Length == 1 ? inherited[0] : null;
            }
        }
        return message is IPropertySymbol
        {
            IsStatic: false,
            Type.SpecialType: SpecialType.System_String,
            GetMethod.DeclaredAccessibility: Accessibility.Public
        } property
            && !property.GetAttributes().Any(static attribute =>
                attribute.AttributeClass?.ToDisplayString() == WellKnownTypes.GraphQLIgnoreAttribute
            )
                ? property
                : null;
    }

    public static ErrorTypeInfo From(ITypeSymbol type, Compilation compilation)
    {
        var names = GeneratedTypeNames.For(compilation);
        var bases = new SortedSet<string>(StringComparer.Ordinal);
        for (var parent = type.BaseType; parent is not null; parent = parent.BaseType)
        {
            bases.Add(ReadTypeKey(parent, compilation));
        }
        SortedSet<string>? variantInterfaces = null;
        var identity = ReadIdentity(type);
        foreach (var @interface in type.AllInterfaces)
        {
            bases.Add(ReadTypeKey(@interface, compilation));
            if (identity == IdentityKind.Exact
                && ReadVariantInterfaceDefinition(@interface) is { } definition)
            {
                (variantInterfaces ??= [with(StringComparer.Ordinal)]).Add(definition);
            }
        }
        var message = FindMessage(type, compilation);
        if (message?.FindReportedUse(compilation) is not null)
        {
            message = null;
        }
        var hasRequiredMessage = message is not null && IsRequiredMessage(message);
        return new(
            names.Format(type, runtime: true),
            new(bases),
            type.TypeKind == TypeKind.Class && type is not IArrayTypeSymbol)
        {
            AccessScopes = ReadAccessScopes(type, compilation),
            Visibility = ReadVisibility(type, compilation),
            Identity = identity,
            TypeKey = ReadTypeKey(type, compilation),
            CanContainBoxedFailure =
                compilation.GetTypeByMetadataName("Foam.Failure") is { } failure
                && compilation.ClassifyCommonConversion(failure, type) is { IsImplicit: true, IsUserDefined: false },
            VariantInterfaceDefinition = ReadVariantInterfaceDefinition(type),
            ImplementedVariantInterfaces = variantInterfaces is null ? default : new(variantInterfaces),
            ShortName = ReadShortName(type),
            HasDescriptiveName = ReadHasDescriptiveName(type),
            IsInterface = type.TypeKind == TypeKind.Interface,
            HasMessage = message is not null,
            HasRequiredMessage = hasRequiredMessage,
            IsUseReported = type.IsUseReported(compilation),
            // The type of an error without such a message is registered after the types of all arguments.
            CanBeGraphQLObject = type.CanBeGraphQLObject() && (hasRequiredMessage || !type.HasFieldWithArguments())
        };
    }
}
