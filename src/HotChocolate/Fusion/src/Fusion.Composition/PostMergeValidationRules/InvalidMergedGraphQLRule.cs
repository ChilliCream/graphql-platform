using HotChocolate.Fusion.Events;
using HotChocolate.Fusion.Events.Contracts;
using HotChocolate.Fusion.Extensions;
using HotChocolate.Logging;
using HotChocolate.Rules;
using HotChocolate.Types;
using static HotChocolate.Fusion.Logging.LogEntryHelper;

namespace HotChocolate.Fusion.PostMergeValidationRules;

/// <summary>
/// The merged schema must satisfy the GraphQL type system rules for Input Object cycles, default
/// values, and the deprecation of required arguments and Input Object fields. Inaccessible members
/// are treated as absent from the merged schema.
/// </summary>
/// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL">
/// Specification
/// </seealso>
internal sealed class InvalidMergedGraphQLRule : IEventHandler<SchemaEvent>
{
    private static readonly SchemaValidator s_schemaValidator =
        new(
        [
            new NoInputObjectDefaultValueCycleRule(IsAccessible),
            new NoInputObjectUnbreakableCycleRule(IsAccessible),
            new ValidDefaultValueRule(IsAccessible),
            new ValidDeprecationRule(IsAccessible)
        ]);

    public void Handle(SchemaEvent @event, CompositionContext context)
    {
        var schema = @event.Schema;
        var validationLog = new ValidationLog();

        s_schemaValidator.Validate(schema, validationLog);

        foreach (var entry in validationLog)
        {
            context.Log.Write(InvalidMergedGraphQL(entry, schema));
        }
    }

    private static bool IsAccessible(IInputValueDefinition inputValue)
        => !inputValue.HasFusionInaccessibleDirective()
            && inputValue.DeclaringMember switch
            {
                IOutputFieldDefinition field
                    => !field.HasFusionInaccessibleDirective()
                        && !field.DeclaringType.HasFusionInaccessibleDirective(),
                IDirectivesProvider declaringMember
                    => !declaringMember.HasFusionInaccessibleDirective(),
                _ => true
            };
}
