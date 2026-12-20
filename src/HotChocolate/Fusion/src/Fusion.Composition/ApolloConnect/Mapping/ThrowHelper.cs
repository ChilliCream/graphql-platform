namespace HotChocolate.Fusion.ApolloConnect.Mapping;

internal static class ThrowHelper
{
    public static NotSupportedException MappingVersionNotSupported(ConnectVersion version)
        => new($"The mapping language of the connect version '{version}' is not supported.");

    public static ApolloMappingSyntaxException UnterminatedString(
        ApolloMappingReader reader,
        int position)
        => Create(reader, position, "The string is not terminated.");

    public static ApolloMappingSyntaxException UnexpectedCharacter(
        ApolloMappingReader reader,
        int position)
        => reader.IsEndAt(position)
            ? Create(reader, position, "Unexpected end of the mapping.")
            : Create(reader, position, $"Unexpected character '{reader.CharAt(position)}'.");

    public static ApolloMappingSyntaxException Expected(
        ApolloMappingReader reader,
        int position,
        string expected)
        => Create(reader, position, $"Expected {expected}.");

    public static ApolloMappingSyntaxException MixedOperators(
        ApolloMappingReader reader,
        int position)
        => Create(
            reader,
            position,
            "The operators '??' and '?!' cannot be mixed in one chain. Wrap one chain in '$( )'.");

    public static ApolloMappingSyntaxException LiteralWithSelection(
        ApolloMappingReader reader,
        int position,
        string literal)
        => Create(
            reader,
            position,
            $"{literal} cannot be followed by a selection set.");

    public static ApolloMappingSyntaxException MixedSeparators(
        ApolloMappingReader reader,
        int position)
        => Create(
            reader,
            position,
            "The items of a selection must either all be separated by commas or none of them.");

    public static ApolloMappingSyntaxException AnonymousSelectionNotAlone(
        ApolloMappingReader reader,
        int position)
        => Create(
            reader,
            position,
            "A path without an output name must be the only item of its selection.");

    public static ApolloMappingSyntaxException SpreadRequiresV04(
        ApolloMappingReader reader,
        int position)
        => Create(reader, position, "The spread '...' requires connect v0.4.");

    public static ApolloMappingSyntaxException SingleKeyPathNotSupported(
        ApolloMappingReader reader,
        int position)
        => Create(
            reader,
            position,
            "A single key must be written as '$.key' outside of a selection before connect v0.3.");

    public static ApolloMappingSyntaxException PathWithoutOutputName(
        ApolloMappingReader reader,
        int position)
        => Create(
            reader,
            position,
            "A path in a nested selection must start with an alias or end in a selection before connect v0.3.");

    public static ApolloMappingSyntaxException MaxDepthExceeded(
        ApolloMappingReader reader,
        int position,
        int maxDepth)
        => Create(
            reader,
            position,
            $"The mapping exceeds the maximum nesting depth of {maxDepth}.");

    public static ApolloMappingSyntaxException InvalidTemplateExpression(
        ApolloMappingReader reader,
        int position,
        string message)
        => Create(reader, position, message);

    public static ApolloMappingSyntaxException InvalidArgumentKey(ApolloKeyNode key)
        => new(
            $"The Apollo connector argument key '{key.Name}' is not a GraphQL name.",
            key.Location.Start,
            key.Location.Line,
            key.Location.Column);

    public static ApolloMappingSyntaxException UnresolvedBatchGet(ApolloMappingLocation location)
        => new(
            "An Apollo batch connector must use a literal property name or numeric index "
            + "in 'get()'.",
            location.Start,
            location.Line,
            location.Column);

    public static ApolloMappingSyntaxException BaseUrlDisallowedVariable(
        ApolloMappingReader reader,
        int position,
        string sourceName)
        => Create(
            reader,
            position,
            $"The 'baseURL' of source '{sourceName}' can only use $config and $env.");

    public static ApolloMappingSyntaxException UnknownMethod(ApolloMethodStepNode method)
        => new(
            $"The method '->{method.Name}' is not defined in the Apollo mapping language.",
            method.Location.Start,
            method.Location.Line,
            method.Location.Column);

    public static ApolloMappingSyntaxException ConstructNotSupported(
        ApolloMappingLocation location,
        string construct)
        => new(
            $"The Apollo mapping {construct} is not supported yet.",
            location.Start,
            location.Line,
            location.Column);

    public static ApolloMappingSyntaxException ConstructNotSupported(
        ApolloMappingLocation location,
        string construct,
        string text)
        => new(
            $"The Apollo mapping {construct} '{text}' is not supported yet.",
            location.Start,
            location.Line,
            location.Column);

    private static ApolloMappingSyntaxException Create(
        ApolloMappingReader reader,
        int position,
        string message)
    {
        var (line, column) = reader.GetLineAndColumn(position);
        return new ApolloMappingSyntaxException(message, position, line, column);
    }
}
