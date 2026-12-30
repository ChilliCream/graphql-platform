using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Properties.CompositionResources;
using static HotChocolate.Fusion.WellKnownDirectiveNames;
using argNames = HotChocolate.Fusion.WellKnownArgumentNames;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fusion__schema_metadata</c> directive is used to provide additional metadata for a
/// source schema.
/// </summary>
/// <remarks>
/// With <c>includeConnectorArguments</c>, the directive also declares the <c>origin</c>,
/// <c>coordinate</c> and <c>label</c> arguments of a generated connector source schema.
/// </remarks>
internal sealed class FusionSchemaMetadataMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public FusionSchemaMetadataMutableDirectiveDefinition(
        MutableScalarTypeDefinition stringType,
        MutableScalarTypeDefinition booleanType,
        bool includeConnectorArguments)
        : base(FusionSchemaMetadata)
    {
        Description = FusionSchemaMetadataMutableDirectiveDefinition_Description;

        Arguments.Add(new MutableInputFieldDefinition(argNames.Name, new NonNullType(stringType))
        {
            Description = FusionSchemaMetadataMutableDirectiveDefinition_Argument_Name_Description
        });

        Arguments.Add(new MutableInputFieldDefinition(argNames.Kind, stringType));

        if (includeConnectorArguments)
        {
            Arguments.Add(new MutableInputFieldDefinition(argNames.Origin, stringType));
            Arguments.Add(new MutableInputFieldDefinition(argNames.Coordinate, stringType));
            Arguments.Add(new MutableInputFieldDefinition(argNames.Label, stringType));
        }

        Arguments.Add(
            new MutableInputFieldDefinition(
                argNames.AllowNonResolvableInterfaceObjects,
                booleanType));

        Locations = DirectiveLocation.EnumValue;
    }
}
