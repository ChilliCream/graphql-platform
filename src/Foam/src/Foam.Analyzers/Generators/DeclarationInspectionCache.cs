using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Generators;

/// <summary>
/// One cache per declaration surface. A driver may fork, so entries contain
/// immutable results and the cache never assumes a particular edit order.
/// </summary>
internal sealed class DeclarationInspectionCache(ConditionalWeakTable<SyntaxTree, SyntaxTree> equivalentTrees)
{
    private readonly ConditionalWeakTable<SyntaxTree, FileInspection> _files = new();
    private readonly ConditionalWeakTable<SyntaxTree, ConcurrentDictionary<int, PlanNodeSemanticInput>> _plans = new();
    private readonly object _importsLock = new();
    private EquatableArray<int>? _globalImportTreeIndices;

    public PlanRejectionChecks Rejections { get; } = new();

    public ImmutableArray<InspectionInfo> Inspect(Compilation compilation, CancellationToken cancellationToken)
        => InspectBatch(compilation, cancellationToken).Declarations;

    public InspectionBatch InspectBatch(Compilation compilation, CancellationToken cancellationToken)
    {
        var csharpCompilation = (CSharpCompilation)compilation;
        EquatableArray<int> globalImportTreeIndices;
        lock (_importsLock)
        {
            globalImportTreeIndices = _globalImportTreeIndices ??= FactoryUsingResolver.FindGlobalImportTreeIndices(
                csharpCompilation,
                cancellationToken);
        }
        // Tree ordinals survive body-only edits. Resolve symbols against the current compilation.
        var usingResolver = new FactoryUsingResolver(csharpCompilation, globalImportTreeIndices, cancellationToken);
        var results = ImmutableArray.CreateBuilder<InspectionInfo>();
        ImmutableArray<DeclarationInfo>.Builder? pendingLoops = null;
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_files.TryGetValue(tree, out var cached) || !cached.HasCurrentDependencies(compilation))
            {
                var file = InspectFile(compilation, tree, usingResolver, cancellationToken);
                if (!file.HasExternalParts)
                {
                    // The current inspection supplies the dependencies even when its results are equal.
                    if (equivalentTrees.TryGetValue(tree, out var originalTree)
                        && _files.TryGetValue(originalTree, out var originalFile)
                        && file.Results.AsSpan().SequenceEqual(originalFile.Results.AsSpan()))
                    {
                        file = file with { Results = originalFile.Results };
                    }

                    if (cached is not null)
                    {
                        // Another fork may publish between these calls. Each reader checks its own dependencies.
                        _files.Remove(tree);
                    }
                    _files.GetValue(tree, _ => file);
                }
                cached = file;
            }
            results.AddRange(cached.Results);
            if (cached is FileWithPendingLoops loops)
            {
                (pendingLoops ??= ImmutableArray.CreateBuilder<DeclarationInfo>()).AddRange(loops.Plans);
            }
        }
        return new(
            results.ToImmutable(),
            pendingLoops is null ? null : new(new(pendingLoops.ToImmutable()), new(compilation, this)));
    }

    /// <summary>
    /// Reuses a completed semantic input only for the same authored tree and equivalent linked record.
    /// </summary>
    public PlanNodeSemanticInput GetPlanInput(Compilation compilation, RecordGenerationInfo record)
    {
        var source = record.Authored!;
        var tree = PlanNodeSemanticInspector.FindUniqueTree(compilation, source.OriginalPath ?? source.Path);
        if (tree is null)
        {
            return new(compilation, record);
        }

        // This cache belongs to one declaration surface, so competing declarations,
        // imports, reference changes and options changes cannot reuse these entries.
        var byMethod = _plans.GetOrCreateValue(tree);
        if (byMethod.TryGetValue(source.Start, out var existing) && existing.Record == record)
        {
            return existing;
        }

        // Keep one completed version per site, including when a driver forks.
        return new(compilation, record) { Remember = read => byMethod[source.Start] = read };
    }

    private FileInspection InspectFile(
        Compilation compilation,
        SyntaxTree tree,
        FactoryUsingResolver usingResolver,
        CancellationToken cancellationToken)
    {
        SemanticModel? model = null;
        ImmutableArray<InspectionInfo>.Builder? results = null;
        ImmutableArray<DeclarationInfo>.Builder? pendingLoops = null;
        var inspector = new DeclarationInspector(usingResolver);
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        var root = tree.GetRoot(cancellationToken);
        foreach (
            var node in root.DescendantNodes(static parent =>
                parent is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax
            ))
        {
            if (node is not TypeDeclarationSyntax { AttributeLists.Count: > 0 } syntax)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            model ??= compilation.GetSemanticModel(tree);
            if (inspector.TryHandle(symbols, syntax, model, cancellationToken, out var info))
            {
                var inspection = (InspectionInfo)info!;
                (results ??= ImmutableArray.CreateBuilder<InspectionInfo>()).Add(inspection);
                if (inspection.Declaration is { Body.HasUnresolvedForEach: true } plan)
                {
                    (pendingLoops ??= ImmutableArray.CreateBuilder<DeclarationInfo>()).Add(plan);
                }
            }
        }

        var dependencyTrees = inspector
            .Dependencies?.Select(static tree => new WeakReference<SyntaxTree>(tree))
            .ToImmutableArray();
        var inspected = results?.ToImmutable() ?? [];
        var dependencies = dependencyTrees ?? [];
        return pendingLoops is null
            ? new FileInspection(inspected, inspector.HasExternalParts, dependencies)
            : new FileWithPendingLoops(inspected, inspector.HasExternalParts, dependencies, pendingLoops.ToImmutable());
    }

    internal readonly record struct InspectionBatch(
        ImmutableArray<InspectionInfo> Declarations,
        ForEachAnalysisInput? ForEach);

    private sealed record FileWithPendingLoops(
        ImmutableArray<InspectionInfo> Results,
        bool HasExternalParts,
        ImmutableArray<WeakReference<SyntaxTree>> Dependencies,
        ImmutableArray<DeclarationInfo> Plans) : FileInspection(Results, HasExternalParts, Dependencies);

    private record FileInspection(
        ImmutableArray<InspectionInfo> Results,
        bool HasExternalParts,
        ImmutableArray<WeakReference<SyntaxTree>> Dependencies)
    {
        public bool HasCurrentDependencies(Compilation compilation)
        {
            foreach (var dependency in Dependencies)
            {
                if (!dependency.TryGetTarget(out var tree) || !compilation.ContainsSyntaxTree(tree))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
