using HotChocolate.Fusion.Logging;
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
}
