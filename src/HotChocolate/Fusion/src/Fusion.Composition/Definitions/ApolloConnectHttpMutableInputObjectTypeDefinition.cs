using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The Apollo <c>ConnectHTTP</c> input describes the HTTP request of a connector, with one field
/// per HTTP method that carries the URL template.
/// </summary>
internal sealed class ApolloConnectHttpMutableInputObjectTypeDefinition
    : MutableInputObjectTypeDefinition
{
    public ApolloConnectHttpMutableInputObjectTypeDefinition(
        string name,
        IInputType urlTemplateType,
        IInputType selectionType,
        IInputType headerMappingType)
        : base(name)
    {
        Fields.Add(new MutableInputFieldDefinition(FieldNames.Get, urlTemplateType));
        Fields.Add(new MutableInputFieldDefinition(FieldNames.Post, urlTemplateType));
        Fields.Add(new MutableInputFieldDefinition(FieldNames.Put, urlTemplateType));
        Fields.Add(new MutableInputFieldDefinition(FieldNames.Patch, urlTemplateType));
        Fields.Add(new MutableInputFieldDefinition(FieldNames.Delete, urlTemplateType));
        Fields.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Body, selectionType));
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
        public const string Get = "GET";
        public const string Post = "POST";
        public const string Put = "PUT";
        public const string Patch = "PATCH";
        public const string Delete = "DELETE";
    }
}
