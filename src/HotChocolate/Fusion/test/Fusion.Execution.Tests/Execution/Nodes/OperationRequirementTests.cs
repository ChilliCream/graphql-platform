using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Execution.Nodes;

public sealed class OperationRequirementTests
{
    [Theory]
    [InlineData("id", false)]
    [InlineData("author.id", false)]
    [InlineData("{ id, name }", false)]
    [InlineData("items[{ id }]", false)]
    [InlineData("<Book>.id", false)]
    [InlineData("$args.id", false)]
    [InlineData("ids->first()", true)]
    [InlineData("items->filter(i => i.id)", true)]
    [InlineData("id ?? name", true)]
    [InlineData("$(1)", true)]
    [InlineData("$context.tenant", true)]
    [InlineData("{ id, tenant: $context.tenant }", true)]
    [InlineData("author.{ id, name: $(1) }", true)]
    [InlineData("items[{ value: $context.tenant }]", true)]
    public void UsesExtendedSyntax_Should_MatchRouterOnlySyntax(string map, bool expected)
    {
        // arrange
        var node = new FieldSelectionMapParser(map).Parse();

        // act
        var uses = OperationRequirement.UsesExtendedSyntax(node);

        // assert
        Assert.Equal(expected, uses);
    }
}
