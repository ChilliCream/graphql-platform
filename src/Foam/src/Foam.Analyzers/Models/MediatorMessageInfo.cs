namespace Foam.Analyzers.Models;

/// <summary>
/// A step that is also an entry point in a host application's mediator.
/// </summary>
internal sealed record MediatorMessageInfo(bool IsQuery, ResponseKind Response, string DeclaredResponse) : SyntaxInfo
{
    public bool IsVisibleToAssembly { get; init; } = true;

    public bool HasResult => Response == ResponseKind.Result;
}
