using System.Collections.Immutable;
using System.Text;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Gives the steps that require a condition a method <c>Assume&lt;TCondition&gt;()</c>, with which a test runs a step on
/// its own. C# cannot infer the type of the step when a call names the condition, so each step needs its own method.
/// </summary>
internal sealed class AssumptionGenerator : ISyntaxGenerator<AssumptionInfo>
{
    private static readonly ISyntaxGenerator<AssumptionInfo> s_generator = new AssumptionGenerator();

    public static void Register(
        IncrementalGeneratorInitializationContext context,
        IncrementalValuesProvider<DeclarationInfo> steps,
        IncrementalValueProvider<bool> isUnsupportedVersion)
    {
        var project = context.CompilationProvider.Select(
            static (compilation, _) =>
            {
                var symbols = KnownTypeSymbols.GetOrCreate(compilation);
                return (
                    symbols.ReferencesTesting,
                    DeclaresEmbeddedAttribute: symbols.ReferencesTesting
                        && symbols.FindSourceType(WellKnownTypes.EmbeddedAttribute) is not null);
            });
        var guarded = steps
            .Where(static step => step.Shape.Flags.HasFlag(RecordFlags.CanAssume))
            .Select(static (step, _) => ReadStep(step))
            .Collect();
        var assumed = context
            .SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => AssumptionInspector.IsFirstCall(node),
                static (syntax, token) => AssumptionInspector.Read(syntax.SemanticModel, syntax.Node, token))
            .Where(static step => step is not null)
            .Select(static (step, _) => step!)
            .Collect();
        var assumptions = guarded
            .Combine(assumed)
            .Combine(project)
            .Combine(isUnsupportedVersion)
            .SelectMany(
                static (input, _) =>
                {
                    var (((declared, used), (referencesTesting, declaresEmbeddedAttribute)), isUnsupported) = input;
                    return !referencesTesting || isUnsupported || declared.IsEmpty && used.IsEmpty
                        ? []
                        : ImmutableArray.Create(CreateModel(declared, used, declaresEmbeddedAttribute));
                })
            .WithTrackingName("Foam.Assumptions");

        context.RegisterSourceOutput(assumptions, s_generator.Generate);
    }

    public void Generate(SourceProductionContext context, AssumptionInfo model)
    {
        using IFileBuilder builder = new AssumptionFileBuilder(model);
        context.AddSource(
            "Foam.Assumptions.g.cs",
            SourceText.From(builder.Build(context.CancellationToken), Encoding.UTF8));
    }

    private static GuardedStepInfo ReadStep(DeclarationInfo step)
    {
        var (shape, contract, _) = step;
        var hasMember = shape.Flags.HasFlag(RecordFlags.HasAssumeMember);
        return new(
            shape.Group?.Namespace ?? contract.Namespace,
            $"partial {shape.Declaration} {CSharpIdentifier.Escape(contract.Name)}{shape.TypeParameters}",
            CSharpIdentifier.GetQualifiedName(contract.Namespace, contract.Name) + shape.TypeParameters,
            shape.TypeParameters,
            !hasMember)
        {
            Group = shape.Group,
            CanHaveExtension = hasMember && shape.TypeParameters is null && !shape.OmitFactory
        };
    }

    private static AssumptionInfo CreateModel(
        ImmutableArray<GuardedStepInfo> declared,
        ImmutableArray<AssumedStepInfo> used,
        bool declaresEmbeddedAttribute)
    {
        // An extension method would need the type parameters of an open step next to the condition.
        var extensions = declared
            .Where(static step => step.CanHaveExtension)
            .Select(static step => step.Type)
            .Concat(used.GroupBy(static step => step.RuntimeName, StringComparer.Ordinal).Select(SelectName));
        return new(
            new(
                used.SelectMany(static step => step.ExternAliases)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(static alias => alias, StringComparer.Ordinal)),
            new(
                declared
                    .Where(static step => step.CanHaveMember)
                    .OrderBy(static step => step.Namespace, StringComparer.Ordinal)
                    .ThenBy(static step => step.Type, StringComparer.Ordinal)),
            new(extensions.OrderBy(static type => type, StringComparer.Ordinal)),
            declaresEmbeddedAttribute);
    }

    // C# accepts one method for types that differ only in the names of tuple elements or in 'dynamic'.
    private static string SelectName(IGrouping<string, AssumedStepInfo> steps)
    {
        var name = steps.First().Name;
        return steps.All(step => step.Name == name) ? name : steps.Key;
    }
}
