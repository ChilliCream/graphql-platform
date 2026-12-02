using HotChocolate.Events;
using HotChocolate.Events.Contracts;
using HotChocolate.Types;
using static HotChocolate.Logging.LogEntryHelper;

namespace HotChocolate.Rules;

/// <summary>
/// Required arguments and Input Object fields must not be deprecated.
/// </summary>
/// <seealso href="https://spec.graphql.org/September2025/#sec-Objects.Type-Validation">
/// Specification (Objects)
/// </seealso>
/// <seealso href="https://spec.graphql.org/September2025/#sec-Interfaces.Type-Validation">
/// Specification (Interfaces)
/// </seealso>
/// <seealso href="https://spec.graphql.org/September2025/#sec-Type-System.Directives.Type-Validation">
/// Specification (Directives)
/// </seealso>
public sealed class ValidDeprecationRule : IValidationEventHandler<InputValueEvent>
{
    private readonly Func<IInputValueDefinition, bool> _includeInputValue;

    /// <summary>
    /// Initializes a new instance of the rule that checks every argument and Input Object field.
    /// </summary>
    public ValidDeprecationRule()
        : this(static _ => true)
    {
    }

    /// <summary>
    /// Initializes a new instance of the rule that checks only the arguments and Input Object
    /// fields for which <paramref name="includeInputValue"/> returns <c>true</c>.
    /// </summary>
    internal ValidDeprecationRule(Func<IInputValueDefinition, bool> includeInputValue)
    {
        _includeInputValue = includeInputValue;
    }

    /// <summary>
    /// Checks that required arguments and Input Object fields are not deprecated.
    /// </summary>
    public void Handle(InputValueEvent @event, ValidationContext context)
    {
        var inputValue = @event.InputValue;

        if (inputValue.IsDeprecated
            && inputValue.Type.IsNonNullType()
            && inputValue.DefaultValue is null
            && _includeInputValue(inputValue))
        {
            var error = inputValue.DeclaringMember is IInputObjectTypeDefinition
                ? InvalidInputFieldDeprecation(inputValue)
                : InvalidArgumentDeprecation(inputValue);

            context.Log.Write(error);
        }
    }
}
