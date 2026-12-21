using System.Reflection;
using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types.Composite;

/// <summary>
/// <para>
/// Applies the @inaccessible directive to the type system member to prevent it
/// from being accessible through the client-facing composite schema,
/// even if it is accessible in the underlying source schemas.
/// </para>
/// <para>
/// <code language="graphql">
/// type User {
///   id: ID!
///   name: String!
///   email: String! @inaccessible
/// }
/// </code>
/// </para>
/// <para>
/// <see href="https://graphql.github.io/graphql-federation-spec/draft/#sec--inaccessible"/>
/// </para>
/// </summary>
[AttributeUsage(
    AttributeTargets.Class
    | AttributeTargets.Enum
    | AttributeTargets.Field
    | AttributeTargets.Interface
    | AttributeTargets.Method
    | AttributeTargets.Parameter
    | AttributeTargets.Property
    | AttributeTargets.Struct)]
public sealed class InaccessibleAttribute : DescriptorAttribute
{
    public InaccessibleAttribute()
    {
    }

    public InaccessibleAttribute(bool scoped)
        => IsScoped = scoped;

    /// <summary>
    /// Indicates if the directive is scoped to the current extension or type in view or to the complete type.
    /// </summary>
    public bool IsScoped { get; }

    protected internal override void TryConfigure(
        IDescriptorContext context,
        IDescriptor descriptor,
        ICustomAttributeProvider? attributeProvider)
    {
        switch (descriptor)
        {
            case IEnumTypeDescriptor enumTypeDescriptor:
                enumTypeDescriptor.Inaccessible();
                break;

            case IEnumValueDescriptor enumValueDescriptor:
                enumValueDescriptor.Inaccessible();
                break;

            case IInterfaceTypeDescriptor interfaceTypeDescriptor:
                interfaceTypeDescriptor.Inaccessible(IsScoped);
                break;

            case IInterfaceFieldDescriptor interfaceFieldDescriptor:
                interfaceFieldDescriptor.Inaccessible();
                break;

            case IInputObjectTypeDescriptor inputObjectTypeDescriptor:
                inputObjectTypeDescriptor.Inaccessible();
                break;

            case IInputFieldDescriptor inputFieldDescriptor:
                inputFieldDescriptor.Inaccessible();
                break;

            case IObjectTypeDescriptor objectTypeDescriptor:
                objectTypeDescriptor.Inaccessible(IsScoped);
                break;

            case IObjectFieldDescriptor objectFieldDescriptor:
                objectFieldDescriptor.Inaccessible();
                break;

            case IArgumentDescriptor argumentDescriptor:
                argumentDescriptor.Inaccessible();
                break;

            case IUnionTypeDescriptor unionTypeDescriptor:
                unionTypeDescriptor.Inaccessible();
                break;

            case IScalarTypeDescriptor scalarTypeDescriptor:
                scalarTypeDescriptor.Inaccessible();
                break;

            default:
                throw new NotSupportedException(
                    $"The '{descriptor.GetType().Name}' descriptor is not supported.");
        }
    }
}
