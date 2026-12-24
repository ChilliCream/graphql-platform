using System.Collections.Immutable;
using System.Text;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Lists the steps of an assembly for the startup check: the leaves that need services, and the compositions whose
/// plans reach closed generic steps of the assembly or services declared inside referenced compositions. The lists
/// of referenced projects are called too. A call into another assembly carries no services, so a referenced leaf is
/// checked only through such a list: not when it is generic, and not when it belongs to a package.
/// </summary>
internal sealed class StepListGenerator : ISyntaxGenerator<StepListInfo?>
{
    private static readonly ISyntaxGenerator<StepListInfo?> s_generator = new StepListGenerator();
    private static readonly IEqualityComparer<ImmutableArray<RecordOutput>> s_sameEntries = new EntryComparer();

    public static void Register(
        IncrementalGeneratorInitializationContext context,
        IncrementalValueProvider<ImmutableArray<RecordOutput>> records)
    {
        var projects = context.AnalyzerConfigOptionsProvider.Select(static (options, _) => ReadProjectNames(options));
        var assembly = context
            .CompilationProvider.Combine(projects)
            .Select(static (pair, _) => GetListingAssembly(pair.Left, pair.Right));
        var list = records
            // Most edits change records without changing an entry. Stop those before any name or list is built.
            .Select(static (items, _) => items)
            .WithComparer(s_sameEntries)
            .Combine(assembly)
            .Select(static (pair, token) => pair.Right is { } found ? Collect(found, pair.Left, token) : null)
            .WithTrackingName("Foam.StepList");

        context.RegisterImplementationSourceOutput(list, s_generator.Generate);
    }

    public void Generate(SourceProductionContext context, StepListInfo? model)
    {
        if (model is not null)
        {
            using IFileBuilder builder = new StepListFileBuilder(model);
            context.AddSource(
                "Foam.StepList.g.cs",
                SourceText.From(builder.Build(context.CancellationToken), Encoding.UTF8));
        }
    }

    // The assembly names of the referenced projects, which the Foam build target passes to the compiler.
    private static EquatableArray<string> ReadProjectNames(AnalyzerConfigOptionsProvider options)
        => options.GlobalOptions.TryGetValue("build_property.FoamProjectReferences", out var names)
            ? new(
                names
                    .Split(['|'], StringSplitOptions.RemoveEmptyEntries)
                    .OrderBy(static name => name, StringComparer.Ordinal))
            : default;

    private static (
        string Name,
        bool DeclaresEmbeddedAttribute,
        EquatableArray<ReferencedStepListInfo> References)? GetListingAssembly(
        Compilation compilation,
        EquatableArray<string> projectNames)
    {
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        return symbols.StepListAttribute is not { } attribute || symbols.ServiceCollection is null
            ? null
            : (
                compilation.AssemblyName ?? "Foam",
                symbols.FindSourceType(WellKnownTypes.EmbeddedAttribute) is not null,
                ReadReferencedLists(compilation, attribute, projectNames));
    }

    private static EquatableArray<ReferencedStepListInfo> ReadReferencedLists(
        Compilation compilation,
        INamedTypeSymbol attribute,
        EquatableArray<string> projectNames)
    {
        if (projectNames.Count == 0)
        {
            return default;
        }

        var lists = new List<ReferencedStepListInfo>();
        foreach (var name in projectNames)
        {
            foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
            {
                if (assembly.Name == name && FindListClass(assembly, attribute) is { } type)
                {
                    lists.Add(NameList(compilation, type));
                }
            }
        }

        return new(lists);
    }

    private static INamedTypeSymbol? FindListClass(IAssemblySymbol assembly, INamedTypeSymbol attribute)
    {
        foreach (var data in assembly.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(data.AttributeClass, attribute)
                && data.ConstructorArguments.Length == 1
                && data.ConstructorArguments[0].Value is INamedTypeSymbol { TypeKind: not TypeKind.Error } type)
            {
                return type;
            }
        }

        return null;
    }

    private static ReferencedStepListInfo NameList(Compilation compilation, INamedTypeSymbol type)
    {
        var names = GeneratedTypeNames.For(compilation);
        if (!names.HasReferenceAliases || names.AliasFor(type.ContainingAssembly) is not { } alias)
        {
            return new(type.TypeName(), ExternAlias: null);
        }

        alias = CSharpIdentifier.Escape(alias);
        return new(alias + "::" + type.TypeName().Substring("global::".Length), alias);
    }

    private static StepListInfo Collect(
        (string Name, bool DeclaresEmbeddedAttribute, EquatableArray<ReferencedStepListInfo> References) assembly,
        ImmutableArray<RecordOutput> records,
        CancellationToken cancellationToken)
    {
        var leaves = new List<StepListLeafInfo>();
        var plans = new List<string>();
        foreach (var item in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadEntry(item.Record) is not { } entry)
            {
                continue;
            }

            var name = CSharpIdentifier.GetQualifiedName(entry.Namespace, entry.Name);
            if (entry.IsLeaf)
            {
                leaves.Add(new(name, entry.Location));
            }
            else
            {
                plans.Add(name);
            }
        }

        leaves.Sort(static (left, right) => string.CompareOrdinal(left.Type, right.Type));
        plans.Sort(StringComparer.Ordinal);
        return new(assembly.Name, assembly.DeclaresEmbeddedAttribute, assembly.References, new(leaves), new(plans));
    }

    // Everything the list takes from a record. It runs for each changed record of an edit, so it must not allocate.
    private static Entry? ReadEntry(RecordGenerationInfo record)
    {
        var contract = record.Contract;

        // A generic step is checked through the calls that close it.
        if (contract.Arity != 0)
        {
            return null;
        }

        if (record.Shape.Kind != ExecutionMethodKind.Composition)
        {
            return contract.Services.Count == 0
                ? null
                : new(contract.Namespace, contract.Name, IsLeaf: true, record.Shape.PlanLocation);
        }

        return record.Plan is { } plan && CallsUnlistedStep(plan)
            ? new(contract.Namespace, contract.Name, IsLeaf: false, Location: null)
            : null;
    }

    // A closed generic step and a step of a referenced assembly are not among the leaves of this list, so the plan of
    // the caller is walked: it reaches the calls of local generic steps and the plans of referenced compositions.
    private static bool CallsUnlistedStep(PlanOperationInfo node)
    {
        if (node.Call is { } call && (call.Step.Arity > 0 || call.IsReferenced))
        {
            return true;
        }

        foreach (var child in node.FlowChildren)
        {
            if (CallsUnlistedStep(child))
            {
                return true;
            }
        }

        return false;
    }

    private readonly record struct Entry(string Namespace, string Name, bool IsLeaf, LocationInfo? Location);

    private sealed class EntryComparer : IEqualityComparer<ImmutableArray<RecordOutput>>
    {
        public bool Equals(ImmutableArray<RecordOutput> x, ImmutableArray<RecordOutput> y)
        {
            if (x.Length != y.Length)
            {
                return false;
            }

            for (var i = 0; i < x.Length; i++)
            {
                if (!ReferenceEquals(x[i].Record, y[i].Record)
                    && ReadEntry(x[i].Record) != ReadEntry(y[i].Record))
                {
                    return false;
                }
            }

            return true;
        }

        public int GetHashCode(ImmutableArray<RecordOutput> records) => records.Length;
    }
}
