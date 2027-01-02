using System.Collections.Immutable;
using Foam.Analyzers.Filters;
using Foam.Analyzers.Generators;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers;

/// <summary>
/// Generates executable steps, their message contracts and optional mediator registrations.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class FoamGenerator : IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var isUnsupportedVersion = LanguageVersionGenerator.Register(context);

        var cache = context
            .CompilationProvider.Select(static (compilation, _) => new DeclarationSurface(compilation))
            .WithComparer(DeclarationSurface.Comparer)
            .WithTrackingName("Foam.DeclarationSurface")
            .Select(static (surface, _) => surface.CreateInspectionCache())
            .WithTrackingName("Foam.InspectionCache");

        var inspection = context
            .CompilationProvider.Combine(cache)
            .Select(static (pair, token) => pair.Right.InspectBatch(pair.Left, token));
        var inspections = inspection
            .SelectMany(static (batch, _) => batch.Declarations)
            .WithTrackingName("Foam.Inspect");
        var forEach = inspection.Select(static (batch, _) => batch.ForEach);
        var records = new RecordGenerator(context, cache);
        records.AddDiagnostics(inspections.Select(static (result, _) => result.Diagnostics));
        var steps = inspections
            .Where(static result => result.Declaration is not null)
            .Select(static (result, _) => result.Declaration!)
            .WithTrackingName("Foam.Declarations");
        var invalid = records.GetInvalidContracts(inspections);
        var privateCompositions = inspections.SelectMany(
            static (result, _) => result.PrivateCompositions.ToImmutableArray());
        StepGenerator.Register(records, steps, privateCompositions, invalid, forEach);
        records.RegisterOutput("Foam.Steps", invalid, isUnsupportedVersion);
        AssumptionGenerator.Register(context, steps, isUnsupportedVersion);
        EndpointParameterGenerator.Register(context, isUnsupportedVersion);
    }
}
