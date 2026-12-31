using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Helpers;

internal static class PrivateConditionScopes
{
    private const string Global = "global::";
    private const string Encoded = "private:";
    private static readonly char[] s_compoundTypeCharacters = ['<', '[', '?', '*', '(', ':'];

    public static IEnumerable<string> Read(ITypeSymbol type, Compilation? consumer = null)
    {
        if (type is IArrayTypeSymbol array)
        {
            foreach (var scope in Read(array.ElementType, consumer))
            {
                yield return scope;
            }
        }
        else if (type is INamedTypeSymbol named)
        {
            if (named.ContainingType is { } container)
            {
                if (named.DeclaredAccessibility == Accessibility.Private
                    || consumer is not null
                        && named.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal
                        && !named.IsInternalVisibleTo(consumer))
                {
                    yield return Global + container.GetStepPath();
                }
                foreach (var scope in Read(container, consumer))
                {
                    yield return scope;
                }
            }
            else if (consumer is not null
                && named.DeclaredAccessibility == Accessibility.Internal
                && !named.IsInternalVisibleTo(consumer))
            {
                yield return Global + named.ContainingAssembly.Name;
            }
            foreach (var argument in named.TypeArguments)
            {
                foreach (var scope in Read(argument, consumer))
                {
                    yield return scope;
                }
            }
        }
    }

    public static bool IsVisibleInside(ITypeSymbol type, INamedTypeSymbol owner, Compilation compilation)
        => type switch
        {
            IArrayTypeSymbol array => IsVisibleInside(array.ElementType, owner, compilation),
            INamedTypeSymbol named => compilation.IsSymbolAccessibleWithin(named, owner)
                && named.DeclaredAccessibility is not (Accessibility.Protected or Accessibility.ProtectedAndInternal)
                && (
                    named.DeclaredAccessibility != Accessibility.ProtectedOrInternal
                    || named.IsInternalVisibleTo(compilation))
                && (named.ContainingType is null || IsVisibleInside(named.ContainingType, owner, compilation))
                && named.TypeArguments.All(argument => IsVisibleInside(argument, owner, compilation)),
            _ => true
        };

    public static bool Contains(string scope, string owner)
        => owner == scope || owner.StartsWith(scope + ".", StringComparison.Ordinal);

    public static bool IsEncoded(string name) => name.StartsWith(Encoded, StringComparison.Ordinal);

    public static string? Encode(string fact)
        => fact.StartsWith(Global, StringComparison.Ordinal)
        && fact.IndexOfAny(s_compoundTypeCharacters, Global.Length) < 0
            ? Encoded + fact.Substring(Global.Length)
            : null;

    public static INamedTypeSymbol? Resolve(string name, INamedTypeSymbol step, Compilation compilation)
    {
        var fact = name.Substring(Encoded.Length);
        INamedTypeSymbol? condition = null;
        for (var group = step.ContainingType; group is not null; group = group.ContainingType)
        {
            var prefix = group.GetStepPath() + ".";
            if (!fact.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var candidate = group;
            foreach (var part in fact.Substring(prefix.Length).Split('.'))
            {
                var matches = candidate.GetTypeMembers(part.TrimStart('@'), 0);
                if (matches.Length != 1)
                {
                    candidate = null;
                    break;
                }
                candidate = matches[0];
            }

            if (candidate is not null
                && compilation.IsSymbolAccessibleWithin(candidate, step)
                && Read(candidate).Any())
            {
                if (condition is not null
                    && !SymbolEqualityComparer.Default.Equals(condition, candidate))
                {
                    return null;
                }
                condition = candidate;
            }
        }
        return condition;
    }
}
