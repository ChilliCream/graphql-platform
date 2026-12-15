using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning;

public class DependencyFreeRequirementTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_RetainArgument_When_RequirementIsConstant()
    {
        // arrange
        var schema = ComposeSchema(
            """
            type Query {
                field(x: Int @require(field: "$(1)->add(1)")): Int
            }
            """);

        // act
        var plan = PlanOperation(schema, "{ field }");

        // assert
        AssertMappedArgument(plan, "x", "Int", "$(1)->add(1)");
    }

    [Fact]
    public void Plan_Should_RetainArgument_When_OnlyRouterContextIsRead()
    {
        // arrange
        var schema = ComposeSchema(
            """
            type Query {
                field(locale: String @require(field: "$context.locale")): String
            }

            input RouterContext @routerContext {
                locale: String @fromEnvironmentVariable(name: "LOCALE")
            }
            """);

        // act
        var plan = PlanOperation(schema, "{ field }");

        // assert
        AssertMappedArgument(plan, "locale", "String", "$context.locale");
    }

    private static void AssertMappedArgument(
        OperationPlan plan,
        string argumentName,
        string type,
        string map)
    {
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.AllNodes));
        var requirement = Assert.Single(node.Requirements.ToArray());
        Assert.Equal(
            (type, map, true, 0),
            (
                requirement.Type.ToString(),
                requirement.Map.ToString(),
                requirement.Path.IsRoot,
                requirement.ContextRoots.Length));

        var expected = Utf8GraphQLParser.Parse(
            $$"""
            query {{node.Operation.Name}}(${{requirement.Key}}: {{type}}) {
                field({{argumentName}}: ${{requirement.Key}})
            }
            """);
        var actual = Utf8GraphQLParser.Parse(node.Operation.Value.Span);
        Assert.Equal(expected.ToString(), actual.ToString());
    }
}
