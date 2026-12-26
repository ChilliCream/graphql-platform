using Foam.Analyzers.Analysis;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Carries a pending read into the per-record semantic stage. A completed read no longer holds its compilation.
/// </summary>
internal sealed class PlanNodeSemanticInput(Compilation compilation, RecordGenerationInfo record)
{
    private readonly object _gate = new();
    private Compilation? _compilation = compilation;
    private PlanNodeSemanticRead? _result;

    public RecordGenerationInfo Record { get; } = record;

    public Action<PlanNodeSemanticInput>? Remember { private get; init; }

    public (RecordGenerationInfo Left, PlanNodeSemanticsInfo Semantics) Read(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_result is { } completed)
            {
                return (Record, completed.Semantics);
            }

            var result = PlanNodeSemanticInspector.Read(_compilation!, Record, cancellationToken);
            _result = result;
            _compilation = null;
            if (result.IsReusable)
            {
                Remember?.Invoke(this);
            }
            return (Record, result.Semantics);
        }
    }
}
