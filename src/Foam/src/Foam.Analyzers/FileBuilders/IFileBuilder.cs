namespace Foam.Analyzers.FileBuilders;

/// <summary>
/// Prints a finished source model as a C# file.
/// </summary>
internal interface IFileBuilder : IDisposable
{
    string Build(CancellationToken cancellationToken);
}
