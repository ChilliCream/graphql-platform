using HotChocolate.Fusion.Events;
using HotChocolate.Fusion.Events.Contracts;
using HotChocolate.Fusion.Extensions;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Logging.LogEntryHelper;

namespace HotChocolate.Fusion.SourceSchemaValidationRules;

/// <summary>
/// The <c>@provides</c> directive allows a field to “provide” additional nested fields on the
/// composite type it returns. If a field’s base type is not an object, interface, or union type
/// (e.g., String, Int, Boolean, Enum, or an input type), it cannot hold nested fields for
/// <c>@provides</c> to select. Consequently, attaching <c>@provides</c> to such a field is
/// invalid and raises a PROVIDES_ON_NON_COMPOSITE_FIELD error.
/// </summary>
/// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Provides-on-Non-Composite-Field">
/// Specification
/// </seealso>
internal sealed class ProvidesOnNonCompositeFieldRule : IEventHandler<OutputFieldEvent>
{
    public void Handle(OutputFieldEvent @event, CompositionContext context)
    {
        var (field, _, schema) = @event;

        if (field.HasProvidesDirective)
        {
            var fieldType = field.Type.AsTypeDefinition();

            if (fieldType is not MutableComplexTypeDefinition
                and not MutableUnionTypeDefinition)
            {
                context.Log.Write(ProvidesOnNonCompositeField(field, schema));
            }
        }
    }
}
