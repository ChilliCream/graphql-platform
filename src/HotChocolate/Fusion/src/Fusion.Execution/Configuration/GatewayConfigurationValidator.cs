#if !NITRO
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;
using StringValueNode = HotChocolate.Language.StringValueNode;
using ThrowHelper = HotChocolate.Fusion.Execution.ThrowHelper;

namespace HotChocolate.Fusion.Configuration;

internal static class GatewayConfigurationValidator
{
    public static void EnsureExecutable(FusionSchemaDefinition schema, DocumentNode schemaDocument)
    {
        var sourceSchemas = schemaDocument.Definitions
            .OfType<EnumTypeDefinitionNode>()
            .First(type => type.Name.Value == FusionBuiltIns.Schema);

        foreach (var sourceSchema in sourceSchemas.Values)
        {
            var metadata = sourceSchema.Directives.FirstOrDefault(d => d.Name.Value == FusionBuiltIns.SchemaMetadata);

            if (metadata is not null
                && GetMetadataString(metadata, "kind") is ConnectorKindNames.Http or ConnectorKindNames.Map)
            {
                throw ThrowHelper.ConnectorRequiresNitroRouter(GetMetadataString(metadata, "origin") ?? "unknown");
            }
        }

        foreach (var type in schema.Types.AsEnumerable(allowInaccessibleFields: true)
            .OfType<FusionComplexTypeDefinition>())
        {
            foreach (var field in type.Fields.AsEnumerable(allowInaccessibleFields: true))
            {
                foreach (var source in field.Sources)
                {
                    if (source.Requirements is { } requirements
                        && requirements.Fields.Any(UsesRouterMapping))
                    {
                        throw ThrowHelper.RequirementRequiresNitroRouter(
                            type.Name, field.Name, requirements.SchemaName);
                    }
                }
            }
        }
    }

    private static string? GetMetadataString(DirectiveNode metadata, string argumentName)
        => (metadata.Arguments.FirstOrDefault(a => a.Name.Value == argumentName)?.Value as StringValueNode)?.Value;

    private static bool UsesRouterMapping(IFieldSelectionMapSyntaxNode? node)
    {
        if (node is null)
        {
            return false;
        }

        return node.Kind is FieldSelectionMapSyntaxKind.FunctionCall
                or FieldSelectionMapSyntaxKind.Lambda
                or FieldSelectionMapSyntaxKind.CoalesceValueSelection
                or FieldSelectionMapSyntaxKind.LiteralValueSelection
            || node is PathNode { ContextName.Value: "context" }
            || node.GetNodes().Any(UsesRouterMapping);
    }
}
#endif
