using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Reads the namespaces named by static imports of Steps.
/// </summary>
internal sealed class FactoryUsingResolver(
    CSharpCompilation compilation,
    EquatableArray<int> globalImportTreeIndices,
    CancellationToken cancellationToken)
{
    private EquatableArray<FactoryImportInfo>? _globalImports;
    private readonly Dictionary<string, INamespaceSymbol?> _sourceNamespaces = [with(StringComparer.Ordinal)];

    public INamespaceSymbol? FindSourceNamespace(string path)
    {
        if (path.Length == 0)
        {
            return compilation.Assembly.GlobalNamespace;
        }

        if (!_sourceNamespaces.TryGetValue(path, out var scope))
        {
            var separator = path.LastIndexOf('.');
            var parent =
                separator < 0
                    ? compilation.Assembly.GlobalNamespace
                    : FindSourceNamespace(path.Substring(0, separator));
            var name = path.Substring(separator + 1).TrimStart('@');
            scope = parent?.GetNamespaceMembers().FirstOrDefault(ns => ns.Name == name);
            _sourceNamespaces.Add(path, scope);
        }
        return scope;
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
                    && Resolve(model, directive) is { } import)
                {
                    (imports ??= []).Add(import);
                }
            }
        }
        return imports is null ? default : new(imports);
    }

    public FactoryImportInfo? Resolve(SemanticModel model, UsingDirectiveSyntax directive)
    {
        if (!IsFactoryImport(directive))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var scope = directive.Name switch
        {
            QualifiedNameSyntax qualified => model.GetSymbolInfo(qualified.Left, cancellationToken).Symbol
                as INamespaceSymbol,
            AliasQualifiedNameSyntax qualified => BindNamespaceAlias(model, qualified, cancellationToken),
            IdentifierNameSyntax name => model.GetSymbolInfo(name, cancellationToken).Symbol switch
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
        return scope is null ? null : new(ResolveQualifiedSteps(scope, compilation));
    }

    private static bool IsFactoryImport(UsingDirectiveSyntax directive)
        => directive.StaticKeyword.RawKind != 0
        && directive.Name switch
        {
            IdentifierNameSyntax { Identifier.ValueText: "Steps" } => true,
            QualifiedNameSyntax { Right: IdentifierNameSyntax { Identifier.ValueText: "Steps" } } => true,
            AliasQualifiedNameSyntax { Name: IdentifierNameSyntax { Identifier.ValueText: "Steps" } } => true,
            _ => false
        };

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
