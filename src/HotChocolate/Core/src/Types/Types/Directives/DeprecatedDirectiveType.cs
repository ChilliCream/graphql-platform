#nullable disable

using HotChocolate.Properties;

namespace HotChocolate.Types;

/// <summary>
/// <para>
/// The @deprecated directive is used within the type system definition
/// language to indicate deprecated portions of a GraphQL service’s schema,
/// such as deprecated fields on a type or deprecated enum values.
/// </para>
/// <para>
/// Deprecations include a reason for why it is deprecated,
/// which is formatted using Markdown syntax (as specified by CommonMark).
/// </para>
/// </summary>
public sealed class DeprecatedDirectiveType : DirectiveType<DeprecatedDirective>
{
    protected override void Configure(
        IDirectiveTypeDescriptor<DeprecatedDirective> descriptor)
    {
        descriptor
            .Name(DirectiveNames.Deprecated.Name)
            .Description(TypeResources.DeprecatedDirectiveType_TypeDescription)
            .Location(DirectiveLocation.FieldDefinition)
            .Location(DirectiveLocation.ArgumentDefinition)
            .Location(DirectiveLocation.InputFieldDefinition)
            .Location(DirectiveLocation.EnumValue)
            .Location(DirectiveLocation.DirectiveDefinition);

        descriptor
            .Argument(t => t.Reason)
            .Name(DirectiveNames.Deprecated.Arguments.Reason)
            .Description(TypeResources.DeprecatedDirectiveType_ReasonDescription)
            .Type<NonNullType<StringType>>()
            .DefaultValue(DirectiveNames.Deprecated.Arguments.DefaultReason);
    }
}
