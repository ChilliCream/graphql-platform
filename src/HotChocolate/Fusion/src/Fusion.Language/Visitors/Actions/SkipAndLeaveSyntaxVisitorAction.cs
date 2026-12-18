namespace HotChocolate.Fusion.Language;

internal sealed class SkipAndLeaveSyntaxVisitorAction : ISyntaxVisitorAction
{
    public SyntaxVisitorActionKind Kind => SyntaxVisitorActionKind.SkipAndLeave;
}
