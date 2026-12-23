using static HotChocolate.Properties.TypeResources;

namespace HotChocolate.Types;

/// <summary>
/// The <c>@oneOf</c> directive is used within the type system definition language
/// to indicate that an Input Object is a OneOf Input Object.
///
/// <code>
/// input UserUniqueCondition @oneOf {
///   id: ID
///   username: String
///   organizationAndEmail: OrganizationAndEmailInput
/// }
/// </code>
/// </summary>
public sealed class OneOfDirectiveType : DirectiveType
{
    protected override void Configure(IDirectiveTypeDescriptor descriptor)
        => descriptor
            .Name(DirectiveNames.OneOf.Name)
            .Description(OneOfDirectiveType_Description)
            .Location(DirectiveLocation.InputObject);
}
