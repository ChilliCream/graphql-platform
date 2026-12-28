using HotChocolate.Types.MongoDb;
using MongoDB.Bson;
using BsonType = HotChocolate.Types.MongoDb.BsonType;

namespace HotChocolate;

/// <summary>
/// Common extension of <see cref="ISchemaBuilder"/> for MongoDb types
/// </summary>
public static class MongoDbTypesSchemaBuilderExtensions
{
    /// <summary>
    /// Registers <see cref="ObjectIdType"/> on the schema
    /// </summary>
    /// <param name="builder">The schema builder</param>
    /// <returns>The schema builder</returns>
    public static ISchemaBuilder AddObjectIdType(this ISchemaBuilder builder)
    {
        builder.AddType<ObjectIdType>();
        return builder;
    }

    /// <summary>
    /// Registers <see cref="BsonType"/> and binds the BSON subtypes to the scalar
    /// </summary>
    /// <param name="builder">The schema builder</param>
    /// <returns>The schema builder</returns>
    public static ISchemaBuilder AddBsonType(this ISchemaBuilder builder)
    {
        builder.AddType<BsonType>();
        builder.BindRuntimeType<BsonValue, BsonType>();
        builder.BindRuntimeType<BsonDocument, BsonType>();
        builder.BindRuntimeType<BsonBoolean, BsonType>();
        builder.BindRuntimeType<BsonDouble, BsonType>();
        builder.BindRuntimeType<BsonDecimal128, BsonType>();
        builder.BindRuntimeType<BsonDateTime, BsonType>();
        builder.BindRuntimeType<BsonTimestamp, BsonType>();
        builder.BindRuntimeType<BsonObjectId, BsonType>();
        builder.BindRuntimeType<BsonBinaryData, BsonType>();
        builder.BindRuntimeType<BsonInt32, BsonType>();
        builder.BindRuntimeType<BsonInt64, BsonType>();
        builder.BindRuntimeType<BsonNull, BsonType>();
        builder.BindRuntimeType<BsonBoolean, BsonType>();
        builder.BindRuntimeType<BsonString, BsonType>();
        return builder;
    }
}
