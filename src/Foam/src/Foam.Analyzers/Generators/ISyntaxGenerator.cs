using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Emits a prepared model from an existing incremental output registration.
/// </summary>
internal interface ISyntaxGenerator<TModel>
{
    void Generate(SourceProductionContext context, TModel model);
}
