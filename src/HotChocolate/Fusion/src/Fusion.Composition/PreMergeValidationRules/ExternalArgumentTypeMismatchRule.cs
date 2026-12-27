using HotChocolate.Fusion.Events;
using HotChocolate.Fusion.Events.Contracts;
using HotChocolate.Fusion.Extensions;
using HotChocolate.Fusion.Info;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Logging.LogEntryHelper;

namespace HotChocolate.Fusion.PreMergeValidationRules;

/// <summary>
/// This rule ensures that arguments on fields marked as <c>@external</c> have types compatible with
/// the corresponding arguments on the fields defined in other source schemas. The arguments must
/// have the exact same type signature, including nullability and list nesting.
/// </summary>
/// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-External-Argument-Type-Mismatch">
/// Specification
/// </seealso>
internal sealed class ExternalArgumentTypeMismatchRule : IEventHandler<OutputFieldGroupEvent>
{
    public void Handle(OutputFieldGroupEvent @event, CompositionContext context)
    {
        var (_, fieldGroup, _) = @event;

        List<OutputFieldInfo> externalFields = [];

        // The first definition of each distinct argument type among the fields that are not
        // external, in the order of the source schemas and of the argument declarations.
        List<FieldArgumentInfo> definitions = [];

        foreach (var info in fieldGroup)
        {
            if (info.Field.IsExternal)
            {
                externalFields.Add(info);
                continue;
            }

            foreach (var argument in info.Field.Arguments)
            {
                if (!definitions.Any(d => IsSameArgumentType(d.Argument, argument)))
                {
                    definitions.Add(
                        new FieldArgumentInfo(argument, info.Field, info.Type, info.Schema));
                }
            }
        }

        foreach (var (definition, _, _, definitionSchema) in definitions)
        {
            foreach (var (externalField, _, externalSchema) in externalFields)
            {
                if (!externalField.Arguments.TryGetField(definition.Name, out var externalArgument))
                {
                    continue;
                }

                if (!externalArgument.Type.Equals(definition.Type, TypeComparison.Structural))
                {
                    context.Log.Write(
                        ExternalArgumentTypeMismatch(
                            externalArgument,
                            externalField.Coordinate,
                            externalSchema,
                            definitionSchema.Name,
                            definition.Type));
                }
            }
        }
    }

    private static bool IsSameArgumentType(
        MutableInputFieldDefinition argument,
        MutableInputFieldDefinition other)
    {
        return argument.Name == other.Name
            && argument.Type.Equals(other.Type, TypeComparison.Structural);
    }
}
