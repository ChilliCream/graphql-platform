using System.Collections.Immutable;
using System.Text.Json;
using HotChocolate.Fusion.ApolloConnect.Mapping;
using HotChocolate.Fusion.Comparers;
using HotChocolate.Fusion.Connectors;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Logging;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.ApolloConnect;

public sealed class ApolloMappingConverterTests
{
    private const string Root = "$(true)->fusion__apollo_root()";
    private const string Id = Root + "->fusion__apollo_prop(\"id\")";
    private const string Group = Root + "->fusion__apollo_group()";
    private const string Ungroup = "->fusion__apollo_ungroup()";
    private const string ReadQuoted = "{ id: " + Root + "->fusion__apollo_prop(\"user-id\") }";
    private const string Merge = "$(true)->fusion__apollo_merge(";
    private const string SpreadKey = "$(true)->fusion__apollo_spread_key(";
    private const string Guard = Root + "->fusion__apollo_spread_guard(";
    private const string Details = Root + "->fusion__apollo_prop(\"details\")";
    private const string FirstSpreadId = SpreadKey + "0, \"id\")";
    private const string Info = Root + "->fusion__apollo_prop(\"info\")->fusion__apollo_project(x => "
        + Group + "[{ value: { unrelated: " + Root + "->fusion__apollo_prop(\"unrelated\") } }]" + Ungroup + ")";
    private const string DetailsMapping = Guard + Details + ").{ id: " + Merge + Id + ", " + FirstSpreadId + ") }";
    private const string InfoMapping = Guard + Info + ").{ id: " + Id
        + ", unrelated: " + SpreadKey + "0, \"unrelated\") }";
    private const string LiteralSpread = Group + "[{ value: { name: $(\"N\"), id: $(1) } }]" + Ungroup;
    private const string DuplicateId = Merge + Root + "->fusion__apollo_prop(\"first\"), "
        + Root + "->fusion__apollo_prop(\"second\"))";

