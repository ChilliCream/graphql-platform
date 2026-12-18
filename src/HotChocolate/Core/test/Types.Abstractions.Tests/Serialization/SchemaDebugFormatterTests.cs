using System.Text;
using HotChocolate.Types.Mutable;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Serialization;

public sealed class SchemaDebugFormatterTests
{
    [Fact]
    public void Format_Should_PrependDeprecatedDirective_When_ObjectTypeIsDeprecated()
    {
        // arrange
        // the deprecation state is set programmatically, so the formatter synthesizes @deprecated
        const string sdl =
            """
            type Foo implements Bar @example {
              id: ID
            }

            interface Bar {
              id: ID
            }
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var fooType = (MutableObjectTypeDefinition)schema.Types["Foo"];
        fooType.DeprecationReason = "Use Bar.";

        // act
        var syntaxNode = SchemaDebugFormatter.Format(fooType);

        // assert
        syntaxNode.ToString().MatchInlineSnapshot(
            """
            type Foo implements Bar @deprecated(reason: "Use Bar.") @example {
              id: ID
            }
            """);
    }
}
