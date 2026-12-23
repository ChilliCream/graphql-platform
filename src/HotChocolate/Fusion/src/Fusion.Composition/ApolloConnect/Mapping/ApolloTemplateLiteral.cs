namespace HotChocolate.Fusion.ApolloConnect.Mapping;

internal sealed record ApolloTemplateLiteral(int Start, int End, string Text)
    : ApolloTemplatePart(Start, End);
