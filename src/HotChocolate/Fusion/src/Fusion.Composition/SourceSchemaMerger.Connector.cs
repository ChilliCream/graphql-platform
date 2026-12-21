using System.Collections.Immutable;
using HotChocolate.Fusion.Connectors;
using HotChocolate.Fusion.Info;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using ArgumentNames = HotChocolate.Fusion.WellKnownArgumentNames;
using DirectiveNames = HotChocolate.Fusion.WellKnownDirectiveNames;
using EnumValueNode = HotChocolate.Language.EnumValueNode;
using IntValueNode = HotChocolate.Language.IntValueNode;
using ListValueNode = HotChocolate.Language.ListValueNode;

namespace HotChocolate.Fusion;

internal sealed partial class SourceSchemaMerger
{
    private const string DefaultHttpMethod = "GET";

    // The arguments of @http that are copied unchanged, in the order of @fusion__http.
    private static readonly string[] s_httpArguments =
    [
        ArgumentNames.Route,
        ArgumentNames.Headers,
        ArgumentNames.Body,
        ArgumentNames.QueryParams,
        ArgumentNames.PathSegments,
        ArgumentNames.Selection,
        ArgumentNames.IsSuccess,
        ArgumentNames.Errors
    ];

    // The arguments of @httpSource that are copied unchanged, in the order of @fusion__http_source.
    private static readonly string[] s_httpSourceArguments =
    [
        ArgumentNames.Name,
        ArgumentNames.BaseUrl,
        ArgumentNames.Headers,
        ArgumentNames.PathSegments,
        ArgumentNames.QueryParams,
        ArgumentNames.IsSuccess,
        ArgumentNames.Errors
    ];

    /// <summary>
    /// Writes the <c>@http</c> or <c>@map</c> directive that a generated connector source schema
    /// declares on its connected field as <c>@fusion__http</c> or <c>@fusion__map</c>.
    /// </summary>
    private void AddFusionConnectorDirectives(
        MutableOutputFieldDefinition field,
        ImmutableArray<OutputFieldInfo> fieldGroup)
    {
        foreach (var (sourceField, _, sourceSchema) in fieldGroup)
        {
            if (sourceSchema.Features.Get<ConnectorOriginMetadata>() is null)
            {
                continue;
            }

            var schemaArgument =
                new ArgumentAssignment(
                    ArgumentNames.Schema,
                    new EnumValueNode(_schemaConstantNames[sourceSchema.Name]));
            var requirements = CreateConnectorRequirements(sourceSchema);

            foreach (var directive in sourceField.Directives)
            {
                switch (directive.Name)
                {
                    case DirectiveNames.Http:
                        field.Directives.Add(
                            CreateFusionHttpDirective(sourceSchema, schemaArgument, directive, requirements));
                        break;

                    case DirectiveNames.Map:
                        field.Directives.Add(
                            CreateFusionMapDirective(schemaArgument, directive, requirements));
                        break;
                }
            }
        }
    }

    /// <summary>
    /// Writes the <c>@http</c> directives of an internal lookup field of a generated connector
    /// source schema as <c>@fusion__http</c> on the merged type that the lookup resolves.
    /// </summary>
    private void AddFusionConnectorLookupDirectives(
        IMutableTypeDefinition mergedType,
        MutableOutputFieldDefinition lookupField,
        MutableSchemaDefinition sourceSchema)
    {
        if (sourceSchema.Features.Get<ConnectorOriginMetadata>() is null)
        {
            return;
        }

        var schemaArgument =
            new ArgumentAssignment(
                ArgumentNames.Schema,
                new EnumValueNode(_schemaConstantNames[sourceSchema.Name]));
        var requirements = CreateConnectorRequirements(sourceSchema);

        foreach (var directive in lookupField.Directives)
        {
            if (directive.Name == DirectiveNames.Http)
            {
                mergedType.Directives.Add(
                    CreateFusionHttpDirective(sourceSchema, schemaArgument, directive, requirements));
            }
        }
    }

