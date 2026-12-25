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

    public bool IsObject => Name == ObjectName;

    public EquatableArray<ErrorAccessScope> AccessScopes { get; init; }

    public bool IsRuntimeTagBound { get; init; }

    public bool CanContainBoxedFailure { get; init; }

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

    public bool Covers(ErrorTypeInfo error) => Name == error.Name || IsBaseOf(error);

    // The bases of an interface do not list object.
    public bool IsBaseOf(ErrorTypeInfo error) => Name != error.Name && (IsObject || error.Bases.Contains(Name));

    public bool CanMatch(ErrorTypeInfo error) => !IsClass || !error.IsClass || Covers(error) || error.Covers(this);

    private IdentityKind Identity { get; init; }

    private string? InterfaceDefinition { get; init; }

    private EquatableArray<string> ImplementedInterfaceDefinitions { get; init; }

    public bool CanShareInstanceWith(ErrorTypeInfo other)
    {
        if (Name == other.Name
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
        || other.InterfaceDefinition is { } definition && ImplementedInterfaceDefinitions.Contains(definition);

    private enum IdentityKind
    {
        Unknown,
        Exact,
        Class,
        Interface
    }

    private static IdentityKind ReadIdentity(ITypeSymbol type)
        => !SymbolExtensions.IsConcreteErrorType(type)
            ? IdentityKind.Unknown
            : type.TypeKind switch
            {
                TypeKind.Struct or TypeKind.Enum => IdentityKind.Exact,
                TypeKind.Class => type.IsSealed ? IdentityKind.Exact : IdentityKind.Class,
                TypeKind.Interface => IdentityKind.Interface,
                _ => IdentityKind.Unknown
            };

    private static string? ReadInterfaceDefinition(ITypeSymbol type)
        => type is INamedTypeSymbol { TypeKind: TypeKind.Interface, IsGenericType: true } named
            ? named.OriginalDefinition.GetQualifiedMetadataName()
            : null;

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

    public static ErrorTypeInfo From(ITypeSymbol type, Compilation compilation)
    {
        var names = GeneratedTypeNames.For(compilation);
        var bases = new SortedSet<string>(StringComparer.Ordinal);
        for (var parent = type.BaseType; parent is not null; parent = parent.BaseType)
        {
            bases.Add(names.Format(parent, runtime: true));
        }
        SortedSet<string>? interfaceDefinitions = null;
        var identity = ReadIdentity(type);
        foreach (var @interface in type.AllInterfaces)
        {
            bases.Add(names.Format(@interface, runtime: true));
            if (identity == IdentityKind.Exact
                && ReadInterfaceDefinition(@interface) is { } definition)
            {
                (interfaceDefinitions ??= [with(StringComparer.Ordinal)]).Add(definition);
            }
        }
        return new(
            names.Format(type, runtime: true),
            new(bases),
            type.TypeKind == TypeKind.Class && type is not IArrayTypeSymbol)
        {
            AccessScopes = ReadAccessScopes(type, compilation),
            Visibility = ReadVisibility(type, compilation),
            Identity = identity,
            CanContainBoxedFailure =
                compilation.GetTypeByMetadataName("Foam.Failure") is { } failure
                && compilation.ClassifyCommonConversion(failure, type) is { IsImplicit: true, IsUserDefined: false },
            InterfaceDefinition = ReadInterfaceDefinition(type),
            ImplementedInterfaceDefinitions = interfaceDefinitions is null ? default : new(interfaceDefinitions)
        };
    }
}
