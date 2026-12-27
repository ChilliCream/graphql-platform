using HotChocolate.Fusion.Events;
using HotChocolate.Fusion.Events.Contracts;
using HotChocolate.Fusion.Extensions;
using HotChocolate.Fusion.Info;
using HotChocolate.Types;
using static HotChocolate.Fusion.Logging.LogEntryHelper;

namespace HotChocolate.Fusion.PreMergeValidationRules;

/// <summary>
/// This rule ensures that a field marked as <c>@external</c> has a return type compatible with the
/// corresponding field defined in other source schemas. Fields with the same name must represent
/// the same data type to maintain schema consistency.
/// </summary>
/// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-External-Type-Mismatch">
/// Specification
/// </seealso>
internal sealed class ExternalTypeMismatchRule : IEventHandler<OutputFieldGroupEvent>
{
    public void Handle(OutputFieldGroupEvent @event, CompositionContext context)
    {
        var (_, fieldGroup, _) = @event;

        List<OutputFieldInfo> externalFields = [];

        // The first definition of each distinct type among the fields that are not external.
        List<OutputFieldInfo> definitions = [];

        foreach (var info in fieldGroup)
        {
            if (info.Field.IsExternal)
            {
                externalFields.Add(info);
            }
            else if (!definitions.Any(
                d => d.Field.Type.Equals(info.Field.Type, TypeComparison.Structural)))
            {
                definitions.Add(info);
            }
        }

        foreach (var (externalField, _, externalSchema) in externalFields)
        {
            foreach (var (field, _, schema) in definitions)
            {
                if (!externalField.Type.Equals(field.Type, TypeComparison.Structural))
                {
                    context.Log.Write(
                        ExternalTypeMismatch(externalField, externalSchema, schema.Name, field.Type));
                }
            }
        }
    }
}
