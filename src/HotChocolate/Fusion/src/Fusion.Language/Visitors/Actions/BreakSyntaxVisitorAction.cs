namespace HotChocolate.Fusion.Language;

internal sealed class BreakSyntaxVisitorAction : ISyntaxVisitorAction
{
    public SyntaxVisitorActionKind Kind => SyntaxVisitorActionKind.Break;
}
