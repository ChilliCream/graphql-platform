using HotChocolate.Execution.Relay;
using HotChocolate.Types;
using HotChocolate.Types.Relay;

namespace HotChocolate.Data.Filters;

internal sealed class FilterGlobalIdInputValueFormatter(
    INodeIdSerializerAccessor serializerAccessor,
    Type namedType,
    IDictionary<string, Type>? nodeIdTypes = null)
    : IInputValueFormatter
    , INodeIdRuntimeTypeLookup
{
    private INodeIdSerializer? _serializer;

    public object? Format(object? originalValue)
    {
        if (originalValue is null)
        {
            return null;
        }

        if (originalValue is NodeId id)
        {
            return id.InternalId;
        }

        _serializer ??= serializerAccessor.Serializer;

        if (originalValue is string s)
        {
            return ParseInternalId(_serializer, s);
        }

        if (originalValue is IEnumerable<NodeId?> nullableIdEnumerable)
        {
            List<object?> list = [];
            foreach (var idv in nullableIdEnumerable)
            {
                if (!idv.HasValue)
                {
                    list.Add(null);
                }
                else
                {
                    list.Add(idv.Value.InternalId);
                }
            }

            return list;
        }

        if (originalValue is IEnumerable<NodeId> idEnumerable)
        {
            List<object?> list = [];

            foreach (var idv in idEnumerable)
            {
                list.Add(idv.InternalId);
            }

            return list;
        }

        if (originalValue is IEnumerable<string?> stringEnumerable)
        {
            List<object?> list = [];

            foreach (var sv in stringEnumerable)
            {
                if (sv is null)
                {
                    list.Add(null);
                    continue;
                }

                list.Add(ParseInternalId(_serializer, sv));
            }

            return list;
        }

        throw ThrowHelper.GlobalIdInputValueFormatter_SpecifiedValueIsNotAValidId();
    }

    Type? INodeIdRuntimeTypeLookup.GetNodeIdRuntimeType(string typeName)
    {
        if (namedType != typeof(string))
        {
            return namedType;
        }

        if (nodeIdTypes is not null
            && nodeIdTypes.TryGetValue(typeName, out var runtimeType))
        {
            return runtimeType;
        }

        return null;
    }

    private object ParseInternalId(INodeIdSerializer serializer, string formattedId)
    {
        try
        {
            return serializer.Parse(formattedId, this).InternalId;
        }
        catch (Exception ex) when (ex is not GraphQLException)
        {
            throw new NodeIdInvalidFormatException(formattedId);
        }
    }
}
