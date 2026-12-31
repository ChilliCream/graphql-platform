using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using HotChocolate.Fusion.Configuration;
using HotChocolate.Fusion.Configuration.Parsers;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Completion;

namespace HotChocolate.Fusion.Execution;

internal sealed partial class FusionRequestExecutorManager
{
    /// <summary>
    /// Runs after a schema is completed so that a Nitro build can attach its own schema features.
    /// </summary>
    static partial void OnSchemaCompleted(FusionSchemaDefinition schema, JsonElement settings);

    private sealed class SchemaConfigurationInterceptor(
        IServiceProvider applicationServices,
        FusionGatewaySetup setup,
        JsonElement settings)
        : CompositeTypeInterceptor
    {
        private readonly ImmutableArray<ISourceSchemaClientConfigurationParser> _builtInParsers =
            [new DefaultGraphQLClientConfigurationParser()];

        public override void OnAfterCompleteSchema(
            ICompositeSchemaBuilderContext context,
            FusionSchemaDefinition schema)
        {
            var clientConfigurations = CreateClientConfigurations(
                (CompositeSchemaBuilderContext)context,
                schema,
                setup,
                settings);
            schema.Features.Set(clientConfigurations);
            OnSchemaCompleted(schema, settings);
        }

        private SourceSchemaClientConfigurations CreateClientConfigurations(
            CompositeSchemaBuilderContext context,
            FusionSchemaDefinition schema,
            FusionGatewaySetup setup,
            JsonElement settings)
        {
            var configurations = new List<ISourceSchemaClientConfiguration>();
            List<string>? unclaimedSourceSchemas = null;

            if (settings.TryGetProperty("sourceSchemas", out var sourceSchemas))
            {
                foreach (var sourceSchema in sourceSchemas.EnumerateObject())
                {
                    if (TryClaimSourceSchema(schema, sourceSchema, setup, out var sourceConfigurations))
                    {
                        configurations.AddRange(sourceConfigurations);
                    }
                    else
                    {
                        (unclaimedSourceSchemas ??= []).Add(sourceSchema.Name);
                    }
                }
            }

            foreach (var configure in setup.ClientConfigurationModifiers)
            {
                configurations.Add(configure.Invoke(applicationServices));
            }

            if (unclaimedSourceSchemas is not null)
            {
                var configuredNames = new HashSet<string>(StringComparer.Ordinal);
                foreach (var configuration in configurations)
                {
                    configuredNames.Add(configuration.Name);
                }

                foreach (var name in unclaimedSourceSchemas)
                {
                    if (!configuredNames.Contains(name))
                    {
                        throw new InvalidOperationException(
                            $"The source schema configuration of '{name}' could not be parsed "
                            + "and no client configuration was registered for it in code.");
                    }
                }
            }

            // Register configurations that need post-Seal projection. The
            // per-type completions (Lookup.FieldType, FieldRequirements.Requirements)
            // were registered earlier during type completion; appending here
            // ensures connector-level projection runs after them.
            foreach (var configuration in configurations)
            {
                if (configuration is INeedsCompletion needsCompletion)
                {
                    context.RegisterForCompletion(needsCompletion);
                }
            }

            return new SourceSchemaClientConfigurations(configurations);
        }

        private bool TryClaimSourceSchema(
            FusionSchemaDefinition schema,
            JsonProperty sourceSchema,
            FusionGatewaySetup setup,
            [NotNullWhen(true)] out ISourceSchemaClientConfiguration[]? configurations)
        {
            foreach (var parser in setup.SourceSchemaClientConfigurationParsers)
            {
                if (parser.TryParse(schema, sourceSchema, out configurations))
                {
                    return true;
                }
            }

            foreach (var parser in _builtInParsers)
            {
                if (parser.TryParse(schema, sourceSchema, out configurations))
                {
                    return true;
                }
            }

            configurations = null;
            return false;
        }
    }
}
