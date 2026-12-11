using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// The applications of the <c>@source</c> and <c>@connect</c> directives of a schema.
/// </summary>
internal sealed class ConnectApplications
{
    private ConnectApplications(
        IReadOnlyList<SourceApplication> sources,
        IReadOnlyList<ConnectApplication> connectors)
    {
        Sources = sources;
        Connectors = connectors;
    }

    /// <summary>
    /// Gets the applications of the <c>@source</c> directive.
    /// </summary>
    public IReadOnlyList<SourceApplication> Sources { get; }

    /// <summary>
    /// Gets the applications of the <c>@connect</c> directive on the fields and types of the
    /// schema.
    /// </summary>
    public IReadOnlyList<ConnectApplication> Connectors { get; }

    /// <summary>
    /// Reads the applications of the connect directives and removes the definitions of the
    /// connect directives, input types and scalars from the schema without validating them.
    /// An application with an unknown or invalid argument is reported to the log and omitted.
    /// </summary>
    /// <param name="schema">
    /// The schema to read the applications from.
    /// </param>
    /// <param name="link">
    /// The connect link of the schema.
    /// </param>
    /// <param name="log">
    /// The composition log that receives the errors.
    /// </param>
    public static ConnectApplications Read(
        MutableSchemaDefinition schema,
        ConnectLink link,
        ICompositionLog log)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(log);

        var sources = new List<SourceApplication>();
        var connectors = new List<ConnectApplication>();

        foreach (var directive in schema.Directives)
        {
            if (link.IsSourceName(directive.Name))
            {
                var reader = new ConnectApplicationReader(schema, log, directive, null);

                if (reader.ReadSource() is { } source)
                {
                    sources.Add(source);
                }
            }
        }

        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            ReadConnectors(type.Directives, type.Coordinate, schema, link, log, connectors);

            foreach (var field in type.Fields)
            {
                ReadConnectors(field.Directives, field.Coordinate, schema, link, log, connectors);
            }
        }

        link.RemoveDefinitions(schema);

        return new ConnectApplications(sources, connectors);
    }

    private static void ReadConnectors(
        DirectiveCollection directives,
        SchemaCoordinate coordinate,
        MutableSchemaDefinition schema,
        ConnectLink link,
        ICompositionLog log,
        List<ConnectApplication> connectors)
    {
        foreach (var directive in directives)
        {
            if (!link.IsConnectName(directive.Name))
            {
                continue;
            }

            var reader = new ConnectApplicationReader(schema, log, directive, coordinate);

            if (reader.ReadConnect() is { } connector)
            {
                connectors.Add(connector);
            }
        }
    }
}
