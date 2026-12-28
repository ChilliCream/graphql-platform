using System.Collections.Immutable;
using Foam.Analyzers.Analyzers;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

internal static class FoamAnalyzerSet
{
    public static ImmutableArray<DiagnosticAnalyzer> All { get; } =
    [
        new LeafOutcomeAnalyzer(),
        new StepUsageAnalyzer(),
        new FactoryBindingAnalyzer(),
        new ResourceAnalyzer(),
        new ResolverAnalyzer(),
        new RouteHandlerAnalyzer(),
        new MappedCopySuppressor(),
        new StepEndpointSuppressor()
    ];
}
