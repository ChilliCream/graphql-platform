using HotChocolate.Types;
using HotChocolate.Types.Pagination;
using static HotChocolate.Types.Properties.CursorResources;

// ReSharper disable once CheckNamespace
namespace HotChocolate.Utilities;

internal static class ThrowHelper
{
    private const int _maxReportedCursorLength = IndexCursor.MaxLength * 2;

    public static GraphQLException PagingHandler_MinPageSize(
        int requestedItems,
        IObjectField field,
        Path path)
        => new GraphQLException(
            ErrorBuilder.New()
                .SetMessage(ThrowHelper_PagingHandler_MinPageSize)
                .SetCode(ErrorCodes.Paging.MinPaginationItems)
                .SetPath(path)
                .SetFieldCoordinate(field.Coordinate)
                .SetExtension(nameof(requestedItems), requestedItems)
                .Build());

    public static GraphQLException PagingHandler_MaxPageSize(
        int requestedItems,
        int maxAllowedItems,
        IObjectField field,
        Path path)
        => new GraphQLException(
            ErrorBuilder.New()
                .SetMessage(ThrowHelper_PagingHandler_MaxPageSize)
                .SetCode(ErrorCodes.Paging.MaxPaginationItems)
                .SetPath(path)
                .SetFieldCoordinate(field.Coordinate)
                .SetExtension(nameof(requestedItems), requestedItems)
                .SetExtension(nameof(maxAllowedItems), maxAllowedItems)
                .Build());

    public static GraphQLException PagingHandler_NoBoundariesSet(
        IObjectField field,
        Path path)
        => new GraphQLException(
            ErrorBuilder.New()
                .SetMessage(
                    ThrowHelper_PagingHandler_NoBoundariesSet,
                    field.Type.TypeName())
                .SetCode(ErrorCodes.Paging.NoPagingBoundaries)
                .SetPath(path)
                .SetFieldCoordinate(field.Coordinate)
                .Build());

    public static SchemaException PagingObjectFieldDescriptorExtensions_InvalidType()
        => new SchemaException(
            SchemaErrorBuilder.New()
                .SetMessage(PagingObjectFieldDescriptorExtensions_SchemaTypeNotValid)
                .SetCode(ErrorCodes.Paging.SchemaTypeInvalid)
                .Build());

    public static GraphQLException InvalidIndexCursor(string argument, string cursor)
        => new GraphQLException(
            ErrorBuilder.New()
                .SetMessage(
                    ThrowHelper_InvalidIndexCursor_Message,
                    argument)
                .SetExtension("argument", argument)
                .SetExtension("cursor", ShortenCursor(cursor))
                .SetCode(ErrorCodes.Paging.InvalidCursor)
                .Build());

    private static string ShortenCursor(string cursor)
    {
        if (cursor.Length <= _maxReportedCursorLength)
        {
            return cursor;
        }

        var length = char.IsHighSurrogate(cursor[_maxReportedCursorLength - 1])
            ? _maxReportedCursorLength - 1
            : _maxReportedCursorLength;

        return $"{cursor.Substring(0, length)}...";
    }
}
