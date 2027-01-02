using System.Text;
using Foam.Analyzers.FileBuilders;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Prepares and prints each source batch without changing its incremental boundary.
/// </summary>
internal sealed class StepSourceGenerator : ISyntaxGenerator<SourceBatch>
{
    public void Generate(SourceProductionContext context, SourceBatch batch)
    {
        var model = SourceFileInfo.Create(batch.Items, context.CancellationToken);
        using IFileBuilder builder = new StepFileBuilder(model);
        var text = builder.Build(context.CancellationToken);
        context.AddSource(batch.Hint, SourceText.From(text, Encoding.UTF8));
    }
}
