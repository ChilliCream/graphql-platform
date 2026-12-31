using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Reads the factory scopes named by static imports and finds grouped wrappers in source namespaces.
/// </summary>
internal sealed class FactoryUsingResolver(
    CSharpCompilation compilation,
    EquatableArray<int> globalImportTreeIndices,
    CancellationToken cancellationToken)
{
    private EquatableArray<FactoryImportInfo>? _globalImports;
    private readonly Dictionary<string, INamespaceOrTypeSymbol?> _sourceScopes = [with(StringComparer.Ordinal)];
    private readonly Dictionary<INamespaceSymbol, GroupedFactories> _grouped = [with(SymbolEqualityComparer.Default)];

    public INamespaceOrTypeSymbol? FindSourceScope(string path)
    {
        if (path.Length == 0)
        {
            return compilation.Assembly.GlobalNamespace;
        }

        if (!_sourceScopes.TryGetValue(path, out var scope))
        {
            var separator = path.LastIndexOf('.');
            var parent =
                separator < 0 ? compilation.Assembly.GlobalNamespace : FindSourceScope(path.Substring(0, separator));
            scope = parent?.FindMemberScope(path.Substring(separator + 1).TrimStart('@'));
            _sourceScopes.Add(path, scope);
        }
        return scope;
    }

    public IEnumerable<INamedTypeSymbol> FindGroupedWrappers(INamespaceSymbol scope, string name)
        => ReadGroupedFactories(scope)?.FindWrappers(name) ?? [];

    private GroupedFactories? ReadGroupedFactories(INamespaceSymbol scope)
    {
        if (!CanContainSourceFactory(scope, compilation)
            || FindSourceScope(GetNamespacePath(scope)) is not INamespaceSymbol source)
        {
            return null;
        }
        if (!_grouped.TryGetValue(source, out var grouped))
        {
            grouped = new GroupedFactories(source, KnownTypeSymbols.GetOrCreate(compilation), cancellationToken);
            _grouped.Add(source, grouped);
        }
        return grouped;
    }

    public EquatableArray<FactoryImportInfo> ResolveGlobalImports() => _globalImports ??= ReadGlobalImports();

    public static EquatableArray<int> FindGlobalImportTreeIndices(
        CSharpCompilation compilation,
        CancellationToken cancellationToken)
    {
        List<int>? indices = null;
        var trees = compilation.SyntaxTrees;
        for (var i = 0; i < trees.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var unit = (CompilationUnitSyntax)trees[i].GetRoot(cancellationToken);
            if (unit.Usings.Any(static directive => directive.GlobalKeyword.RawKind != 0 && IsFactoryImport(directive)))
            {
                (indices ??= []).Add(i);
            }
        }
        return indices is null ? default : new(indices);
    }

    private EquatableArray<FactoryImportInfo> ReadGlobalImports()
    {
        List<FactoryImportInfo>? imports = null;
        foreach (var index in globalImportTreeIndices)
        {
            var tree = compilation.SyntaxTrees[index];
            var unit = (CompilationUnitSyntax)tree.GetRoot(cancellationToken);
            var model = compilation.GetSemanticModel(tree);
            foreach (var directive in unit.Usings)
            {
                if (directive.GlobalKeyword.RawKind != 0
                    && Resolve(model, directive) is { Count: > 0 } resolved)
                {
                    (imports ??= []).AddRange(resolved);
                }
            }
        }
        return imports is null ? default : new(imports);
    }

    public EquatableArray<FactoryImportInfo> Resolve(SemanticModel model, UsingDirectiveSyntax directive)
    {
        if (!IsFactoryImport(directive) || directive.Name is not { } name)
        {
            return default;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var imported = name.GetLastToken().ValueText;
        if (imported != "Steps")
        {
            return ResolveGroupedImport(model, directive, imported);
        }
        var scope = directive.Name switch
        {
            QualifiedNameSyntax qualified => model.GetSymbolInfo(qualified.Left, cancellationToken).Symbol
                as INamespaceSymbol,
            AliasQualifiedNameSyntax qualified => BindNamespaceAlias(model, qualified, cancellationToken),
            IdentifierNameSyntax identifier => model.GetSymbolInfo(identifier, cancellationToken).Symbol switch
            {
                INamedTypeSymbol { ContainingType: null, Name: "Steps", Arity: 0 } type => type.ContainingNamespace,
                null when directive.Parent is BaseNamespaceDeclarationSyntax ns => model.GetDeclaredSymbol(
                    ns,
                    cancellationToken) as INamespaceSymbol,
                null => compilation.GlobalNamespace,
                _ => null
            },
            _ => null
        };
        return scope is null ? default : new([new(ResolveQualifiedSteps(scope, compilation))]);
    }

    private EquatableArray<FactoryImportInfo> ResolveGroupedImport(
        SemanticModel model,
        UsingDirectiveSyntax directive,
        string name)
    {
        if (directive.Name is not { } syntax)
        {
            return default;
        }
        if (model.GetSymbolInfo(syntax, cancellationToken).Symbol is INamedTypeSymbol bound)
        {
            return bound is not { ContainingType: null, Arity: 0, IsStatic: true } ? default
                : SymbolEqualityComparer.Default.Equals(bound.ContainingAssembly, compilation.Assembly)
                    ? InNamespace(bound.ContainingNamespace)
                : new(
                    ImportedStepContracts
                        .For(compilation)
                        .FindImportedGroups(bound)
                        .Select(group => new FactoryImportInfo(ResolveGroup(group, compilation))));
        }
        if (syntax is QualifiedNameSyntax qualified
            && model.GetSymbolInfo(qualified.Left, cancellationToken).Symbol is INamespaceSymbol qualifiedScope)
        {
            return InNamespace(qualifiedScope);
        }
        if (syntax is AliasQualifiedNameSyntax alias
            && BindNamespaceAlias(model, alias, cancellationToken) is { } scope)
        {
            return InNamespace(scope);
        }
        if (syntax is IdentifierNameSyntax)
        {
            for (
                var ns = directive.Parent is BaseNamespaceDeclarationSyntax around
                    ? model.GetDeclaredSymbol(around, cancellationToken) as INamespaceSymbol
                    : compilation.GlobalNamespace;
                ns is not null;
                ns = ns.ContainingNamespace)
            {
                if (InNamespace(ns) is { Count: > 0 } groups)
                {
                    return groups;
                }
            }
        }
        return default;

        EquatableArray<FactoryImportInfo> InNamespace(INamespaceSymbol ns)
            => ReadGroupedFactories(ns) is { } factories
                ? new(
                    factories.FindGroups(name).Select(group => new FactoryImportInfo(ResolveGroup(group, compilation))))
                : default;
    }

    private static bool IsFactoryImport(UsingDirectiveSyntax directive)
        => directive.StaticKeyword.RawKind != 0
        && directive.Name is { } name
        && name.GetLastToken().ValueText is { } text
        && (text == "Steps" || text.EndsWith("Extensions", StringComparison.Ordinal));

    public static FactoryReceiverInfo ResolveGroup(INamedTypeSymbol group, Compilation compilation)
    {
        var path = group.GetStepPath();
        if (SymbolEqualityComparer.Default.Equals(group.ContainingAssembly, compilation.Assembly))
        {
            return new(path, true) { IsGroup = true };
        }

        var scope = group.NamespaceName();
        var start = scope.Length == 0 ? 0 : scope.Length + 1;
        var container = path.Substring(start).Replace("@", "").Replace('.', '_') + "Extensions";
        return new(path, false, new([group.ContainingAssembly.Identity]))
        {
            IsGroup = true,
            ImportedFactory = scope.Length == 0 ? container : $"{scope.Replace("@", "")}.{container}"
        };
    }

    public static FactoryReceiverInfo ResolveQualifiedSteps(INamespaceSymbol scope, Compilation compilation)
    {
        var path = GetNamespacePath(scope);
        if (CanContainSourceFactory(scope, compilation))
        {
            return new(path, true);
        }
        return new(
            path,
            false,
            new(
                scope
                    .ConstituentNamespaces.Where(static part => part.ContainingAssembly is not null)
                    .Select(static part => part.ContainingAssembly.Identity)));
    }

    public static INamespaceSymbol? BindNamespaceAlias(
        SemanticModel model,
        AliasQualifiedNameSyntax name,
        CancellationToken cancellationToken)
        => name.Alias.Identifier.Text == "global"
            ? model.Compilation.GlobalNamespace
            : model.GetAliasInfo(name.Alias, cancellationToken)?.Target as INamespaceSymbol;

    public static string GetNamespacePath(INamespaceSymbol symbol)
        => symbol.IsGlobalNamespace ? "" : symbol.ToDisplayString();

    private static bool CanContainSourceFactory(INamespaceSymbol scope, Compilation compilation)
        => SymbolEqualityComparer.Default.Equals(scope, compilation.GetCompilationNamespace(scope))
        || scope.ConstituentNamespaces.Any(part =>
            SymbolEqualityComparer.Default.Equals(part.ContainingAssembly, compilation.Assembly)
        );
}