    [Theory]
    [InlineData("id", "{ id: " + Id + " }")]
    [InlineData("id, # ignored\n name,", "{ id: " + Id + ", name: " + Root + "->fusion__apollo_prop(\"name\") }")]
    [InlineData("# empty", "{  }")]
    [InlineData("$.id", Id)]
    [InlineData("@.id", Id)]
    [InlineData("$(id)", Id)]
    [InlineData("{ $.id }", Id)]
    [InlineData("$.\n id\n .value", Id + "->fusion__apollo_prop(\"value\")")]
    [InlineData("$.id?.name?", Root + "->fusion__apollo_prop(\"id\", true)->fusion__optional()"
        + "->fusion__apollo_prop(\"name\", true)->fusion__optional()")]
    [InlineData("id?", "{ id: " + Root + "->fusion__apollo_prop(\"id\", true)->fusion__optional() }")]
    [InlineData("1.5.kind", "$(1.5)->fusion__apollo_prop(\"kind\")")]
    [InlineData("id: $.'user-id'", ReadQuoted)]
    [InlineData("id: 'user-id'", "{ id: $(\"user-id\") }")]
    [InlineData("'id': 'north'", "{ id: $(\"north\") }")]
    [InlineData("ok: true enabled: false", "{ ok: $(true), enabled: $(false) }")]
    [InlineData("[true, false, null, - 01.2, .5, 'north']", "$([true, false, null, -1.2, 0.5, \"north\"])")]
    [InlineData("'north\\n\\\"west'", "$(\"north\\n\\\"west\")")]
    [InlineData("{ id: 1, meta: { code: 'N' } }", "{ id: $(1), meta: " + Root
        + "->fusion__apollo_project(x => " + Group + "[{ value: { code: $(\"N\") } }]" + Ungroup + ") }")]
    [InlineData("[1, $.id, [false, null]]", "$(true)->fusion__apollo_array($(1), " + Id + ", $([false, null]))")]
    [InlineData("$.id ?? null ?? 3", Id + " ?? $(null) ?? $(3)")]
    [InlineData("id: $.id ?! null ?! 3", "{ id: " + Id + " | $(null) | $(3) }")]
    [InlineData("$($.id ?! 1) ?? 2", Group + "[{ value: " + Id + " | $(1) }]" + Ungroup + " ?? $(2)")]
    [InlineData("$($.id ?? 1).label", Group + "[{ value: " + Id + " ?? $(1) }]" + Ungroup
        + "->fusion__apollo_prop(\"label\")")]
    [InlineData("$.id->first->last()->add(2, 3)", Id
        + "->fusion__apollo_first()->fusion__apollo_last($(true)->fusion__apollo_parenthesized())"
        + "->fusion__apollo_add(2, 3)")]
    [InlineData("$.id->add", Id + "->fusion__apollo_add($(true)->fusion__apollo_bare())")]
    [InlineData("$.id->map(@.label)", Id + "->fusion__apollo_map(x => x->fusion__apollo_prop(\"label\"))")]
    [InlineData("$.id->map(@.label ?? $.id)", Id + "->fusion__apollo_map(x => " + Group
        + "[{ value: x->fusion__apollo_prop(\"label\") ?? " + Id + " }]" + Ungroup + ")")]
    [InlineData("$.id->map({ label: @.label })", Id + "->fusion__apollo_map(x => " + Group
        + "[{ value: { label: x->fusion__apollo_prop(\"label\") } }]" + Ungroup + ")")]
    [InlineData("$.id->as($item)->echo($item.label)", Id
        + "->fusion__apollo_as(x => x->fusion__apollo_echo(x1 => x->fusion__apollo_prop(\"label\")))")]
    [InlineData("$.id->match(['north', @.label], [@, 'other'])", Id
        + "->fusion__apollo_match([\"north\", x => x->fusion__apollo_prop(\"label\")], [x1 => x1, \"other\"])")]
    [InlineData("$.id->as($v, @.label)->echo($v)", Id
        + "->fusion__apollo_as(x1 => x1->fusion__apollo_as(x2 => x2->fusion__apollo_prop(\"label\"), "
        + "x => x1->fusion__apollo_echo(x3 => x), x4 => $(true)->fusion__apollo_variable(\"$v\")))")]
    [InlineData("...$.id", Guard + Id + ").{  }")]
    [InlineData("id ...$.details id: 2",
        Guard + Details + ").{ id: " + Merge + Id + ", " + FirstSpreadId + ", $(2)) }")]
    [InlineData("id $.info { unrelated }", InfoMapping)]
    [InlineData("id ...$.details ...$.branch { ...$.inner { id } }", Guard + Details + ", " + Root
        + "->fusion__apollo_prop(\"branch\")->fusion__apollo_project(x1 => " + Group + "[{ value: "
        + Guard + Root + "->fusion__apollo_prop(\"inner\")->fusion__apollo_project(x => " + Group
        + "[{ value: { id: " + Id + " } }]" + Ungroup + ")).{ id: " + FirstSpreadId + " } }]" + Ungroup
        + ")).{ id: " + Merge + Id + ", " + FirstSpreadId + ", " + SpreadKey + "1, \"id\")) }")]
    [InlineData("...$({ name: 'N', id: 1 }) id: 2", Guard + LiteralSpread + ").{ name: " + SpreadKey
        + "0, \"name\"), id: " + Merge + SpreadKey + "0, \"id\"), $(2)) }")]
    [InlineData("bestFriend: $({ id: 1 }) bestFriend: $({ unrelated: 'U' })", "{ bestFriend: " + Merge + Group
        + "[{ value: { id: $(1) } }]" + Ungroup + ", " + Group
        + "[{ value: { unrelated: $(\"U\") } }]" + Ungroup + ") }")]
    [InlineData("id: 'id'", "{ id: " + Id + " }", "V02")]
    [InlineData("$(id ?? 2)", Id + " ?? $(2)", "V03")]
    [InlineData("$({ id: 1, name: 'N' })", "{ id: $(1), name: $(\"N\") }", "V02")]
    public void Convert_Should_ProduceParsableNativeText(string source, string snapshot, string version = "V04")
    {
        // arrange
        var log = new CompositionLog();
        var document = ApolloMappingParser.Parse(source, Enum.Parse<ConnectVersion>(version));

        // act
        var native = ApolloMappingConverter.Convert(document, new Dictionary<string, IValueSelectionNode>(),
            source, null, log);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
        Assert.True(log.IsEmpty);
    }

