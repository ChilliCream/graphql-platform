namespace HotChocolate.Fusion.Language;

internal sealed class ContinueSyntaxVisitorAction : ISyntaxVisitorAction
{
    public SyntaxVisitorActionKind Kind => SyntaxVisitorActionKind.Continue;
}