    private Directive CreateFusionHttpDirective(
        MutableSchemaDefinition sourceSchema,
        ArgumentAssignment schemaArgument,
        Directive httpDirective,
        ListValueNode? requirements)
    {
        List<ArgumentAssignment> arguments = [schemaArgument];

        if (httpDirective.Arguments.TryGetValue(ArgumentNames.Source, out var source))
        {
            arguments.Add(new ArgumentAssignment(ArgumentNames.Source, source));
        }

        var method =
            httpDirective.Arguments.TryGetValue(ArgumentNames.Method, out var methodValue)
            && methodValue is EnumValueNode methodNode
                ? methodNode.Value
                : DefaultHttpMethod;

        arguments.Add(new ArgumentAssignment(ArgumentNames.Method, method));

        foreach (var name in s_httpArguments)
        {
            if (httpDirective.Arguments.TryGetValue(name, out var value))
            {
                arguments.Add(new ArgumentAssignment(name, value));
            }
        }

        if (requirements is not null)
        {
            arguments.Add(new ArgumentAssignment(ArgumentNames.Requirements, requirements));
        }

        if (sourceSchema.Features.Get<ConnectorBatchMetadata>() is { } batch)
        {
            arguments.Add(new ArgumentAssignment(ArgumentNames.BatchArgument, batch.ArgumentName));

            if (batch.MaxSize is { } maxSize)
            {
                arguments.Add(
                    new ArgumentAssignment(ArgumentNames.BatchMaxSize, new IntValueNode(maxSize)));
            }

            arguments.Add(new ArgumentAssignment(ArgumentNames.BatchKey, batch.KeyFieldSelection));
        }

        return new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionHttp], arguments);
    }

    private Directive CreateFusionMapDirective(
        ArgumentAssignment schemaArgument,
        Directive mapDirective,
        ListValueNode? requirements)
    {
        List<ArgumentAssignment> arguments = [schemaArgument];

        if (mapDirective.Arguments.TryGetValue(ArgumentNames.Selection, out var selection))
        {
            arguments.Add(new ArgumentAssignment(ArgumentNames.Selection, selection));
        }

        if (requirements is not null)
        {
            arguments.Add(new ArgumentAssignment(ArgumentNames.Requirements, requirements));
        }

        return new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionMap], arguments);
    }

    private static ListValueNode? CreateConnectorRequirements(MutableSchemaDefinition sourceSchema)
    {
        if (sourceSchema.Features.Get<ConnectorRequirementMetadata>() is not { Requirements.Length: > 0 } metadata)
        {
            return null;
        }

        return new ListValueNode(
            metadata.Requirements.Select(
                r => new ObjectValueNode(
                    new ObjectFieldNode(ArgumentNames.Argument, r.ArgumentName),
                    new ObjectFieldNode(ArgumentNames.Map, r.Map))).ToArray());
    }

    /// <summary>
    /// Writes one <c>@fusion__http_source</c> to the merged schema for each <c>@httpSource</c> of
    /// each authored connector schema.
    /// </summary>
    private void AddFusionHttpSourceDirectives(MutableSchemaDefinition mergedSchema)
    {
        var authoredSchemaNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var schema in _schemas)
        {
            // Every generated schema of an authored schema carries the same @httpSource directives.
            if (schema.Features.Get<ConnectorOriginMetadata>() is not { } origin
                || !authoredSchemaNames.Add(origin.SchemaName))
            {
                continue;
            }

            foreach (var directive in schema.Directives)
            {
                if (directive.Name != DirectiveNames.HttpSource)
                {
                    continue;
                }

                List<ArgumentAssignment> arguments = [new(ArgumentNames.Schema, origin.SchemaName)];

                foreach (var name in s_httpSourceArguments)
                {
                    if (directive.Arguments.TryGetValue(name, out var value))
                    {
                        arguments.Add(new ArgumentAssignment(name, value));
                    }
                }

                mergedSchema.Directives.Add(
                    new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionHttpSource], arguments));
            }
        }
    }
}
