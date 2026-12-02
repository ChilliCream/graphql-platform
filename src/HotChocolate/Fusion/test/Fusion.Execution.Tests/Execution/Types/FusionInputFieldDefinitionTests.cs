using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Execution.Types;

public sealed class FusionInputFieldDefinitionTests : FusionTestBase
{
    [Fact]
    public void Coordinate_Should_BeDirectiveArgumentCoordinate_When_DeclaringMemberIsDirective()
    {
        // arrange
        var schema = FusionSchemaDefinition.Create(
            ComposeSchemaDocument(
                """
                type Query {
                    field: String
                }

                directive @marker(note: String) on FIELD
                """));
        var argument = schema.DirectiveDefinitions["marker"].Arguments["note"];

        // act
        var coordinate = argument.Coordinate;

        // assert
        Assert.Equal("@marker(note:)", coordinate.ToString());
    }
}
