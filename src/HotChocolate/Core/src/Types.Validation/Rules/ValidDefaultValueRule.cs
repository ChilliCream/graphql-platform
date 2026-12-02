using HotChocolate.Events;
using HotChocolate.Events.Contracts;
using HotChocolate.Language;
using HotChocolate.Language.Utilities;
using HotChocolate.Types;
using static HotChocolate.Logging.LogEntryHelper;

namespace HotChocolate.Rules;

/// <summary>
/// Argument and input field default values must be compatible with their type.
/// </summary>
/// <seealso href="https://spec.graphql.org/September2025/#sec-Objects.Type-Validation">
/// Specification (Objects)
/// </seealso>
/// <seealso href="https://spec.graphql.org/September2025/#sec-Interfaces.Type-Validation">
/// Specification (Interfaces)
/// </seealso>
/// <seealso href="https://spec.graphql.org/September2025/#sec-Input-Objects.Type-Validation">
/// Specification (Input Objects)
/// </seealso>
/// <seealso href="https://spec.graphql.org/September2025/#sec-Type-System.Directives.Type-Validation">
/// Specification (Directives)
/// </seealso>
public sealed class ValidDefaultValueRule : IValidationEventHandler<DefaultValueNodeEvent>
{
    private readonly Func<IInputValueDefinition, bool> _includeInputValue;

    /// <summary>
    /// Initializes a new instance of the rule that checks every argument and Input Object field.
    /// </summary>
    public ValidDefaultValueRule()
        : this(static _ => true)
    {
    }

    /// <summary>
    /// Initializes a new instance of the rule that treats the arguments and Input Object fields for
    /// which <paramref name="includeInputValue"/> returns <c>false</c> as absent from the schema.
    /// </summary>
    internal ValidDefaultValueRule(Func<IInputValueDefinition, bool> includeInputValue)
    {
        _includeInputValue = includeInputValue;
    }

    /// <summary>
    /// Checks that the default value node is compatible with the expected type at its position.
    /// </summary>
    public void Handle(DefaultValueNodeEvent @event, ValidationContext context)
    {
        var (value, type, path, root) = @event;

        if (!_includeInputValue(root) || !IsIncludedPath(root, path))
        {
            return;
        }

        var isNonNull = type.Kind is TypeKind.NonNull;
        var unwrapped = type.NullableType();

        // A null literal is only valid at a nullable position, so reject it under a non-null type.
        if (value.Kind is SyntaxKind.NullValue)
        {
            if (isNonNull)
            {
                ReportIncompatibleType(context, root, path, type);
            }

            return;
        }

        // Default values are constant; a variable is never valid.
        if (value.Kind is SyntaxKind.Variable)
        {
            ReportIncompatibleType(context, root, path, type);

            return;
        }

        switch (unwrapped.Kind)
        {
            case TypeKind.List:
                // Element-level checks fire on the recursed element nodes.
                break;

            case TypeKind.InputObject:
                if (value is not ObjectValueNode inputObjectValue)
                {
                    ReportIncompatibleType(context, root, path, type);
                    break;
                }

                ValidateInputObject(
                    context,
                    root,
                    path,
                    (IInputObjectTypeDefinition)unwrapped.NamedType(),
                    inputObjectValue);
                break;

            case TypeKind.Enum:
                // Kind only. The undefined-name check is owned by EnumValueIsDefinedRule.
                if (value.Kind is not SyntaxKind.EnumValue)
                {
                    ReportIncompatibleType(context, root, path, type);
                }

                break;

            case TypeKind.Scalar:
                if (!((IScalarTypeDefinition)unwrapped.NamedType()).IsValueCompatible(value))
                {
                    ReportIncompatibleType(context, root, path, type);
                }

                break;
        }
    }

    /// <summary>
    /// Determines whether every Input Object field on <paramref name="path"/> from
    /// <paramref name="root"/> is included.
    /// </summary>
    private bool IsIncludedPath(IInputValueDefinition root, IReadOnlyList<object> path)
    {
        IType type = root.Type;

        foreach (var segment in path)
        {
            if (segment is not string fieldName)
            {
                continue;
            }

            var inputObject = (IInputObjectTypeDefinition)type.NamedType();

            if (!inputObject.Fields.TryGetField(fieldName, out var field)
                || !_includeInputValue(field))
            {
                return false;
            }

            type = field.Type;
        }

        return true;
    }

    private void ValidateInputObject(
        ValidationContext context,
        IInputValueDefinition root,
        IReadOnlyList<object> path,
        IInputObjectTypeDefinition inputObject,
        ObjectValueNode value)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var fieldValue in value.Fields)
        {
            if (!seen.Add(fieldValue.Name.Value))
            {
                context.Log.Write(DuplicateFieldInDefaultValue(root, path, fieldValue.Name.Value));
            }

            if (!inputObject.Fields.TryGetField(fieldValue.Name.Value, out var field)
                || !_includeInputValue(field))
            {
                context.Log.Write(UnknownFieldInDefaultValue(root, path, fieldValue.Name.Value));
            }
        }

        foreach (var field in inputObject.Fields)
        {
            if (field.Type.IsNonNullType()
                && field.DefaultValue is null
                && !seen.Contains(field.Name)
                && _includeInputValue(field))
            {
                context.Log.Write(MissingRequiredFieldInDefaultValue(root, path, field.Name));
            }
        }

        if (inputObject.IsOneOf
            && (value.Fields.Count != 1 || value.Fields[0].Value.Kind is SyntaxKind.NullValue))
        {
            context.Log.Write(OneOfDefaultValueMustHaveExactlyOneField(root, path, inputObject.Name));
        }
    }

    private static void ReportIncompatibleType(
        ValidationContext context,
        IInputValueDefinition root,
        IReadOnlyList<object> path,
        IType type)
    {
        context.Log.Write(IncompatibleDefaultValueType(root, path, type.ToTypeNode().Print()));
    }
}