    [Theory]
    [InlineData("User", "$.user { id: $.'user-id' }", Root
        + "->fusion__apollo_prop(\"user\")->fusion__apollo_as_object()." + ReadQuoted)]
    [InlineData("[User!]!", "$.users { id: $.'user-id' }", Root
        + "->fusion__apollo_prop(\"users\")->fusion__apollo_as_list()[" + ReadQuoted + "]")]
    [InlineData("User", "id bestFriend: $.user { id }", "{ id: " + Id + ", bestFriend: " + Root
        + "->fusion__apollo_prop(\"user\")->fusion__apollo_as_object().{ id: " + Id + " } }")]
    [InlineData("User", "friends { id }", "{ friends: " + Root
        + "->fusion__apollo_prop(\"friends\")->fusion__apollo_as_list()[{ id: " + Id + " }] }")]
    [InlineData("User", "id ...$.details", DetailsMapping)]
    [InlineData("[User!]!", "id ...$.details", "[" + DetailsMapping + "]")]
    [InlineData("User", "id $.info { unrelated }", InfoMapping)]
    [InlineData("[User!]!", "id $.info { unrelated }", "[" + InfoMapping + "]")]
    [InlineData("User", "bestFriend: $.user { id ...$.details }", "{ bestFriend: " + Root
        + "->fusion__apollo_prop(\"user\")->fusion__apollo_as_object()->fusion__apollo_spread_guard(" + Details
        + ").{ id: " + Merge + Id + ", " + FirstSpreadId + ") } }")]
    [InlineData("User", "bestFriend: { id }", "{ bestFriend: " + Root
        + "->fusion__apollo_as_object().{ id: " + Id + " } }")]
    public void Convert_Should_ProduceParsableNativeText_When_TargetTypeDeterminesProjection(
        string returnType,
        string source,
        string snapshot)
    {
        // arrange
        var log = new CompositionLog();
        var schema = ParseSchema(returnType, "{ id }", log);
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, new Dictionary<string, IValueSelectionNode>(),
            source, GetUserType(schema), log);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Convert_Should_UseLongestBinding_When_MappingReferencesExternalVariables()
    {
        // arrange
        const string source = "$args.order.'sku-code'.code ?? $args.backup ?? $request.headers.'x-id'";
        var bindings = new Dictionary<string, IValueSelectionNode>
        {
            ["$args"] = FieldSelectionMapParser.Parse("$context.args"),
            ["$args.order"] = FieldSelectionMapParser.Parse("$context.order"),
            ["$args.order.\"sku-code\""] = FieldSelectionMapParser.Parse("$context.sku"),
            ["$request.headers.\"x-id\""] = FieldSelectionMapParser.Parse("$context.requestId")
        };
        var log = new CompositionLog();
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, bindings, source, null, log);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(
            "$context.sku->fusion__apollo_prop(\"code\") ?? $context.args->fusion__apollo_prop(\"backup\")"
            + " ?? $context.requestId");
        Assert.True(log.IsEmpty);
    }

    [Theory]
    [InlineData("$.id->echo($args.label)", Id + "->fusion__apollo_echo(x => " + Group
        + "[{ value: label.value }]" + Ungroup + ")")]
    [InlineData("[$args.label]", "$(true)->fusion__apollo_array(" + Group + "[{ value: label.value }]" + Ungroup + ")")]
    public void Convert_Should_PreserveRelativeBinding_When_UsedInAFunctionArgument(string source, string snapshot)
    {
        // arrange
        var bindings = new Dictionary<string, IValueSelectionNode>
        {
            ["$args.label"] = FieldSelectionMapParser.Parse("label.value")
        };
        var log = new CompositionLog();
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, bindings, source, null, log);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
        Assert.True(log.IsEmpty);
    }

    [Theory]
    [InlineData("$args.items", "[[{ id }]]", "[[{ id }]]")]
    [InlineData("$args.items", "[{ id }] ?? items[id]", "[{ id }] ?? items[id]")]
    [InlineData("items: $args.items", "[{ id }]", "{ items: " + Root + "[{ id }] }")]
    [InlineData("items: $args.items", "[[{ id }]]", "{ items: " + Root + "[[{ id }]] }")]
    [InlineData("items: $args.items", "[{ id }] ?? items[id]", "{ items: " + Root + "[{ id }] ?? items[id] }")]
    [InlineData("items: $args.items", "items[id] | [id]", "{ items: items[id] | " + Root + "[id] }")]
    [InlineData("$args.items->size", "[{ id }]", Root + "[{ id }]->fusion__apollo_size()")]
    [InlineData("$.id->echo($args.items)", "[{ id }]", Id + "->fusion__apollo_echo(x => " + Root + "[{ id }])")]
    [InlineData("$.id->echo($args.items)", "[{ id }] ?? items[id]", Id + "->fusion__apollo_echo(x => " + Group
        + "[{ value: " + Root + "[{ id }] ?? items[id] }]" + Ungroup + ")")]
    [InlineData("$.id->echo($args.items)", "items[id] | [id]", Id + "->fusion__apollo_echo(x => " + Group
        + "[{ value: items[id] | " + Root + "[id] }]" + Ungroup + ")")]
    [InlineData("[$args.items]", "[{ id }]", "$(true)->fusion__apollo_array(" + Root + "[{ id }])")]
    [InlineData("[$args.items]", "[{ id }] ?? items[id]", "$(true)->fusion__apollo_array(" + Group
        + "[{ value: " + Root + "[{ id }] ?? items[id] }]" + Ungroup + ")")]
    [InlineData("[$args.items]", "items[id] | [id]", "$(true)->fusion__apollo_array(" + Group
        + "[{ value: items[id] | " + Root + "[id] }]" + Ungroup + ")")]
    public void Convert_Should_PreserveListProjection_When_SubstitutingBinding(
        string source,
        string binding,
        string snapshot)
    {
        // arrange
        var bindings = new Dictionary<string, IValueSelectionNode>
        {
            ["$args.items"] = FieldSelectionMapParser.Parse(binding)
        };
        var log = new CompositionLog();
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, bindings, source, null, log);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
        Assert.True(log.IsEmpty);
    }

    [Theory]
    [InlineData("id: 1, nested: $({ \"sold-to\": 1 })", "quoted output key",
        "{ id: $(1), nested: $(\"eyAic29sZC10byI6IDEgfQ==\")->fusion__apollo_encoded(\"v0.4\") }")]
    [InlineData("$.item->as(1)", "invalid as binding",
        "$(\"JC5pdGVtLT5hcygxKQ==\")->fusion__apollo_encoded(\"v0.4\")")]
    public void Convert_Should_LogWarning_When_ConstructUsesEncodedFallback(
        string source,
        string construct,
        string snapshot)
    {
        // arrange
        var log = new CompositionLog();
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, new Dictionary<string, IValueSelectionNode>(),
            source, null, log);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
        var entry = Assert.Single(log);
        Assert.Equal(LogSeverity.Warning, entry.Severity);
        Assert.Equal("APOLLO_MAPPING_ENCODED", entry.Code);
        Assert.Equal($"Apollo mapping uses an encoded fallback for {construct}.", entry.Message);
    }

    [Theory]
    [InlineData("User", ReadQuoted)]
    [InlineData("[User!]!", "[" + ReadQuoted + "]")]
    public void Convert_Should_PreserveProvidedFields_When_SelectionReadsQuotedKey(string returnType, string snapshot)
    {
        // arrange
        const string source = "id: $.'user-id'";
        var log = new CompositionLog();
        var type = GetUserType(ParseSchema(returnType, "{ id }", log));
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);
        var native = ApolloMappingConverter.Convert(document, new Dictionary<string, IValueSelectionNode>(),
            source, type, log);
        var schema = ParseSchema(returnType, native, log);
        var schemas = ImmutableSortedSet.Create(new SchemaByNameComparer<MutableSchemaDefinition>(), schema);
        new SourceSchemaPreprocessor(schema, schemas, log).Preprocess();

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, log);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
        Assert.True(result.IsSuccess);
        var user = Assert.Single(result.Value).Types["User"];
        Assert.Equal(["id"], ((IEnumerable<MutableOutputFieldDefinition>)((MutableObjectTypeDefinition)user).Fields)
            .Select(field => field.Name));
    }

    [Theory]
    [InlineData("User", "id: $.first id: $.second", "{ id: " + DuplicateId + " }", "id")]
    [InlineData("[User!]!", "id: $.first id: $.second", "[{ id: " + DuplicateId + " }]", "id")]
    public void Convert_Should_PreserveProvidedFields_When_SelectionMergesEntries(
        string returnType,
        string source,
        string snapshot,
        string providedFields)
    {
        // arrange
        var log = new CompositionLog();
        var type = GetUserType(ParseSchema(returnType, "{ id }", log));
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, new Dictionary<string, IValueSelectionNode>(),
            source, type, log);
        var schema = ParseSchema(returnType, native, log);
        var schemas = ImmutableSortedSet.Create(new SchemaByNameComparer<MutableSchemaDefinition>(), schema);
        new SourceSchemaPreprocessor(schema, schemas, log).Preprocess();
        var result = ConnectorSchemaSplitter.Split(schemas, log);

        // assert
        Assert.True(result.IsSuccess);
        var user = (MutableObjectTypeDefinition)Assert.Single(result.Value).Types["User"];
        Assert.Equal(providedFields.Split(','), ((IEnumerable<MutableOutputFieldDefinition>)user.Fields)
            .Select(field => field.Name));
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void Convert_Should_KeepNativeTextBounded_When_StaticSpreadsAreNested(int depth)
    {
        // arrange
        var source = "id name code";
        for (var i = 0; i < depth; i++)
        {
            source = "...$.branch { " + source + " }";
        }

        source = "id ...$.fallback " + source;
        var log = new CompositionLog();
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, new Dictionary<string, IValueSelectionNode>(),
            source, null, log);

        // assert
        AssertRoundTrip(native);
        Assert.InRange(native.Length, 1, 500 * (depth + 1));
        Assert.True(log.IsEmpty);
    }

    private static void AssertRoundTrip(string native)
        => Assert.Equal(native, FieldSelectionMapParser.Parse(native).ToString(indented: false));

    private static IType GetUserType(MutableSchemaDefinition schema)
        => ((MutableObjectTypeDefinition)schema.Types["Query"]).Fields["user"].Type;

    private static MutableSchemaDefinition ParseSchema(string returnType, string mapping, CompositionLog log)
        => new SourceSchemaParser(
            new SourceSchemaText(
                "crm",
                $$"""
                type Query {
                    user: {{returnType}} @http(route: "/users", selection: {{JsonSerializer.Serialize(mapping)}})
                }

                type User {
                    id: ID
                    bestFriend: User
                    friends: [User!]
                    unrelated: String
                }
                """),
            log).Parse().Value;
}
