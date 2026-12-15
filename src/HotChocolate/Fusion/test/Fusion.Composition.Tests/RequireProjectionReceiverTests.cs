using System.Collections.Immutable;
using HotChocolate.Fusion.Logging;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion;

public sealed class RequireProjectionReceiverTests
{
    private const string AddressNeedsSubselections =
        "The field 'address' returns a composite type and must have subselections.";
    private const string ContactsNeedSubselections =
        "The field 'contacts' returns a composite type and must have subselections.";
    private const string DetailsNeedSubselections =
        "The field 'details' returns a composite type and must have subselections.";
    private const string MissingAddressField = "The field 'missing' does not exist on the type 'Address'.";
    private const string MissingSummaryInputField =
        "The field 'missing' does not exist on the input type 'SummaryInput'.";

    [Theory]
    [InlineData("addresses[zip]->first()", "String!")]
    [InlineData("addresses[zip]->last()", "String!")]
    [InlineData("addresses[zip]->first()->last()", "String!")]
    [InlineData("addresses[zip]->last()->first()", "String!")]
    [InlineData("addresses[zip]->size()", "Int")]
    [InlineData("addresses[zip]", "[String!]!")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->first()", "String!")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->last()", "String!")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->first()->last()", "String!")]
    [InlineData("addresses[zip]->first()->last()->size()", "Int")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->size()", "Int")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->filter(z => z->eq(z))->first()", "String!")]
    [InlineData("addresses[{ zip: zip }]->filter(a => a.zip->eq(a.zip))->size()", "Int")]
    public void Compose_Should_SelectAddressDependencies_When_RequirementProjectsZip(
        string map,
        string argumentType)
    {
        // arrange
        var sources = CreateSources(map, argumentType);

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.True(result.IsSuccess, string.Join("\n", log));
        var user = (MutableObjectTypeDefinition)result.Value.Types["User"];
        var requires = Assert.Single(user.Fields["summary"].Directives["fusion__requires"]);
        var dependencies = Assert.IsType<StringValueNode>(requires.Arguments["requirements"]).Value;
        Utf8GraphQLParser.Parse($"{{ {dependencies} }}").ToString(indented: false).MatchInlineSnapshot("""
            { addresses { zip } }
            """);
    }

    [Theory]
    [InlineData("addresses[contacts[zip]]->first()->first()", "String!", "{ addresses { contacts { zip } } }")]
    [InlineData(
        "addresses[contacts[zip]]->first()->filter(z => z->eq(z))->last()->first()",
        "String!",
        "{ addresses { contacts { zip } } }")]
    [InlineData("addresses[contacts[zip]->first()->last()]->first()", "String!", "{ addresses { contacts { zip } } }")]
    [InlineData("addresses[optionalZip]->first()->last()", "String", "{ addresses { optionalZip } }")]
    [InlineData(
        "addresses[contacts[zip]]->last()->filter(z => z->eq(z))->first()",
        "String!",
        "{ addresses { contacts { zip } } }")]
    [InlineData("addresses[contacts[zip]->first()]->last()", "String!", "{ addresses { contacts { zip } } }")]
    [InlineData(
        "addresses[contacts[zip]]->first()->filter(z => z->eq(z))->size()",
        "Int",
        "{ addresses { contacts { zip } } }")]
    [InlineData("addresses->filter(a => a.active)[zip]->first()", "String!", "{ addresses { active zip } }")]
    [InlineData("addresses->filter(a => a.active)[zip]->first()->last()", "String!", "{ addresses { active zip } }")]
    [InlineData(
        "addresses->filter(a => a.active)->filter(a => a.enabled)[zip]->size()",
        "Int",
        "{ addresses { active enabled zip } }")]
    [InlineData("addresses->filter(a => a.active)[zip]", "[String!]!", "{ addresses { active zip } }")]
    [InlineData("addresses->filter(a => a.active)[{ zip }]->size()", "Int", "{ addresses { active zip } }")]
    [InlineData(
        "addresses->filter(a => a.active)[contacts[zip]]->size()",
        "Int",
        "{ addresses { active contacts { zip } } }")]
    [InlineData(
        "addresses[zip]->filter(c => c->eq(c))[{ label: $({ custom: \"v\" }).{ custom } }]->size()",
        "Int",
        "{ addresses { zip } }")]
    [InlineData("addresses[tags]->last()", "[String!]!", "{ addresses { tags } }")]
    [InlineData("addresses[tags]->first()->last()", "String!", "{ addresses { tags } }")]
    [InlineData("addresses[details.tags]->first()", "[String!]!", "{ addresses { details { tags } } }")]
    [InlineData("addresses[tags->first()]->last()", "String!", "{ addresses { tags } }")]
    [InlineData("addresses[details.tags->last()]->first()", "String!", "{ addresses { details { tags } } }")]
    [InlineData("addresses[tags->first()]->last()->size()", "Int", "{ addresses { tags } }")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))", "[String!]!", "{ addresses { zip } }")]
    [InlineData("addresses[tags]->first()->filter(z => z->eq(z))", "[String!]!", "{ addresses { tags } }")]
    [InlineData(
        "addresses[contacts[zip]]->filter(z => z->eq(z))",
        "[[String!]!]!",
        "{ addresses { contacts { zip } } }")]
    [InlineData(
        "addresses[contacts[zip]]->first()->filter(z => z->eq(z))",
        "[String!]!",
        "{ addresses { contacts { zip } } }")]
    [InlineData("addresses[optionalZip]->filter(z => z->eq(z))", "[String]!", "{ addresses { optionalZip } }")]
    [InlineData("addresses[tags->first() ?? tags->last()]->first()", "String!", "{ addresses { tags } }")]
    [InlineData("addresses[active ?? enabled]->first()", "Boolean!", "{ addresses { active enabled } }")]
    [InlineData(
        "addresses[$context.http.request.headers.authorization ?? zip]->first()->last()",
        "String!",
        "{ addresses { zip } }")]
    [InlineData(
        "addresses[contacts[zip] ?? tags]->first()->filter(z => z->eq(z))",
        "[String!]!",
        "{ addresses { contacts { zip } tags } }")]
    [InlineData("addresses[active | enabled]->first()", "Boolean!", "{ addresses { active enabled } }")]
    [InlineData("addresses[tags->first() | tags->last()]->first()", "String!", "{ addresses { tags } }")]
    [InlineData(
        "addresses[zip | optionalZip]->filter(z => z->eq(z))",
        "[String]!",
        "{ addresses { zip optionalZip } }")]
    [InlineData(
        "addresses[contacts[zip] | tags]->first()->filter(z => z->eq(z))",
        "[String!]!",
        "{ addresses { contacts { zip } tags } }")]
    [InlineData(
        "addresses[$context.http.request.headers.authorization | zip]->first()->last()",
        "String!",
        "{ addresses { zip } }")]
    [InlineData(
        "addresses[contacts[zip]->last() ?? tags->first()]->first()",
        "String!",
        "{ addresses { contacts { zip } tags } }")]
    [InlineData(
        "addresses[contacts[zip]->last() | tags->first()]->first()",
        "String!",
        "{ addresses { contacts { zip } tags } }")]
    [InlineData(
        "addresses[contacts->filter(c => c.zip)->first()]->last()->size()",
        "Int",
        "{ addresses { contacts { zip } } }")]
    [InlineData(
        "addresses[contacts->filter(c => c->eq(c))[zip]->first()]->last()",
        "String!",
        "{ addresses { contacts { zip } } }")]
    [InlineData(
        "addresses[contacts->filter(c => c.zip)->size() | tags->size()]->last()",
        "Int",
        "{ addresses { contacts { zip } tags } }")]
    [InlineData(
        "addresses[$context.http.request.headers.authorization->first() | zip]->last()",
        "String!",
        "{ addresses { zip } }")]
    [InlineData(
        "addresses[{ c: contacts[zip]->last() ?? tags->first() }]->size()",
        "Int",
        "{ addresses { contacts { zip } tags } }")]
    [InlineData(
        "addresses->filter(a => a.active)[{ nested: { c: contacts->filter(c => c.zip)->last() } }]->size()",
        "Int",
        "{ addresses { active contacts { zip } } }")]
    [InlineData("addresses[{ zip tags }]->size()", "Int", "{ addresses { zip tags } }")]
    [InlineData(
        "addresses[{ c: $context.http.request.headers.authorization->last() | zip }]->size()",
        "Int",
        "{ addresses { zip } }")]
    [InlineData(
        "addresses[{ c: details.tags ?? details.codes }]->size()",
        "Int",
        "{ addresses { details { tags codes } } }")]
    [InlineData(
        "addresses[{ c: details.tags } | { c: details.codes }]->size()",
        "Int",
        "{ addresses { details { tags codes } } }")]
    [InlineData(
        "addresses[{ c: details.tags } ?? { c: details.codes }]->size()",
        "Int",
        "{ addresses { details { tags codes } } }")]
    [InlineData(
        "addresses[{ c: contacts->filter(c => c.zip)->last() } | { c: contacts->filter(c => c.name)->last() }]->size()",
        "Int",
        "{ addresses { contacts { zip name } } }")]
    [InlineData(
        "addresses[{ c: contacts[zip]->last() ?? contacts[name]->first() }]->size()",
        "Int",
        "{ addresses { contacts { zip name } } }")]
    [InlineData(
        "addresses[contacts[name]->first() | contacts[zip]->last()]->size()",
        "Int",
        "{ addresses { contacts { name zip } } }")]
    public void Compose_Should_SelectDependencies_When_UsingNestedOrFilteredLists(
        string map,
        string argumentType,
        string expectedSelection)
    {
        // arrange
        var sources = CreateSources(map, argumentType);

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.True(result.IsSuccess, string.Join("\n", log));
        var user = (MutableObjectTypeDefinition)result.Value.Types["User"];
        var requires = Assert.Single(user.Fields["summary"].Directives["fusion__requires"]);
        var dependencies = Assert.IsType<StringValueNode>(requires.Arguments["requirements"]).Value;
        Utf8GraphQLParser.Parse($"{{ {dependencies} }}")
            .ToString(indented: false)
            .MatchInlineSnapshot(expectedSelection);
    }

    [Theory]
    [InlineData("addresses[id]->first()", "ID!", "The field 'id' does not exist on the type 'Address'.")]
    [InlineData("addresses[id]->size()", "Int", "The field 'id' does not exist on the type 'Address'.")]
    [InlineData(
        "addresses[zip]->first()",
        "Int!",
        "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[zip]->last()",
        "Int!",
        "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[zip]->first()->last()",
        "Int!",
        "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData("addresses[active]->first()->last()", "Boolean!", "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[active]->first()->last()->size()",
        "Int",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[active]->last()->first()->size()",
        "Int",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[zip]->first()->filter(z => z->eq(z))->size()",
        "Int",
        "Expected a list input type but found 'String!'.")]
    [InlineData(
        "addresses[zip]->first()->filter(z => z->eq(z))",
        "String!",
        "Expected a list input type but found 'String!'.")]
    [InlineData(
        "addresses[zip]->first()->filter(z => z.missing)->last()",
        "String!",
        "Expected the parent type of field 'missing' to be a complex type but received 'String!'.")]
    [InlineData("addresses[active->first()]->last()", "Boolean!", "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[active->first()]->last()->size()",
        "Int",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[optionalZip->first()]->last()",
        "String!",
        "The field 'optionalZip' is of type 'String' instead of the expected input type 'String!'.")]
    [InlineData(
        "addresses[tags->first()]->last()",
        "Int!",
        "The field 'tags' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[tags->first()]->last()",
        "[String!]!",
        "The field 'tags' is of type 'String!' instead of the expected input type '[String!]!'.")]
    [InlineData(
        "addresses[details.tags->last()]->first()",
        "Int!",
        "The field 'tags' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[optionalZip]->first()->last()",
        "String!",
        "The field 'optionalZip' is of type 'String' instead of the expected input type 'String!'.")]
    [InlineData(
        "addresses[zip]->first()->last()->filter(z => z->eq(z))->first()",
        "String!",
        "Expected a list input type but found 'String!'.")]
    [InlineData(
        "addresses[contacts[zip]]->first()->last()->first()->filter(z => z.missing)->size()",
        "Int",
        "Expected the parent type of field 'missing' to be a complex type but received 'String!'.")]
    [InlineData(
        "addresses[zip]->filter(z => z.missing->eq(true))->size()",
        "Int",
        "Expected the parent type of field 'missing' to be a complex type but received 'String!'.")]
    [InlineData(
        "addresses[active]->filter(a => a.missing)->size()",
        "Int",
        "Expected the parent type of field 'missing' to be a complex type but received 'Boolean!'.")]
    [InlineData(
        "addresses[contacts[zip]]->filter(z => z.missing)->size()",
        "Int",
        "Expected the parent type of field 'missing' to be a complex type but received '[String!]'.")]
    [InlineData(
        "addresses[zip]->filter(z => z->eq(z))->first()",
        "Int!",
        "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[zip]->filter(z => z->eq(z))->last()",
        "Int!",
        "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[zip]->filter(z => z->eq(z))->filter(z => z->eq(z))->first()",
        "Int!",
        "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[contacts[zip]]->first()->first()",
        "Int!",
        "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[contacts[zip]]->last()->filter(z => z->eq(z))->first()",
        "Int!",
        "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[contacts[zip]]->first()->filter(z => z.missing)->size()",
        "Int",
        "Expected the parent type of field 'missing' to be a complex type but received 'String!'.")]
    [InlineData(
        "addresses[contacts[zip]]->first()->filter(z => z->eq(z.missing))->first()",
        "String!",
        "Expected the parent type of field 'missing' to be a complex type but received 'String!'.")]
    [InlineData(
        "addresses[zip]->filter(c => c->eq(c))[{ missing }]->size()",
        "Int",
        "Expected the parent type of field 'missing' to be a complex type but received 'String!'.")]
    [InlineData(
        "codes->filter(c => c->eq(c))[{ zip }]->size()",
        "Int",
        "Expected the parent type of field 'zip' to be a complex type but received 'String!'.")]
    [InlineData(
        "codes->filter(c => c->eq(c))[{ alias: zip }]->size()",
        "Int",
        "Expected the parent type of field 'zip' to be a complex type but received 'String!'.")]
    [InlineData(
        "addresses[zip]->filter(c => c->eq(c))->filter(c => c->eq(c))[{ id }]->size()",
        "Int",
        "Expected the parent type of field 'id' to be a complex type but received 'String!'.")]
    [InlineData(
        "addresses[tags]->filter(ts => ts->eq(ts))[{ zip }]->size()",
        "Int",
        "Expected the parent type of field 'zip' to be a complex type but received '[String!]!'.")]
    [InlineData(
        "addresses[tags]->filter(ts => ts->eq(ts))[[{ zip }]]->size()",
        "Int",
        "Expected the parent type of field 'zip' to be a complex type but received 'String!'.")]
    [InlineData(
        "codes->filter(c => c->eq(c))[{ label: { zip } }]->size()",
        "Int",
        "Expected the parent type of field 'zip' to be a complex type but received 'String!'.")]
    [InlineData(
        "codes[{ zip }]->size()",
        "Int",
        "The field 'codes' does not return a composite type and cannot have subselections.")]
    [InlineData(
        "codes[{ alias: zip }]->size()",
        "Int",
        "The field 'codes' does not return a composite type and cannot have subselections.")]
    [InlineData(
        "addresses->filter(a => a.active)[missing]->size()",
        "Int",
        "The field 'missing' does not exist on the type 'Address'.")]
    [InlineData(
        "addresses->filter(a => a.active)[{ missing }]->size()",
        "Int",
        "The field 'missing' does not exist on the type 'Address'.")]
    [InlineData(
        "addresses->filter(a => a.active)[zip]->first()",
        "Int!",
        "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[{ c: contacts ?? tags }]->size()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[{ c: tags ?? contacts }]->size()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[{ c: tags | contacts->last() }]->size()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[{ c: contacts }]->size()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[{ c: contacts->first() } | { c: tags->first() }]->size()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[{ contacts }]->size()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[{ nested: { c: contacts->filter(c => c->eq(c))->first() } }]->size()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses->filter(a => a.active)[{ nested: { contacts } }]->size()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses->filter(a => a.active)[{ c: contacts->last() }]->size()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[{ details }]->size()",
        "Int",
        "The field 'details' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[contacts ?? contacts]->first()",
        "Int!",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[contacts ?? tags]->first()",
        "[String!]!",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[contacts->first()]->first()",
        "Int!",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[tags ?? contacts]->first()",
        "[String!]!",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[contacts | contacts]->first()",
        "Int!",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[contacts | tags]->first()",
        "[String!]!",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[tags | contacts]->first()",
        "[String!]!",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[tags->last() | contacts->last()]->last()",
        "String!",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[contacts ?? tags]->last()->filter(z => z->eq(z))->size()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[contacts->last()->size()]->first()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[contacts->filter(c => c->eq(c))->first()]->last()",
        "Int",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[contacts]->first()",
        "Int!",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[contacts]->last()",
        "[String!]!",
        "The field 'contacts' returns a composite type and must have subselections.")]
    [InlineData(
        "addresses[tags]->first()",
        "Int!",
        "The field 'tags' is of type '[String!]!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[tags]->last()",
        "[Int!]!",
        "The field 'tags' is of type '[String!]!' instead of the expected input type '[Int!]!'.")]
    [InlineData(
        "addresses[details.tags]->last()",
        "[Int!]!",
        "The field 'tags' is of type '[String!]!' instead of the expected input type '[Int!]!'.")]
    [InlineData("addresses[zip]", "String!", "Expected a list input type but found 'String!'.")]
    [InlineData(
        "address[zip]->first()",
        "String!",
        "The field 'address' does not return a composite type and cannot have subselections.")]
    [InlineData(
        "codes[zip]->first()",
        "String!",
        "The field 'codes' does not return a composite type and cannot have subselections.")]
    [InlineData(
        "localAddresses[zip]->first()",
        "String!",
        "The required field 'User.localAddresses' must not be served by the requiring source schema 'B'.")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))", "Int!", "Expected a list input type but found 'Int!'.")]
    [InlineData(
        "addresses[zip]->filter(z => z->eq(z))->filter(z => z->eq(z))",
        "[Int!]!",
        "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[contacts[zip]]->filter(z => z->eq(z))",
        "[String!]!",
        "Expected a list input type but found 'String!'.")]
    [InlineData(
        "addresses[contacts[zip]]->first()->filter(z => z->eq(z))",
        "[Int!]!",
        "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[tags]->first()->filter(z => z->eq(z))",
        "Int!",
        "The field 'tags' is of type '[String!]!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[tags]->first()->filter(z => z->eq(z))",
        "[Int!]!",
        "The field 'tags' is of type '[String!]!' instead of the expected input type '[Int!]!'.")]
    [InlineData(
        "addresses[optionalZip]->filter(z => z->eq(z))",
        "[String!]!",
        "The field 'optionalZip' is of type 'String' instead of the expected input type 'String!'.")]
    [InlineData(
        "addresses[active->first() ?? enabled]->last()",
        "Boolean!",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[enabled ?? active->last()]->first()->size()",
        "Int",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[active ?? enabled]->first()->last()->size()",
        "Int",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[tags->first() ?? tags->last()]->first()",
        "Int!",
        "The field 'tags' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[tags->first() ?? tags->last()]->filter(z => z.missing)->size()",
        "Int",
        "Expected the parent type of field 'missing' to be a complex type but received 'String!'.")]
    [InlineData(
        "addresses[tags]->first()->filter(z => z->eq(z))",
        "[[String!]!]!",
        "The field 'tags' is of type '[String!]!' instead of the expected input type '[[String!]!]!'.")]
    [InlineData(
        "addresses[$context.http.request.headers.authorization ?? active]->first()->last()->size()",
        "Int",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[zip]->filter(z => z.missing)",
        "[String!]!",
        "Expected the parent type of field 'missing' to be a complex type but received 'String!'.")]
    [InlineData(
        "addresses[active | enabled]->first()->last()->size()",
        "Int",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[tags->first() | tags->last()]->first()",
        "Int!",
        "The field 'tags' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData(
        "addresses[zip | optionalZip]->filter(z => z.missing)->size()",
        "Int",
        "Expected the parent type of field 'missing' to be a complex type but received 'String!'.")]
    [InlineData(
        "addresses[zip ?? optionalZip]->filter(z => z.missing)->size()",
        "Int",
        "Expected the parent type of field 'missing' to be a complex type but received 'String!'.")]
    [InlineData(
        "addresses[zip | active]->first()->last()->size()",
        "Int",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[active | zip]->first()->last()->size()",
        "Int",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[enabled | enabled ?? active->last()]->first()->size()",
        "Int",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[$context.http.request.headers.authorization | active]->first()->last()->size()",
        "Int",
        "Expected a list input type but found 'Boolean!'.")]
    [InlineData(
        "addresses[tags | tags->last()]->first()",
        "[String!]!",
        "The field 'tags' is of type 'String!' instead of the expected input type '[String!]!'.")]
    [InlineData(
        "addresses[tags->last() | tags]->first()",
        "String!",
        "The field 'tags' is of type '[String!]!' instead of the expected input type 'String!'.")]
    [InlineData(
        "addresses[zip | optionalZip]->first()",
        "String!",
        "The field 'optionalZip' is of type 'String' instead of the expected input type 'String!'.")]
    public void Compose_Should_ReportInvalidFields_When_RequirementHasAnInvalidProjection(
        string map,
        string argumentType,
        string expectedError)
    {
        // arrange
        var sources = CreateSources(map, argumentType);

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal([expectedError], (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Theory]
    [InlineData("addresses[details | active]->first()->last()->size()", DetailsNeedSubselections)]
    [InlineData("addresses[active | details]->first()->last()->size()", DetailsNeedSubselections)]
    [InlineData("addresses[contacts ?? active]->first()->last()->size()", ContactsNeedSubselections)]
    [InlineData("addresses[active ?? contacts]->first()->last()->size()", ContactsNeedSubselections)]
    public void Compose_Should_ReportInvalidProjectedOperand_When_AnotherArmReadsABareComposite(
        string map,
        string missingSubselections)
    {
        // arrange
        var sources = CreateSources(map, "Int");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(
            [missingSubselections, "Expected a list input type but found 'Boolean!'."],
            (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Theory]
    [InlineData("addresses[{ c: contacts[zip] } | { c: contacts }]->size()", "contacts", "Int")]
    [InlineData("addresses[{ c: contacts } | { c: contacts[zip] }]->size()", "contacts", "Int")]
    [InlineData("addresses[{ c: contacts[zip] ?? contacts }]->size()", "contacts", "Int")]
    [InlineData("addresses[{ c: contacts ?? contacts[zip] }]->size()", "contacts", "Int")]
    [InlineData("addresses[contacts[zip] ?? contacts]->size()", "contacts", "Int")]
    [InlineData("addresses[contacts ?? contacts[zip]]->size()", "contacts", "Int")]
    [InlineData("addresses[{ c: contacts[zip] | contacts->last() }]->size()", "contacts", "Int")]
    [InlineData("addresses[{ c: contacts->last() | contacts[zip] }]->size()", "contacts", "Int")]
    [InlineData("addresses[contacts[zip] | contacts->first()]->size()", "contacts", "Int")]
    [InlineData("addresses[contacts->first() | contacts[zip]]->size()", "contacts", "Int")]
    [InlineData("addresses[{ c: details.tags } | { c: details }]->size()", "details", "Int")]
    [InlineData("addresses[{ c: details } | { c: details.tags }]->size()", "details", "Int")]
    [InlineData("addresses[{ c: details.tags ?? details }]->size()", "details", "Int")]
    [InlineData("addresses[{ c: details ?? details.tags }]->size()", "details", "Int")]
    [InlineData("addresses[contacts[zip] ?? contacts->filter(c => c->eq(c))]->size()", "contacts", "Int")]
    [InlineData("addresses[contacts->filter(c => c->eq(c)) ?? contacts[zip]]->size()", "contacts", "Int")]
    [InlineData("addresses[contacts[zip] ?? contacts]->first()", "contacts", "[String!]!")]
    [InlineData("addresses[contacts ?? contacts[zip]]->first()", "contacts", "[String!]!")]
    public void Compose_Should_RejectBareComposite_When_AnotherBranchSelectsItsChildren(
        string map,
        string field,
        string argumentType)
    {
        // arrange
        var sources = CreateSources(map, argumentType);

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(
            [$"The field '{field}' returns a composite type and must have subselections."],
            (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Theory]
    [InlineData("addresses[{ c: details ?? details }]->size()")]
    [InlineData("addresses[{ c: details | details }]->size()")]
    [InlineData("addresses[{ c: details ?? details | details }]->size()")]
    [InlineData("addresses[details ?? details]->size()")]
    public void Compose_Should_ReportOneError_When_ProjectedBranchesReadBareDetails(string map)
    {
        // arrange
        var sources = CreateSources(map, "Int");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(
            ["The field 'details' returns a composite type and must have subselections."],
            (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Theory]
    [InlineData(
        "{ count: addresses[{ c: contacts ?? contacts }]->size(), zip: address }",
        "SummaryInput",
        "contacts",
        "address")]
    [InlineData(
        "{ zip: address, count: addresses[{ c: contacts ?? contacts }]->size() }",
        "SummaryInput",
        "address",
        "contacts")]
    [InlineData("{ count: addresses[contacts]->size(), zip: address }", "SummaryInput", "contacts", "address")]
    [InlineData("{ count: addresses[contacts->first()]->size(), zip: address }", "SummaryInput", "contacts", "address")]
    [InlineData("{ count: addresses[{ contacts }]->size(), zip: address }", "SummaryInput", "contacts", "address")]
    [InlineData("{ count: addresses[{ details }]->size(), zip: address }", "SummaryInput", "details", "address")]
    [InlineData("{ count: addresses[{ c: details }]->size(), zip: address }", "SummaryInput", "details", "address")]
    [InlineData("addresses[{ c: details } | { c: details }]->size()", "Int", "details")]
    [InlineData("addresses[{ c: details } ?? { c: details }]->size()", "Int", "details")]
    [InlineData("addresses[{ c: contacts ?? contacts, d: details }]->size()", "Int", "contacts", "details")]
    [InlineData("addresses[{ d: details, c: contacts ?? contacts }]->size()", "Int", "details", "contacts")]
    [InlineData("addresses[{ c: details ?? details, d: details ?? details }]->size()", "Int", "details", "details")]
    [InlineData(
        "addresses[{ nested: { c: details ?? details } } | { nested: { c: details } }]->size()",
        "Int",
        "details")]
    [InlineData("addresses[{ c: details } | { nested: { c: details } }]->size()", "Int", "details", "details")]
    [InlineData("addresses[{ details } | { details: details }]->size()", "Int", "details")]
    [InlineData("addresses[{ c: contacts } | { c: alternate.contacts }]->size()", "Int", "contacts", "contacts")]
    [InlineData("addresses[{ c: contacts(limit: 1) ?? contacts(limit: 1) }]->size()", "Int", "contacts")]
    [InlineData("addresses[{ c: contacts(limit: 1) ?? contacts(limit: 2) }]->size()", "Int", "contacts", "contacts")]
    [InlineData(
        "{ count: addresses[details]->size(), zip: addresses[details]->first() }",
        "SummaryInput",
        "details",
        "details")]
    [InlineData("address ?? address", "Int", "address", "address")]
    [InlineData(
        "addresses[alternate.{ c: { d: contacts } } | { c: alternate.{ d: contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts } } | alternate.{ c: { d: contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[alternate.{ c: { d: contacts } } ?? { c: alternate.{ d: contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts } } ?? alternate.{ c: { d: contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts } } | { c: { d: alternate.contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: { d: alternate.contacts } } | { c: alternate.{ d: contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts } } ?? { c: { d: alternate.contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: { d: alternate.contacts } } ?? { c: alternate.{ d: contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: { d: alternate.contacts } } | alternate.{ c: { d: contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts } } | { c: { d: alternate.contacts } } | { c: alternate.{ d: contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts(limit: 2) } } | { c: { d: alternate.contacts(limit: 2) } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[alternate.{ c: { d: contacts } } | alternate.{ c: { d: contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts } } | { c: alternate.{ d: contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: { d: alternate.contacts } } | { c: { d: alternate.contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts } } | { c: { d: contacts } }]->size()",
        "Int",
        "contacts",
        "contacts")]
    [InlineData(
        "addresses[alternate.{ c: { d: contacts } } | { c: alternate.alternate.{ d: contacts } }]->size()",
        "Int",
        "contacts",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts } } | { c: { d: alternate.alternate.contacts } }]->size()",
        "Int",
        "contacts",
        "contacts")]
    [InlineData(
        "addresses[alternate.{ c: { d: contacts } } | { c: alternate.{ e: contacts } }]->size()",
        "Int",
        "contacts",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts } } | { c: { e: alternate.contacts } }]->size()",
        "Int",
        "contacts",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts } } | { e: { d: alternate.contacts } }]->size()",
        "Int",
        "contacts",
        "contacts")]
    [InlineData(
        "addresses[alternate.{ c: { d: contacts(limit: 1) } } | { c: alternate.{ d: contacts(limit: 2) } }]->size()",
        "Int",
        "contacts",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts(limit: 1) } } | { c: { d: alternate.contacts(limit: 2) } }]->size()",
        "Int",
        "contacts",
        "contacts")]
    [InlineData(
        "addresses[alternate.{ c: { contacts } } ?? { c: { contacts: alternate.contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[alternate.{ c: { d: contacts ?? contacts } } | { c: { d: alternate.contacts } }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate.{ d: contacts }, sibling: details } | { c: { d: alternate.contacts } }]->size()",
        "Int",
        "contacts",
        "details")]
    [InlineData(
        "addresses[{ sibling: details, c: alternate.{ d: contacts } } | { c: { d: alternate.contacts } }]->size()",
        "Int",
        "details",
        "contacts")]
    [InlineData(
        "addresses[alternate.{ c: { d: details } } | { c: { d: alternate.details } }]->size()",
        "Int",
        "details")]
    [InlineData(
        "addresses[{ c: { d: alternate.details } } | alternate.{ c: { d: details } }]->size()",
        "Int",
        "alternate.details")]
    [InlineData(
        "addresses[alternate.{ c: <Address>.contacts } | { c: alternate<Address>.contacts }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate<Address>.contacts } | alternate.{ c: <Address>.contacts }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[alternate.{ c: <Address>.contacts } ?? { c: alternate<Address>.contacts }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[{ c: alternate<Address>.contacts } ?? alternate.{ c: <Address>.contacts }]->size()",
        "Int",
        "contacts")]
    [InlineData(
        "addresses[alternate.{ c: <Address>.details } | { c: alternate<Address>.details }]->size()",
        "Int",
        "<Address>.details")]
    [InlineData(
        "addresses[{ c: alternate<Address>.details } ?? alternate.{ c: <Address>.details }]->size()",
        "Int",
        "alternate<Address>.details")]
    [InlineData(
        "addresses[alternate.{ c: <Address>.contacts } | { c: alternate.contacts }]->size()",
        "Int",
        "contacts",
        "contacts")]
    [InlineData(
        "addresses[alternate.{ c: <Address>.contacts } | { c: <Address>.alternate.contacts }]->size()",
        "Int",
        "contacts",
        "contacts")]
    public void Compose_Should_ReportMissingSubselectionsInOrder_When_ProjectionHasBareReads(
        string map,
        string argumentType,
        params string[] fields)
    {
        // arrange
        var sources = CreateSources(map, argumentType);
        var expectedErrors = fields.Select(
            field => $"The field '{field}' returns a composite type and must have subselections.");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(expectedErrors, (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Theory]
    [InlineData("addresses[alternate.{ c: { d: contacts[zip] } } | { c: alternate.{ d: contacts[zip] } }]->size()")]
    [InlineData("addresses[{ c: alternate.{ d: contacts[zip] } } | { c: { d: alternate.contacts[zip] } }]->size()")]
    [InlineData(
        "addresses[alternate.{ c: <Address>.contacts[zip] } | { c: alternate<Address>.contacts[zip] }]->size()")]
    public void Compose_Should_PreserveSelectedDependencies_When_ProjectedReadIsSplitAcrossPaths(string map)
    {
        // arrange
        var sources = CreateSources(map, "Int");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.Empty(log);
        var user = (MutableObjectTypeDefinition)result.Value.Types["User"];
        var requires = Assert.Single(user.Fields["summary"].Directives["fusion__requires"]);
        var dependencies = Assert.IsType<StringValueNode>(requires.Arguments["requirements"]).Value;
        Utf8GraphQLParser.Parse($"{{ {dependencies} }}").ToString(indented: false).MatchInlineSnapshot("""
            { addresses { alternate { contacts { zip } } } }
            """);
    }

    [Theory]
    [InlineData("addresses[{ c: contacts ?? contacts, d: missing }]->size()")]
    [InlineData("addresses[{ c: contacts } | { c: missing }]->size()")]
    public void Compose_Should_ReportIndependentInvalidField_When_AnEarlierReadIsBare(string map)
    {
        // arrange
        var sources = CreateSources(map, "Int");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(
            [
                "The field 'contacts' returns a composite type and must have subselections.",
                "The field 'missing' does not exist on the type 'Address'."
            ],
            (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Theory]
    [InlineData(
        "addresses[{ c: contacts, missing } | { c: contacts }]->size()",
        "Int",
        ContactsNeedSubselections,
        MissingAddressField)]
    [InlineData(
        "addresses[{ missing, c: contacts } | { c: contacts }]->size()",
        "Int",
        MissingAddressField,
        ContactsNeedSubselections)]
    [InlineData(
        "addresses[{ c: details, missing } ?? { c: details }]->size()",
        "Int",
        DetailsNeedSubselections,
        MissingAddressField)]
    [InlineData(
        "addresses[{ c: details } ?? { c: details, missing }]->size()",
        "Int",
        DetailsNeedSubselections,
        MissingAddressField)]
    [InlineData(
        "addresses[{ zip: details, missing } | { zip: details }]->first()",
        "SummaryInput",
        DetailsNeedSubselections,
        MissingSummaryInputField)]
    [InlineData(
        "addresses[{ zip: details, missing: zip } ?? { zip: details }]->first()",
        "SummaryInput",
        DetailsNeedSubselections,
        MissingSummaryInputField)]
    [InlineData(
        "addresses[{ zip: details, count } | { zip: details }]->first()",
        "SummaryInput",
        DetailsNeedSubselections,
        "The field 'count' does not exist on the type 'Address'.")]
    public void Compose_Should_PreserveAlternativeOwnership_When_AProjectedObjectFieldIsMissing(
        string map,
        string argumentType,
        string firstError,
        string secondError)
    {
        // arrange
        var sources = CreateSources(map, argumentType);

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal([firstError, secondError], (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Theory]
    [InlineData(
        "{ count: addresses[details]->filter(c => c->eq(c))[tags]->size(), zip: address }",
        DetailsNeedSubselections,
        AddressNeedsSubselections)]
    [InlineData(
        "{ zip: address, count: addresses[details]->filter(c => c->eq(c))[tags]->size() }",
        AddressNeedsSubselections,
        DetailsNeedSubselections)]
    [InlineData(
        "{ count: addresses[details ?? details]->filter(c => c->eq(c))[tags]->size(), zip: address }",
        DetailsNeedSubselections,
        AddressNeedsSubselections)]
    [InlineData(
        "{ count: addresses[contacts->first()]->filter(c => c->eq(c))[zip]->size(), zip: address }",
        ContactsNeedSubselections,
        AddressNeedsSubselections)]
    [InlineData(
        "{ count: addresses[details]->filter(c => c->eq(c))->filter(c => c->eq(c))[tags]->size(), zip: address }",
        DetailsNeedSubselections,
        AddressNeedsSubselections)]
    [InlineData(
        "{ count: addresses[{ details }]->filter(c => c->eq(c))[details]->size(), zip: address }",
        DetailsNeedSubselections,
        AddressNeedsSubselections)]
    [InlineData(
        "{ count: addresses[details | zip]->filter(c => c->eq(c))[tags]->size(), zip: address }",
        DetailsNeedSubselections,
        "Expected the parent type of field 'tags' to be a complex type but received 'String!'.")]
    [InlineData(
        "{ count: addresses[details]->filter(c => c->eq(c))[tags]->size() ?? address, zip: address }",
        DetailsNeedSubselections,
        AddressNeedsSubselections,
        AddressNeedsSubselections)]
    public void Compose_Should_ValidateReprojectionOnlyAgainstUsableReceivers_When_AProjectedReadIsBare(
        string map,
        params string[] expectedErrors)
    {
        // arrange
        var sources = CreateSources(map, "SummaryInput");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(expectedErrors, (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Fact]
    public void Compose_Should_PreserveIndependentErrors_When_ProjectedBranchesReadBareDetails()
    {
        // arrange
        var sources = CreateSources(
            "{ count: addresses[{ c: details ?? details }]->size(), zip: address }",
            "SummaryInput");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(
            [
                "The field 'details' returns a composite type and must have subselections.",
                "The field 'address' returns a composite type and must have subselections."
            ],
            (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Theory]
    [InlineData("{ count: addresses[zip]->size(), zip: addresses[active]->first() }")]
    [InlineData("{ codes: addresses[zip]->filter(z => z->eq(z)), zip: addresses[active]->first() }")]
    [InlineData("{ codes: addresses[zip | tags->last()]->filter(z => z->eq(z)), zip: addresses[active]->first() }")]
    public void Compose_Should_RestoreDestinationType_When_ProjectionIsFollowedByAnInputField(string map)
    {
        // arrange
        var sources = CreateSources(map, "SummaryInput");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(
            ["The field 'active' is of type 'Boolean!' instead of the expected input type 'String!'."],
            (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Theory]
    [InlineData("{ count: addresses->filter(a => a.active)[zip]->size(), zip: missing }")]
    [InlineData("{ count: addresses[zip | optionalZip]->filter(z => z->eq(z))->size(), zip: missing }")]
    public void Compose_Should_RestoreOutputScope_When_FilterProjectionIsFollowedByAnInputField(string map)
    {
        // arrange
        var sources = CreateSources(map, "SummaryInput");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log, e => e.Code == LogEntryCodes.RequireInvalidFields);
        Assert.Equal(
            ["The field 'missing' does not exist on the type 'User'."],
            (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Fact]
    public void Compose_Should_RejectFunction_When_ListProjectionIsInLookupMap()
    {
        // arrange
        var source = new SourceSchemaText("A", """
            type Query {
                user: User
                userByZip(zip: String! @is(field: "addresses[zip]->first()")): User @lookup @internal
            }
            type User { addresses: [Address!]! }
            type Address { zip: String! }
            """);

        // act
        var (result, log) = ComposeSourceSchemas([source]);

        // assert
        Assert.False(result.IsSuccess);
        Assert.Equal(
            "'first()' is not allowed in @is (A, Query.userByZip(zip:), 1:17): a lookup map cannot call functions.",
            Assert.Single(log).Message);
    }

    [Fact]
    public void Compose_Should_PreserveLambdaDependencies_When_FilteringThenCountingAddresses()
    {
        // arrange
        var sources = CreateSources("addresses->filter(a => a.active->eq(a.enabled))->size()", "Int");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.True(result.IsSuccess, string.Join("\n", log));
        var user = (MutableObjectTypeDefinition)result.Value.Types["User"];
        var requires = Assert.Single(user.Fields["summary"].Directives["fusion__requires"]);
        var dependencies = Assert.IsType<StringValueNode>(requires.Arguments["requirements"]).Value;
        Utf8GraphQLParser.Parse($"{{ {dependencies} }}").ToString(indented: false).MatchInlineSnapshot("""
            { addresses { enabled active } }
            """);
    }

    [Fact]
    public void Compose_Should_ReportInvalidFields_When_UsingTheSeparateCallPathContinuation()
    {
        // arrange
        var sources = CreateSources("addresses->first().zip", "String");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(
            ["The field 'zip' does not exist on the type 'User'."],
            (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    private static SourceSchemaText[] CreateSources(string map, string argumentType)
        =>
        [
            new("A", """
                type Query { user: User }
                type User @key(fields: "id") {
                    id: ID!
                    addresses: [Address!]!
                    address: Address!
                    codes: [String!]!
                    rank: Int!
                }
                type Address {
                    zip: String!
                    optionalZip: String
                    active: Boolean!
                    enabled: Boolean!
                    contacts(limit: Int): [Contact!]!
                    alternate: Address
                    tags: [String!]!
                    details: Details!
                }
                type Details { tags: [String!]! codes: [String!]! }
                type Contact { zip: String! name: String! }
                """),
            new("B", $$"""
                type Query { userById(id: ID!): User @lookup @internal }
                type User @key(fields: "id") {
                    id: ID!
                    localAddresses: [LocalAddress!]!
                    summary(zip: {{argumentType}} @require(field: {{new StringValueNode(map)}})): String
                }
                type LocalAddress { zip: String! }
                input SummaryInput { count: Int zip: String! codes: [String!] }
                """)
        ];
}
