using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The Apollo <c>SourceHTTP</c> input describes the base URL and the shared request parts of an
/// HTTP source.
/// </summary>
internal sealed class ApolloSourceHttpMutableInputObjectTypeDefinition
    : MutableInputObjectTypeDefinition
{
    public ApolloSourceHttpMutableInputObjectTypeDefinition(
        string name,
        IInputType stringType,
        IInputType headerMappingType,
        IInputType selectionType)
        : base(name)
    {
        Fields.Add(
            new MutableInputFieldDefinition(FieldNames.BaseUrl, new NonNullType(stringType)));
        Fields.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Headers,
                new ListType(new NonNullType(headerMappingType))));
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Path, selectionType));
        Fields.Add(
            new MutableInputFieldDefinition(WellKnownArgumentNames.QueryParams, selectionType));
    }

    private static class FieldNames
    {
        public const string BaseUrl = "baseURL";
    }
}
