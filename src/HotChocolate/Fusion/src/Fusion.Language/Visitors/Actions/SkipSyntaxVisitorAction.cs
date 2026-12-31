namespace HotChocolate.Fusion.Language;

internal sealed class SkipSyntaxVisitorAction : ISyntaxVisitorAction
{
    public SyntaxVisitorActionKind Kind => SyntaxVisitorActionKind.Skip;
}
