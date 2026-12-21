using static HotChocolate.Fusion.Properties.CompositionResources;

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
        => Create(
            key.Location,
            string.Format(ThrowHelper_InvalidArgumentKey, key.Name));

    public static ApolloMappingSyntaxException UnresolvedBatchGet(ApolloMappingLocation location)
        => Create(location, ThrowHelper_UnresolvedBatchGet);

    public static ApolloMappingSyntaxException BaseUrlDisallowedVariable(
        ApolloMappingReader reader,
        int position,
        string sourceName)
        => Create(
            reader,
            position,
            string.Format(ThrowHelper_BaseUrlDisallowedVariable, sourceName));

    public static ApolloMappingSyntaxException UnknownMethod(ApolloMethodStepNode method)
        => Create(
            method.Location,
            string.Format(ThrowHelper_UnknownMethod, method.Name));

    public static ApolloMappingSyntaxException ExpressionNotSupported(
        ApolloMappingLocation location,
        string text)
        => Create(location, string.Format(ThrowHelper_ExpressionNotSupported, text));

    public static ApolloMappingSyntaxException ObjectMemberNotSupported(
        ApolloMappingLocation location,
        string text)
        => Create(location, string.Format(ThrowHelper_ObjectMemberNotSupported, text));

    public static ApolloMappingSyntaxException PathHeadNotSupported(
        ApolloMappingLocation location,
        string text)
        => Create(location, string.Format(ThrowHelper_PathHeadNotSupported, text));

    public static ApolloMappingSyntaxException QuotedOutputKeyNotSupported(
        ApolloMappingLocation location)
        => Create(location, ThrowHelper_QuotedOutputKeyNotSupported);

    public static ApolloMappingSyntaxException AsBindingNotSupported(
        ApolloMappingLocation location)
        => Create(location, ThrowHelper_AsBindingNotSupported);

    private static ApolloMappingSyntaxException Create(
        ApolloMappingLocation location,
        string message)
        => new(message, location.Start, location.Line, location.Column);

    private static ApolloMappingSyntaxException Create(
        ApolloMappingReader reader,
        int position,
        string message)
    {
        var (line, column) = reader.GetLineAndColumn(position);
        return new ApolloMappingSyntaxException(message, position, line, column);
    }
}
