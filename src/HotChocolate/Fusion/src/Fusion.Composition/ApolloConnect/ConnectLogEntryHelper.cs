using HotChocolate.Fusion.ApolloConnect.Mapping;
using HotChocolate.Fusion.Logging;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Properties.CompositionResources;

namespace HotChocolate.Fusion.ApolloConnect;

internal static class ConnectLogEntryHelper
{
    public static LogEntry VersionNotSupported(string version, MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(ConnectLink_VersionNotSupported, version, schema.Name)
            .SetCode(LogEntryCodes.ConnectVersionNotSupported)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry InvalidTypeKind(
        ITypeDefinition type,
        TypeKind expectedKind,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectLink_InvalidTypeKind,
            type.Coordinate,
            schema,
            type.Name,
            schema.Name,
            expectedKind,
            type.Kind);

    public static LogEntry UnknownArgument(
        string name,
        string directiveName,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                ConnectApplications_UnknownArgument,
                name,
                directiveName,
                location,
                schema.Name)
            .SetCode(LogEntryCodes.ConnectUnknownArgument)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry InvalidArgument(
        string name,
        string directiveName,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                ConnectApplications_InvalidArgument,
                name,
                directiveName,
                location,
                schema.Name)
            .SetCode(LogEntryCodes.ConnectInvalidArgument)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry InvalidHttpMethod(
        string directiveName,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                ConnectApplications_InvalidHttpMethod,
                directiveName,
                location,
                schema.Name)
            .SetCode(LogEntryCodes.ConnectInvalidHttpMethod)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry AuthoredBatchNotSupported(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectSchemaTranslator_AuthoredBatchNotSupported,
            coordinate,
            schema);

    public static LogEntry BatchKeyRequired(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectSchemaTranslator_BatchKeyRequired,
            coordinate,
            schema);

    public static LogEntry ConflictingRequestVariables(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectSchemaTranslator_ConflictingRequestVariables,
            coordinate,
            schema);

    public static LogEntry ContextImportNotSupported(MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectSchemaTranslator_ContextImportNotSupported,
            null,
            schema,
            schema.Name);

    public static LogEntry DuplicateId(
        string id,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidId,
            ConnectSchemaTranslator_DuplicateId,
            coordinate,
            schema,
            id,
            schema.Name);

    public static LogEntry InvalidBatchKey(
        string key,
        string typeName,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectSchemaTranslator_InvalidBatchKey,
            coordinate,
            schema,
            key,
            typeName);

    public static LogEntry InvalidBatchLocation(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectSchemaTranslator_InvalidBatchLocation,
            coordinate,
            schema);

    public static LogEntry InvalidId(
        string id,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidId,
            ConnectSchemaTranslator_InvalidId,
            coordinate,
            schema,
            id);

    public static LogEntry InvalidLocation(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectSchemaTranslator_InvalidLocation,
            coordinate,
            schema);

    public static LogEntry InvalidMapping(
        ApolloMappingSyntaxException error,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidMapping,
            ConnectSchemaTranslator_InvalidMappingAt,
            coordinate,
            schema,
            error.Message,
            error.Line,
            error.Column);

    public static LogEntry InvalidParentPath(
        string path,
        string typeName,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectSchemaTranslator_InvalidParentPath,
            coordinate,
            schema,
            path,
            typeName);

    public static LogEntry InvalidTypeLevelConnector(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectSchemaTranslator_InvalidTypeLevelConnector,
            coordinate,
            schema);

    public static LogEntry RequiresNotFederationRequires(
        string requiresName,
        SchemaCoordinate coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectSchemaTranslator_RequiresNotFederationRequires,
            coordinate,
            schema,
            coordinate,
            schema.Name,
            requiresName);

    public static LogEntry RouterContextCollision(
        string fieldName,
        string existingOwner,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectRouterContextCollision,
            ConnectLogEntryHelper_RouterContextCollision,
            null,
            schema,
            fieldName,
            schema.Name,
            existingOwner);

    public static LogEntry SelectionRequired(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => Create(
            LogEntryCodes.ConnectInvalidConnector,
            ConnectSchemaTranslator_SelectionRequired,
            coordinate,
            schema);

    private static LogEntry Create(
        string code,
        string messageFormat,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema,
        params object[] args)
        => LogEntryBuilder.New()
            .SetMessage(messageFormat, args)
            .SetCode(code)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .Build();
}
