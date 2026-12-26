using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Indexes the possible extensions with a ref receiver by lexical scope, before the receiver type is known.
/// </summary>
internal sealed class RefExtensionNames
{
    private static readonly ConditionalWeakTable<Compilation, RefExtensionNames> s_compilations = new();
    private readonly ConcurrentDictionary<(SyntaxTree Tree, int Namespace), HashSet<string>> _scopes = new();
    private readonly ConcurrentDictionary<INamespaceOrTypeSymbol, HashSet<string>> _containers = new(
        SymbolEqualityComparer.Default);

    public static HashSet<string> InScope(
        SemanticModel model,
        MethodDeclarationSyntax method,
        CancellationToken cancellationToken)
    {
        var index = s_compilations.GetValue(model.Compilation, static _ => new());
        var scope = method.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>();
        var key = (method.SyntaxTree, scope?.SpanStart ?? -1);
        if (!index._scopes.TryGetValue(key, out var names))
        {
            names = index._scopes.GetOrAdd(key, index.ReadScope(model, method.SpanStart, cancellationToken));
        }
        return names;
    }

    private HashSet<string> ReadScope(SemanticModel model, int position, CancellationToken cancellationToken)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (
            var ns =
                model.GetEnclosingSymbol(position, cancellationToken)?.ContainingNamespace
                ?? model.Compilation.GlobalNamespace;
            ns is not null;
            ns = ns.ContainingNamespace)
        {
            Add(model.Compilation.GetCompilationNamespace(ns) ?? ns);
        }
        foreach (var scope in model.GetImportScopes(position, cancellationToken))
        {
            foreach (var import in scope.Imports)
            {
                Add(import.NamespaceOrType);
            }
        }
        return names;

        void Add(INamespaceOrTypeSymbol container)
            => names.UnionWith(_containers.GetOrAdd(container, static symbol => ReadContainer(symbol)));
    }

    private static HashSet<string> ReadContainer(INamespaceOrTypeSymbol container)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (container is INamespaceSymbol ns)
        {
            foreach (var part in ns.ConstituentNamespaces)
            {
                if (part.ContainingAssembly?.MightContainExtensionMethods == false)
                {
                    continue;
                }
                foreach (var type in part.GetTypeMembers())
                {
                    Add(type);
                }
            }
        }
        else if (container is INamedTypeSymbol type)
        {
            Add(type);
        }
        return names;

        void Add(INamedTypeSymbol type)
        {
            if (!type.MightContainExtensionMethods)
            {
                return;
            }
            foreach (var member in type.GetMembers())
            {
                if (member is IMethodSymbol { IsExtensionMethod: true, Parameters: { IsEmpty: false } parameters }
                    && parameters[0].RefKind == RefKind.Ref)
                {
                    names.Add(member.Name + "()");
                }
            }
            foreach (var extension in type.GetTypeMembers())
            {
                if (extension is not { IsExtension: true, ExtensionParameter.RefKind: RefKind.Ref })
                {
                    continue;
                }
                foreach (var member in extension.GetMembers())
                {
                    if (member
                        is IPropertySymbol { IsStatic: false }
                            or IMethodSymbol { IsStatic: false, MethodKind: MethodKind.Ordinary })
                    {
                        names.Add(
                            member switch
                            {
                                IPropertySymbol { IsIndexer: true } => VariableUse.Indexer,
                                IMethodSymbol => member.Name + "()",
                                _ => member.Name
                            });
                    }
                }
            }
        }
    }
}
