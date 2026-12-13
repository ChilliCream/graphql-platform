using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

public sealed class RouterContextDefinitionTests
{
    [Fact]
    public void Create_Should_ReturnInputObjectDirective_When_RouterContextConstructed()
    {
        // arrange & act
        var definition = new RouterContextMutableDirectiveDefinition();

        // assert
        definition.ToString().MatchInlineSnapshot(
            """
            "The @routerContext directive marks an input object type as part of the router context."
            directive @routerContext on INPUT_OBJECT
            """);
    }

    [Fact]
    public void Create_Should_ReturnInputFieldDirectives_When_BindingDirectivesConstructed()
    {
        // arrange
        var stringType = BuiltIns.String.Create();

        // act
        var definitions = new MutableDirectiveDefinition[]
        {
            new FromSettingsMutableDirectiveDefinition(stringType),
            new FromEnvironmentVariableMutableDirectiveDefinition(stringType),
            new FromRouterContextMutableDirectiveDefinition(stringType),
            new FromHttpContextMutableDirectiveDefinition()
        };

        // assert
        definitions.Select(d => d.ToString()).MatchInlineSnapshots(
        [
            """
            "The @fromSettings directive binds a router context field to a value of the settings."
            directive @fromSettings(
              "The path of the settings value, starting with '$'."
              path: String!
            ) on INPUT_FIELD_DEFINITION
            """,
            """
            "The @fromEnvironmentVariable directive binds a router context field to an environment variable."
            directive @fromEnvironmentVariable(
              "The name of the environment variable."
              name: String!
            ) on INPUT_FIELD_DEFINITION
            """,
            """
            "The @fromRouterContext directive binds a router context field to another value of the router context."
            directive @fromRouterContext(
              "The path of the router context value, starting with '$'."
              path: String!
            ) on INPUT_FIELD_DEFINITION
            """,
            """
            "The @fromHttpContext directive binds a router context field to the context of the incoming HTTP request."
            directive @fromHttpContext on INPUT_FIELD_DEFINITION
            """
        ]);
    }
}
