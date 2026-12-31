using HotChocolate.Language;

namespace HotChocolate.Validation;

internal static class ErrorBuilderExtensions
{
    public static ErrorBuilder SpecifiedBy(
        this ErrorBuilder errorBuilder,
        string section,
        bool isDraft = false)
        => errorBuilder.SetExtension(
            "specifiedBy",
            $"https://spec.graphql.org/{(isDraft ? "draft" : "September2025")}/#{section}");

    public static ErrorBuilder SetRfc(
        this ErrorBuilder errorBuilder,
        int pullRequest)
        => errorBuilder.SetExtension(
            "rfc",
            "https://github.com/graphql/graphql-spec/pull/" + pullRequest);

    public static ErrorBuilder SetFragmentName(
        this ErrorBuilder errorBuilder,
        ISyntaxNode node)
    {
        switch (node.Kind)
        {
            case SyntaxKind.FragmentDefinition:
                errorBuilder.SetExtension("fragment", ((FragmentDefinitionNode)node).Name.Value);
                break;

            case SyntaxKind.FragmentSpread:
                errorBuilder.SetExtension("fragment", ((FragmentSpreadNode)node).Name.Value);
                break;
        }
        return errorBuilder;
    }
}
