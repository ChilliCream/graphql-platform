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
    [Theory]
    [InlineData("id", """{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }""")]
    [InlineData("id, # ignored\n name,",
        """
        { id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id"), name: $(true)->fusion__apollo_root()->fusion__apollo_prop("name") }
        """)]
    [InlineData("# empty", """{  }""")]
    [InlineData("$.id", """$(true)->fusion__apollo_root()->fusion__apollo_prop("id")""")]
    [InlineData("@.id", """$(true)->fusion__apollo_root()->fusion__apollo_prop("id")""")]
    [InlineData("$(id)", """$(true)->fusion__apollo_root()->fusion__apollo_prop("id")""")]
    [InlineData("{ $.id }", """$(true)->fusion__apollo_root()->fusion__apollo_prop("id")""")]
    [InlineData("$.\n id\n .value",
        """$(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_prop("value")""")]
    [InlineData("$.id?.name?",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id", true)->fusion__optional()->fusion__apollo_prop("name", true)->fusion__optional()
        """)]
    [InlineData("id?",
        """{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id", true)->fusion__optional() }""")]
    [InlineData("1.5.kind", """$(1.5)->fusion__apollo_prop("kind")""")]
    [InlineData("id: $.'user-id'", """{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("user-id") }""")]
    [InlineData("id: 'user-id'", """{ id: $("user-id") }""")]
    [InlineData("'id': 'north'", """{ id: $("north") }""")]
    [InlineData("ok: true enabled: false", """{ ok: $(true), enabled: $(false) }""")]
    [InlineData("[true, false, null, - 01.2, .5, 'north']", """$([true, false, null, -1.2, 0.5, "north"])""")]
    [InlineData("'north\\n\\\"west'", """$("north\n\"west")""")]
    [InlineData("{ id: 1, meta: { code: 'N' } }",
        """
        { id: $(1), meta: $(true)->fusion__apollo_root()->fusion__apollo_project(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { code: $("N") } }]->fusion__apollo_ungroup()) }
        """)]
    [InlineData("[1, $.id, [false, null]]",
        """
        $(true)->fusion__apollo_array($(1), $(true)->fusion__apollo_root()->fusion__apollo_prop("id"), $([false, null]))
        """)]
    [InlineData("$.id ?? null ?? 3",
        """$(true)->fusion__apollo_coalesce($(true)->fusion__apollo_root()->fusion__apollo_prop("id"), $(null), $(3))""")]
    [InlineData("id: $.id ?! null ?! 3",
        """{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") | $(null) | $(3) }""")]
    [InlineData("$($.id ?! 1) ?? 2",
        """
        $(true)->fusion__apollo_coalesce($(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") | $(1) }]->fusion__apollo_ungroup(), $(2))
        """)]
    [InlineData("$($.id ?? 1).label",
        """
        $(true)->fusion__apollo_coalesce($(true)->fusion__apollo_root()->fusion__apollo_prop("id"), $(1))->fusion__apollo_prop("label")
        """)]
    [InlineData("$.id->first->last()->add(2, 3)",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_first()->fusion__apollo_last($(true)->fusion__apollo_parenthesized())->fusion__apollo_add(2, 3)
        """)]
    [InlineData("$.id->add",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_add($(true)->fusion__apollo_bare())
        """)]
    [InlineData("$.id->map(@.label)",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_map(x => x->fusion__apollo_prop("label"))
        """)]
    [InlineData("$.id->map(@.label ?? $.id)",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_map(x => $(true)->fusion__apollo_coalesce(x->fusion__apollo_prop("label"), $(true)->fusion__apollo_root()->fusion__apollo_prop("id")))
        """)]
    [InlineData("$.id->map({ label: @.label })",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_map(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { label: x->fusion__apollo_prop("label") } }]->fusion__apollo_ungroup())
        """)]
    [InlineData("$.id->as($item)->echo($item.label)",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_as(x => x->fusion__apollo_echo(x1 => x->fusion__apollo_prop("label")))
        """)]
    [InlineData("$.id->match(['north', @.label], [@, 'other'])",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_match(["north", x => x->fusion__apollo_prop("label")], [x1 => x1, "other"])
        """)]
    [InlineData("$.id->as($v, @.label)->echo($v)",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_as(x1 => x1->fusion__apollo_as(x2 => x2->fusion__apollo_prop("label"), x => x1->fusion__apollo_echo(x3 => x), x4 => $(true)->fusion__apollo_variable("$v")))
        """)]
    [InlineData("...$.id",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("id"), $([])])
        """)]
    [InlineData("id ...$.details id: 2",
        """
        $({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("details"), $([])], { id: $(2) })
        """)]
    [InlineData("id $.info { unrelated }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_prop("info")->fusion__apollo_project(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { unrelated: $(true)->fusion__apollo_root()->fusion__apollo_prop("unrelated") } }]->fusion__apollo_ungroup())).{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id"), unrelated: $(true)->fusion__apollo_spread_key(0, "unrelated") }
        """)]
    [InlineData("id ...$.details ...$.branch { ...$.inner { id } }",
        """
        $({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("details"), $([])], [$(true)->fusion__apollo_root()->fusion__apollo_prop("branch")->fusion__apollo_project(x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_prop("inner")->fusion__apollo_project(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") } }]->fusion__apollo_ungroup())).{ id: $(true)->fusion__apollo_spread_key(0, "id") } }]->fusion__apollo_ungroup()), $(["id"])])
        """)]
    [InlineData("...$({ name: 'N', id: 1 }) id: 2",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { name: $("N"), id: $(1) } }]->fusion__apollo_ungroup()).{ name: $(true)->fusion__apollo_spread_key(0, "name"), id: $(true)->fusion__apollo_merge($(true)->fusion__apollo_spread_key(0, "id"), $(2)) }
        """)]
    [InlineData("bestFriend: $({ id: 1 }) bestFriend: $({ unrelated: 'U' })",
        """
        { bestFriend: $(true)->fusion__apollo_merge($(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1) } }]->fusion__apollo_ungroup(), $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { unrelated: $("U") } }]->fusion__apollo_ungroup()) }
        """)]
    [InlineData("id: 'id'", """{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }""", "V02")]
    [InlineData("$(id ?? 2)", """$(true)->fusion__apollo_coalesce($(true)->fusion__apollo_root()->fusion__apollo_prop("id"), $(2))""", "V03")]
    [InlineData("$({ id: 1, name: 'N' })", """{ id: $(1), name: $("N") }""", "V02")]
    public void Convert_Should_ProduceParsableNativeText(string source, string snapshot, string version = "V04")
    {
        // arrange
        var document = ApolloMappingParser.Parse(source, Enum.Parse<ConnectVersion>(version));

        // act
        var native = ApolloMappingConverter.Convert(document, new Dictionary<string, IValueSelectionNode>(),
            source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Fact]
    public void Convert_Should_PreserveFinalNull_When_ApolloCoalescesNulls()
    {
        // arrange
        const string source = "{ sample: null ?? null }";
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(
            """{ sample: $(true)->fusion__apollo_coalesce($(null), $(null)) }""");
    }

    [Theory]
    // With absent missing, Apollo inserts land first; with absent present, it inserts sky first.
    [InlineData("{ sky: $.absent?, land: 1, sky: 2 }",
        """
        $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("absent", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) })
        """)]
    // Consecutive contributions keep sky before land with either input.
    [InlineData("{ sky: $.absent?, sky: 2, land: 1 }",
        """
        { sky: $(true)->fusion__apollo_merge($(true)->fusion__apollo_root()->fusion__apollo_prop("absent", true)->fusion__optional(), $(2)), land: $(1) }
        """)]
    // The first sky is always present, so it fixes the position with either input.
    [InlineData("{ sky: 2, land: 1, sky: $.absent? }",
        """
        { sky: $(true)->fusion__apollo_merge($(2), $(true)->fusion__apollo_root()->fusion__apollo_prop("absent", true)->fusion__optional()), land: $(1) }
        """)]
    [InlineData("{ sky: null, land: 1, sky: $.absent? }",
        """
        { sky: $(true)->fusion__apollo_merge($(null), $(true)->fusion__apollo_root()->fusion__apollo_prop("absent", true)->fusion__optional()), land: $(1) }
        """)]
    // A spread with runtime keys can insert land before sky when its operand holds both.
    [InlineData("{ ...$.details, sky: 1, land: 2 }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("details"), $([])], { sky: $(1) }, { land: $(2) })
        """)]
    [InlineData("{ sky: $.a?, ...$.details, land: 1 }",
        """
        $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a", true)->fusion__optional() }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("details"), $([])], { land: $(1) })
        """)]
    [InlineData("{ sky: $.a?, land: $.b?, ...$.d }",
        """
        $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a", true)->fusion__optional() }, { land: $(true)->fusion__apollo_root()->fusion__apollo_prop("b", true)->fusion__optional() }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("d"), $([])])
        """)]
    [InlineData("{ ...$.d { ...$.e }, sky: 1, land: 2 }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__apollo_project(x => $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("e"), $([])])), $([])], { sky: $(1) }, { land: $(2) })
        """)]
    // With a missing, a spread holding sky inserts it after land.
    [InlineData("{ sky: $.a?, land: 1, ...$.d }",
        """
        $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a", true)->fusion__optional() }, { land: $(1) }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("d"), $([])])
        """)]
    // A spread with runtime keys takes the ordered fold even when it cannot move a key.
    [InlineData("{ sky: 1, ...$.d, land: 2 }",
        """
        $({})->fusion__apollo_merge({ sky: $(1) }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("d"), $([])], { land: $(2) })
        """)]
    [InlineData("{ sky: 1, land: 2, ...$.d }",
        """
        $({})->fusion__apollo_merge({ sky: $(1) }, { land: $(2) }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("d"), $([])])
        """)]
    [InlineData("{ ...$.d, sky: 1 }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("d"), $([])], { sky: $(1) })
        """)]
    // The spread's own ordered selection keeps the enclosing object ordered behind a binding.
    [InlineData("{ ...$.d->as($v) { sky: $.a?, land: 1, sky: 2 } }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__apollo_as(x => x->fusion__apollo_project(x1 => $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) }))), $(["sky", "land"])])
        """)]
    // The anonymous path selection has runtime keys, so it takes the ordered fold.
    [InlineData("{ ...$.d->echo({ sky: $.x?, land: 1, sky: 2 }) { $.x } }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__apollo_echo(x => $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("x", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) }))->fusion__apollo_project(x1 => $(true)->fusion__apollo_root()->fusion__apollo_prop("x")), $([])])
        """)]
    // An ordered object behind a grouped anonymous path orders the enclosing object.
    [InlineData("{ ...$.d { $({ sky: $.a?, land: 1, sky: 2 }) }, id: 1 }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__apollo_project(x => $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) })), $(["sky", "land"])], { id: $(1) })
        """)]
    public void Convert_Should_PreserveContributionOrder_When_ObjectKeysRepeat(
        string source,
        string snapshot)
    {
        // arrange
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Fact]
    public void Convert_Should_KeepPerKeySpelling_When_QuotedKeySelectionFollowsOrderedObject()
    {
        // arrange
        const string source = "{ ...$.d->echo({ sky: $.x?, land: 1, sky: 2 }) { 'q k': 1 } }";
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, null);

        // assert
        AssertRoundTrip(native);
        Assert.Equal(
            """
            $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__apollo_echo(x => $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("x", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) }))->fusion__apollo_project(x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { 'q k': $(1) } }]->fusion__apollo_ungroup())).{ 'q k': $(true)->fusion__apollo_spread_key(0, "q k") }
            """,
            native);
    }

    [Theory]
    // The spread of a path adds every key of its object, not only the keys the mapping names.
    [InlineData("{ sky: 1, ...$.d }",
        """
        $({})->fusion__apollo_merge({ sky: $(1) }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("d"), $([])])
        """)]
    [InlineData("{ ...$.d }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("d"), $([])])
        """)]
    [InlineData("{ sky: $.a, ...$.d }",
        """
        $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a") }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("d"), $([])])
        """)]
    public void Convert_Should_FoldSpread_When_SpreadSuppliesRuntimeKeys(string source, string snapshot)
    {
        // arrange
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Theory]
    // A spread inside a spread selection supplies keys that only the runtime object knows.
    [InlineData("{ ...$.d { ...$.e }, sky: 1 }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__apollo_project(x => $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("e"), $([])])), $([])], { sky: $(1) })
        """)]
    [InlineData("{ ...$.d { sky: 1, ...$.e } }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__apollo_project(x => $({})->fusion__apollo_merge({ sky: $(1) }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("e"), $([])])), $(["sky"])])
        """)]
    [InlineData("{ ...$.d { id ...$.e { ...$.f } } }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__apollo_project(x1 => $({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("e")->fusion__apollo_project(x => $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("f"), $([])])), $([])])), $(["id"])])
        """)]
    [InlineData("{ sky: 1, ...$.d { ...$($({ ...$.e })) } }",
        """
        $({})->fusion__apollo_merge({ sky: $(1) }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__apollo_project(x => $({})->fusion__apollo_merge([$({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("e"), $([])]), $([])])), $([])])
        """)]
    public void Convert_Should_FoldSpread_When_NestedSpreadSuppliesRuntimeKeys(string source, string snapshot)
    {
        // arrange
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Theory]
    // An optional step maps null to a missing value, so the grouped object still lists its keys.
    [InlineData("{ ...$({ sky: 1, land: 2 })? }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { sky: $(1), land: $(2) } }]->fusion__apollo_ungroup()->fusion__optional()).{ sky: $(true)->fusion__apollo_spread_key(0, "sky"), land: $(true)->fusion__apollo_spread_key(0, "land") }
        """)]
    [InlineData("{ ...$($({ sky: 1 })?)? id }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { sky: $(1) } }]->fusion__apollo_ungroup()->fusion__optional()->fusion__optional()).{ sky: $(true)->fusion__apollo_spread_key(0, "sky"), id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }
        """)]
    [InlineData("{ ...$({ sky: 1, ...$.d })? }",
        """
        $({})->fusion__apollo_merge([$({})->fusion__apollo_merge({ sky: $(1) }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("d"), $([])])->fusion__optional(), $(["sky"])])
        """)]
    [InlineData("{ ...$($.d)? sky: 1 }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__optional(), $([])], { sky: $(1) })
        """)]
    public void Convert_Should_ListStaticKeys_When_SpreadIsOptionalGroup(string source, string snapshot)
    {
        // arrange
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Theory]
    // A match that is followed by an optional step still lists the keys of its arm results.
    [InlineData("{ ...$->match(['a', { id: 1 }], ['b', { name: 2 }])? }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { name: $(2) } }]->fusion__apollo_ungroup()])->fusion__optional()).{ id: $(true)->fusion__apollo_spread_key(0, "id"), name: $(true)->fusion__apollo_spread_key(0, "name") }
        """)]
    [InlineData("{ ...$->match(['a', { id: 1 }], ['b', $.unknown])? }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_prop("unknown")])->fusion__optional(), $(["id"])])
        """)]
    [InlineData("{ ...$->match(['a', { id: 1 }])? }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1) } }]->fusion__apollo_ungroup()])->fusion__optional()).{ id: $(true)->fusion__apollo_spread_key(0, "id") }
        """)]
    [InlineData("{ ...$($->match(['a', { id: 1 }])?) sky: 1 }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1) } }]->fusion__apollo_ungroup()])->fusion__optional()).{ id: $(true)->fusion__apollo_spread_key(0, "id"), sky: $(1) }
        """)]
    public void Convert_Should_ListMatchKeys_When_OptionalStepFollowsMatch(string source, string snapshot)
    {
        // arrange
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Theory]
    // An ordered object in an argument does not make the spread result ordered.
    [InlineData("{ ...$->match([$->echo({ sky: $.x?, land: 1, sky: 2 }), { a: 1 }]), id: 1 }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match([x => $(true)->fusion__apollo_root()->fusion__apollo_echo(x1 => $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("x", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) })), x2 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { a: $(1) } }]->fusion__apollo_ungroup()])).{ a: $(true)->fusion__apollo_spread_key(0, "a"), id: $(1) }
        """)]
    [InlineData("{ ...$->match(['a', { a: 1 }])->echo({ sky: $.x?, land: 1, sky: 2 }) { b } }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { a: $(1) } }]->fusion__apollo_ungroup()])->fusion__apollo_echo(x1 => $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("x", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) }))->fusion__apollo_project(x2 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { b: $(true)->fusion__apollo_root()->fusion__apollo_prop("b") } }]->fusion__apollo_ungroup())).{ b: $(true)->fusion__apollo_spread_key(0, "b") }
        """)]
    [InlineData("{ ...$.d->as($v, { sky: $.x?, land: 1, sky: 2 }) { id }, id: 1 }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__apollo_as(x1 => x1->fusion__apollo_as(x2 => $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("x", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) }), x => x1->fusion__apollo_project(x3 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") } }]->fusion__apollo_ungroup()), x4 => $(true)->fusion__apollo_variable("$v")))).{ id: $(true)->fusion__apollo_merge($(true)->fusion__apollo_spread_key(0, "id"), $(1)) }
        """)]
    public void Convert_Should_KeepPerKeySpelling_When_ArgumentObjectIsNotTheSpreadResult(string source, string snapshot)
    {
        // arrange
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Theory]
    [InlineData("User", "$.user { id: $.'user-id' }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("user")->fusion__apollo_as_object().{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("user-id") }
        """)]
    [InlineData("[User!]!", "$.users { id: $.'user-id' }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("users")->fusion__apollo_as_list()[{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("user-id") }]
        """)]
    [InlineData("User", "id bestFriend: $.user { id }",
        """
        { id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id"), bestFriend: $(true)->fusion__apollo_root()->fusion__apollo_prop("user")->fusion__apollo_as_object().{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") } }
        """)]
    [InlineData("User", "friends { id }",
        """
        { friends: $(true)->fusion__apollo_root()->fusion__apollo_prop("friends")->fusion__apollo_as_list()[{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }] }
        """)]
    [InlineData("User", "id ...$.details",
        """
        $({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("details"), $([])])
        """)]
    [InlineData("[User!]!", "id ...$.details",
        """
        [$({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("details"), $([])])]
        """)]
    [InlineData("User", "id $.info { unrelated }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_prop("info")->fusion__apollo_project(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { unrelated: $(true)->fusion__apollo_root()->fusion__apollo_prop("unrelated") } }]->fusion__apollo_ungroup())).{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id"), unrelated: $(true)->fusion__apollo_spread_key(0, "unrelated") }
        """)]
    [InlineData("[User!]!", "id $.info { unrelated }",
        """
        [$(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_prop("info")->fusion__apollo_project(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { unrelated: $(true)->fusion__apollo_root()->fusion__apollo_prop("unrelated") } }]->fusion__apollo_ungroup())).{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id"), unrelated: $(true)->fusion__apollo_spread_key(0, "unrelated") }]
        """)]
    [InlineData("User", "bestFriend: $.user { id ...$.details }",
        """
        { bestFriend: $(true)->fusion__apollo_root()->fusion__apollo_prop("user")->fusion__apollo_as_object()->fusion__apollo_project(x => $({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("details"), $([])])) }
        """)]
    [InlineData("User", "bestFriend: { id }",
        """
        { bestFriend: $(true)->fusion__apollo_root()->fusion__apollo_as_object().{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") } }
        """)]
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
            source, GetUserType(schema));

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
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, bindings, source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(
            """
            $(true)->fusion__apollo_coalesce($context.sku->fusion__apollo_prop("code"), $context.args->fusion__apollo_prop("backup"), $context.requestId)
            """);
    }

    [Theory]
    [InlineData("$.id->echo($args.label)",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_echo(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: label.value }]->fusion__apollo_ungroup())
        """)]
    [InlineData("[$args.label]",
        """
        $(true)->fusion__apollo_array($(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: label.value }]->fusion__apollo_ungroup())
        """)]
    public void Convert_Should_PreserveRelativeBinding_When_UsedInAFunctionArgument(string source, string snapshot)
    {
        // arrange
        var bindings = new Dictionary<string, IValueSelectionNode>
        {
            ["$args.label"] = FieldSelectionMapParser.Parse("label.value")
        };
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, bindings, source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Theory]
    [InlineData("$args.items", "[[{ id }]]", """[[{ id }]]""")]
    [InlineData("$args.items", "[{ id }] ?? items[id]", """[{ id }] ?? items[id]""")]
    [InlineData("items: $args.items", "[{ id }]", """{ items: $(true)->fusion__apollo_root()[{ id }] }""")]
    [InlineData("items: $args.items", "[[{ id }]]", """{ items: $(true)->fusion__apollo_root()[[{ id }]] }""")]
    [InlineData("items: $args.items", "[{ id }] ?? items[id]",
        """{ items: $(true)->fusion__apollo_root()[{ id }] ?? items[id] }""")]
    [InlineData("items: $args.items", "items[id] | [id]",
        """{ items: items[id] | $(true)->fusion__apollo_root()[id] }""")]
    [InlineData("$args.items->size", "[{ id }]", """$(true)->fusion__apollo_root()[{ id }]->fusion__apollo_size()""")]
    [InlineData("$.id->echo($args.items)", "[{ id }]",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_echo(x => $(true)->fusion__apollo_root()[{ id }])
        """)]
    [InlineData("$.id->echo($args.items)", "[{ id }] ?? items[id]",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_echo(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: $(true)->fusion__apollo_root()[{ id }] ?? items[id] }]->fusion__apollo_ungroup())
        """)]
    [InlineData("$.id->echo($args.items)", "items[id] | [id]",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_prop("id")->fusion__apollo_echo(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: items[id] | $(true)->fusion__apollo_root()[id] }]->fusion__apollo_ungroup())
        """)]
    [InlineData("[$args.items]", "[{ id }]",
        """$(true)->fusion__apollo_array($(true)->fusion__apollo_root()[{ id }])""")]
    [InlineData("[$args.items]", "[{ id }] ?? items[id]",
        """
        $(true)->fusion__apollo_array($(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: $(true)->fusion__apollo_root()[{ id }] ?? items[id] }]->fusion__apollo_ungroup())
        """)]
    [InlineData("[$args.items]", "items[id] | [id]",
        """
        $(true)->fusion__apollo_array($(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: items[id] | $(true)->fusion__apollo_root()[id] }]->fusion__apollo_ungroup())
        """)]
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
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, bindings, source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Theory]
    [InlineData(
        "id: 1, nested: $({ \"\": 1 })",
        "The Apollo mapping empty output key is not supported yet.",
        1, 20)]
    [InlineData(
        "id: 1 '': $.x",
        "The Apollo mapping empty output key is not supported yet.",
        1, 7)]
    [InlineData(
        "$.item->as(1)",
        "The Apollo mapping as binding is not supported yet.",
        1, 7)]
    public void Convert_Should_RejectConstruct_When_ConverterDoesNotSupportIt(
        string source,
        string message,
        int line,
        int column)
    {
        // arrange
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var error = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingConverter.Convert(
                document, new Dictionary<string, IValueSelectionNode>(), source, null));

        // assert
        Assert.Equal(message, error.Message);
        Assert.Equal((line, column), (error.Line, error.Column));
    }

    [Theory]
    [InlineData("expression")]
    [InlineData("object member")]
    [InlineData("path head")]
    public void Convert_Should_RejectConstruct_When_NodeKindIsUnknown(string construct)
    {
        // arrange
        const string source = "$.a unknown";
        var whole = new ApolloMappingLocation(0, source.Length, 1, 1);
        var unknown = new ApolloMappingLocation(4, source.Length, 1, 5);
        var document = construct switch
        {
            "expression" => new ApolloMappingDocumentNode(
                whole, ConnectVersion.V04, new UnknownExpression(unknown), null),
            "object member" => new ApolloMappingDocumentNode(
                whole,
                ConnectVersion.V04,
                null,
                new ApolloSelectionListNode(whole, [new UnknownSelection(unknown)])),
            _ => new ApolloMappingDocumentNode(
                whole,
                ConnectVersion.V04,
                new ApolloPathNode(whole, new UnknownPathHead(unknown), [], null),
                null)
        };

        // act
        var error = Assert.Throws<ApolloMappingSyntaxException>(
            () => ApolloMappingConverter.Convert(
                document, new Dictionary<string, IValueSelectionNode>(), source, null));

        // assert
        Assert.Equal(
            $"The Apollo mapping {construct} 'unknown' is not supported yet.",
            error.Message);
        Assert.Equal((1, 5), (error.Line, error.Column));
    }

    [Theory]
    [InlineData("\"sold-to\": $args.soldTo", """{ 'sold-to': soldTo }""")]
    [InlineData(
        "id: 1, nested: $({ \"sold-to\": 1 })",
        """{ id: $(1), nested: { 'sold-to': $(1) } }""")]
    [InlineData("'it\\'s': 1, \"a\\\\b\": 2", """{ 'it\'s': $(1), 'a\\b': $(2) }""")]
    public void Convert_Should_EmitNativeQuotedKey_When_OutputKeyIsNotAName(
        string source,
        string snapshot)
    {
        // arrange
        var bindings = new Dictionary<string, IValueSelectionNode>
        {
            ["$args.soldTo"] = FieldSelectionMapParser.Parse("soldTo")
        };
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, bindings, source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Fact]
    public void Convert_Should_MarkMemberQuoted_When_OutputKeyIsNotAName()
    {
        // arrange
        const string source = "\"sold-to\": 1";
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, null);

        // assert
        var selection = Assert.IsType<ObjectValueSelectionNode>(
            FieldSelectionMapParser.Parse(native));
        var field = Assert.Single(selection.Fields);
        Assert.Equal("sold-to", field.Name.Value);
        Assert.True(field.IsNameQuoted);
    }

    [Theory]
    [InlineData(
        "a: $.x, 'q k': 2, a: 3",
        """$({})->fusion__apollo_merge({ a: $(true)->fusion__apollo_root()->fusion__apollo_prop("x") }, $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { 'q k': $(2) } }]->fusion__apollo_ungroup(), { a: $(3) })""")]
    [InlineData(
        "'q k': $.a, b: 1, 'q k': $.b",
        """$({})->fusion__apollo_merge($(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { 'q k': $(true)->fusion__apollo_root()->fusion__apollo_prop("a") } }]->fusion__apollo_ungroup(), { b: $(1) }, $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { 'q k': $(true)->fusion__apollo_root()->fusion__apollo_prop("b") } }]->fusion__apollo_ungroup())""")]
    [InlineData(
        "a: $args.soldTo \"q k\": $args.soldTo a: 1",
        """$({})->fusion__apollo_merge({ a: $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: soldTo }]->fusion__apollo_ungroup() }, $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { 'q k': soldTo } }]->fusion__apollo_ungroup(), { a: $(1) })""")]
    public void Convert_Should_GroupQuotedEntry_When_OrderedMergeHasQuotedOutputKey(
        string source,
        string snapshot)
    {
        // arrange
        var bindings = new Dictionary<string, IValueSelectionNode>
        {
            ["$args.soldTo"] = FieldSelectionMapParser.Parse("soldTo")
        };
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, bindings, source, null);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
    }

    [Theory]
    [InlineData("User", """{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("first"), 'sold-to': $(true)->fusion__apollo_root()->fusion__apollo_prop("second"), unrelated: $(true)->fusion__apollo_root()->fusion__apollo_prop("third") }""")]
    [InlineData("[User!]!", """[{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("first"), 'sold-to': $(true)->fusion__apollo_root()->fusion__apollo_prop("second"), unrelated: $(true)->fusion__apollo_root()->fusion__apollo_prop("third") }]""")]
    public void Convert_Should_PreserveProvidedFields_When_SelectionHasQuotedOutputKeys(
        string returnType,
        string snapshot)
    {
        // arrange
        const string source = "id: $.first \"sold-to\": $.second unrelated: $.third";
        var log = new CompositionLog();
        var type = GetUserType(ParseSchema(returnType, "{ id }", log));
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, type);
        var schema = ParseSchema(returnType, native, log);
        var schemas = ImmutableSortedSet.Create(
            new SchemaByNameComparer<MutableSchemaDefinition>(), schema);
        new SourceSchemaPreprocessor(schema, schemas, log).Preprocess();

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, log);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
        Assert.True(result.IsSuccess);
        var user = Assert.Single(result.Value).Types["User"];
        Assert.Equal(
            ["id", "unrelated"],
            ((IEnumerable<MutableOutputFieldDefinition>)((MutableObjectTypeDefinition)user).Fields)
                .Select(field => field.Name));
    }

    [Theory]
    [InlineData("User", """{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("user-id") }""")]
    [InlineData("[User!]!", """[{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("user-id") }]""")]
    public void Convert_Should_PreserveProvidedFields_When_SelectionReadsQuotedKey(string returnType, string snapshot)
    {
        // arrange
        const string source = "id: $.'user-id'";
        var log = new CompositionLog();
        var type = GetUserType(ParseSchema(returnType, "{ id }", log));
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);
        var native = ApolloMappingConverter.Convert(document, new Dictionary<string, IValueSelectionNode>(),
            source, type);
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
    [InlineData("User", "id: $.first id: $.second",
        """
        { id: $(true)->fusion__apollo_merge($(true)->fusion__apollo_root()->fusion__apollo_prop("first"), $(true)->fusion__apollo_root()->fusion__apollo_prop("second")) }
        """, "id")]
    [InlineData("[User!]!", "id: $.first id: $.second",
        """
        [{ id: $(true)->fusion__apollo_merge($(true)->fusion__apollo_root()->fusion__apollo_prop("first"), $(true)->fusion__apollo_root()->fusion__apollo_prop("second")) }]
        """, "id")]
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
            source, type);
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
    [InlineData("[User!]!", "id: $.absent? ...$.details unrelated: 'N' id: 2",
        """
        [$({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("absent", true)->fusion__optional() }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("details"), $([])], { unrelated: $("N") }, { id: $(2) })]
        """, new[] { "id", "unrelated" })]
    [InlineData("User", "id: $.absent? ...$.details { unrelated: 'N' } id: 2",
        """
        $({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("absent", true)->fusion__optional() }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("details")->fusion__apollo_project(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { unrelated: $("N") } }]->fusion__apollo_ungroup()), $(["unrelated"])], { id: $(2) })
        """, new[] { "id", "unrelated" })]
    public void Convert_Should_PreserveProvidedFields_When_OrderedMergeContainsSpreads(
        string returnType,
        string source,
        string snapshot,
        string[] providedFields)
    {
        // arrange
        var log = new CompositionLog();
        var type = GetUserType(ParseSchema(returnType, "{ id }", log));
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, type);
        var schema = ParseSchema(returnType, native, log);
        var schemas = ImmutableSortedSet.Create(
            new SchemaByNameComparer<MutableSchemaDefinition>(), schema);
        new SourceSchemaPreprocessor(schema, schemas, log).Preprocess();

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, log);

        // assert
        AssertRoundTrip(native);
        native.MatchInlineSnapshot(snapshot);
        Assert.True(result.IsSuccess);
        var user = (MutableObjectTypeDefinition)Assert.Single(result.Value).Types["User"];
        Assert.Equal(providedFields, ((IEnumerable<MutableOutputFieldDefinition>)user.Fields)
            .Select(field => field.Name));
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
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, new Dictionary<string, IValueSelectionNode>(),
            source, null);

        // assert
        AssertRoundTrip(native);
        Assert.InRange(native.Length, 1, 500 * (depth + 1));
    }

    [Theory]
    [InlineData("id ...$($({ $.unknown }))",
        """
        $({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }, [$(true)->fusion__apollo_root()->fusion__apollo_prop("unknown"), $([])])
        """)]
    [InlineData("...$($({ $.unknown })) id",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("unknown"), $([])], { id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") })
        """)]
    public void Convert_Should_KeepOpaqueContribution_When_GroupedSpreadIsOpaque(string source, string snapshot)
    {
        // arrange
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, new Dictionary<string, IValueSelectionNode>(),
            source, null);

        // assert
        AssertRoundTrip(native);
        Assert.Equal(snapshot, native);
    }

    [Theory]
    [InlineData("id ...$($({ $->match(['a', { unrelated: 'A' }], ['b', $.unknown]) }))",
        """
        $({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }, [$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { unrelated: $("A") } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_prop("unknown")]), $(["unrelated"])])
        """)]
    [InlineData("...$->match(['a', $({ id: 1, __typename: 'User' })], ['b', { id: 2, unrelated: 'B' }])",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1), __typename: $("User") } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(2), unrelated: $("B") } }]->fusion__apollo_ungroup()])).{ id: $(true)->fusion__apollo_spread_key(0, "id"), __typename: $(true)->fusion__apollo_spread_key(0, "__typename"), unrelated: $(true)->fusion__apollo_spread_key(0, "unrelated") }
        """)]
    [InlineData("...$($->match(['a', { id: 1, __typename: 'User' }], ['b', { id: 2, unrelated: 'B' }]))",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1), __typename: $("User") } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(2), unrelated: $("B") } }]->fusion__apollo_ungroup()])).{ id: $(true)->fusion__apollo_spread_key(0, "id"), __typename: $(true)->fusion__apollo_spread_key(0, "__typename"), unrelated: $(true)->fusion__apollo_spread_key(0, "unrelated") }
        """)]
    [InlineData("id ...$->match(['a', { unrelated: 'A' }], ['b', { $.unknown }])",
        """
        $({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }, [$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { unrelated: $("A") } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_prop("unknown")]), $(["unrelated"])])
        """)]
    [InlineData("...$->match(['a', { unrelated: 'A' }], ['b', { $.unknown }]) id",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { unrelated: $("A") } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_prop("unknown")]), $(["unrelated"])], { id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") })
        """)]
    [InlineData("...$->match(['a', { id: 1, __typename: 'User' }], ['b', { id: 2, unrelated: 'B' }])",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1), __typename: $("User") } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(2), unrelated: $("B") } }]->fusion__apollo_ungroup()])).{ id: $(true)->fusion__apollo_spread_key(0, "id"), __typename: $(true)->fusion__apollo_spread_key(0, "__typename"), unrelated: $(true)->fusion__apollo_spread_key(0, "unrelated") }
        """)]
    [InlineData("id ...$->match(['a', { unrelated: 'A' }], ['b', $.unknown])",
        """
        $({})->fusion__apollo_merge({ id: $(true)->fusion__apollo_root()->fusion__apollo_prop("id") }, [$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { unrelated: $("A") } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_prop("unknown")]), $(["unrelated"])])
        """)]
    [InlineData("bestFriend: $.user { ...$->match(['a', { id: 1 }], ['b', { unrelated: 'B' }]) }",
        """
        { bestFriend: $(true)->fusion__apollo_root()->fusion__apollo_prop("user")->fusion__apollo_project(x2 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { unrelated: $("B") } }]->fusion__apollo_ungroup()])).{ id: $(true)->fusion__apollo_spread_key(0, "id"), unrelated: $(true)->fusion__apollo_spread_key(0, "unrelated") } }]->fusion__apollo_ungroup()) }
        """)]
    public void Convert_Should_DeriveUnionOfKeys_When_SpreadContainsMatch(string source, string snapshot)
    {
        // arrange
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(document, new Dictionary<string, IValueSelectionNode>(),
            source, null);

        // assert
        AssertRoundTrip(native);
        Assert.Equal(snapshot, native);
    }

    [Theory]
    // The match's known keys repeat sky after land, so the first sky needs its source position.
    [InlineData("{ sky: $.a?, land: 1, ...$->match(['a', { sky: 1 }], ['b', { land: 2 }]) }",
        """
        $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a", true)->fusion__optional() }, { land: $(1) }, [$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { sky: $(1) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { land: $(2) } }]->fusion__apollo_ungroup()]), $(["sky", "land"])])
        """)]
    // The arms agree on the union order and no key can move, so the per-key spelling stays.
    [InlineData("{ sky: 1, ...$->match(['a', { id: 1 }], ['b', { name: 2 }]), land: 2 }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { name: $(2) } }]->fusion__apollo_ungroup()])).{ sky: $(1), id: $(true)->fusion__apollo_spread_key(0, "id"), name: $(true)->fusion__apollo_spread_key(0, "name"), land: $(2) }
        """)]
    // A match with an arm of unknown keys is a spread with runtime keys that can insert land first.
    [InlineData("{ ...$->match(['a', { id: 1 }], ['b', $.unknown]), sky: 1, land: 2 }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_prop("unknown")]), $(["id"])], { sky: $(1) }, { land: $(2) })
        """)]
    // With every key known the same object keeps the per-key spelling.
    [InlineData("{ ...$->match(['a', { id: 1 }], ['b', { name: 2 }]), sky: 1, land: 2 }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { name: $(2) } }]->fusion__apollo_ungroup()])).{ id: $(true)->fusion__apollo_spread_key(0, "id"), name: $(true)->fusion__apollo_spread_key(0, "name"), sky: $(1), land: $(2) }
        """)]
    // The unknown arm can insert any key before land, so the known keys stay a hint.
    [InlineData("{ sky: $.a?, ...$->match(['a', { id: 1 }], ['b', $.unknown]), land: 1 }",
        """
        $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a", true)->fusion__optional() }, [$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_prop("unknown")]), $(["id"])], { land: $(1) })
        """)]
    // A branch object that needs the ordered fold orders the enclosing object, in any arm.
    [InlineData("{ ...$->match(['a', { sky: $.a?, land: 1, sky: 2 }], ['b', { land: 3 }]), id: 1 }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) })], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { land: $(3) } }]->fusion__apollo_ungroup()]), $(["sky", "land"])], { id: $(1) })
        """)]
    // The same holds when the ordered branch is the last arm and an earlier arm is plain.
    [InlineData("{ ...$->match(['a', { land: 1 }], ['b', { sky: $.a?, land: 1, sky: 2 }]), id: 1 }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { land: $(1) } }]->fusion__apollo_ungroup()], ["b", x1 => $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) })]), $(["land", "sky"])], { id: $(1) })
        """)]
    // Two arms list sky and land in opposite orders, so the taken arm decides which comes first.
    [InlineData("{ ...$->match(['a', { sky: 1, land: 2 }], ['b', { land: 3, sky: 4 }]) }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { sky: $(1), land: $(2) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { land: $(3), sky: $(4) } }]->fusion__apollo_ungroup()]), $(["sky", "land"])])
        """)]
    // The second arm lists land before sky, which the union order sky, land cannot express.
    [InlineData("{ ...$->match(['a', { sky: 1 }], ['b', { land: 2, sky: 3 }]) }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { sky: $(1) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { land: $(2), sky: $(3) } }]->fusion__apollo_ungroup()]), $(["sky", "land"])])
        """)]
    // A nested match as an arm result is compared arm by arm.
    [InlineData("{ ...$->match(['a', $->match(['x', { sky: 1, land: 2 }], ['y', { land: 3, sky: 4 }])]) }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_match(["x", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { sky: $(1), land: $(2) } }]->fusion__apollo_ungroup()], ["y", x2 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { land: $(3), sky: $(4) } }]->fusion__apollo_ungroup()])]), $(["sky", "land"])])
        """)]
    // The same holds when the match sits behind an anonymous selection.
    [InlineData("{ ...$.d { $->match(['a', { sky: 1, land: 2 }], ['b', { land: 3, sky: 4 }]) } }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_prop("d")->fusion__apollo_project(x2 => $(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { sky: $(1), land: $(2) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { land: $(3), sky: $(4) } }]->fusion__apollo_ungroup()])), $(["sky", "land"])])
        """)]
    // The same holds when the match sits in a grouped object.
    [InlineData("{ ...$({ $->match(['a', { sky: 1, land: 2 }], ['b', { land: 3, sky: 4 }]) }) }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { sky: $(1), land: $(2) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { land: $(3), sky: $(4) } }]->fusion__apollo_ungroup()]), $(["sky", "land"])])
        """)]
    // Every arm lists its keys in the union order, so the per-key spelling stays.
    [InlineData("{ ...$->match(['a', { sky: 1, land: 2 }], ['b', { sky: 3 }], ['c', { land: 4 }]) }",
        """
        $(true)->fusion__apollo_root()->fusion__apollo_spread_guard($(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { sky: $(1), land: $(2) } }]->fusion__apollo_ungroup()], ["b", x1 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { sky: $(3) } }]->fusion__apollo_ungroup()], ["c", x2 => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { land: $(4) } }]->fusion__apollo_ungroup()])).{ sky: $(true)->fusion__apollo_spread_key(0, "sky"), land: $(true)->fusion__apollo_spread_key(0, "land") }
        """)]
    // The same holds for a match behind a grouped object.
    [InlineData("{ ...$({ $->match(['a', { sky: $.a?, land: 1, sky: 2 }]) }), id: 1 }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) })]), $(["sky", "land"])], { id: $(1) })
        """)]
    // The same holds for a grouped ordered object inside a match arm.
    [InlineData("{ ...$->match(['a', { $({ sky: $.a?, land: 1, sky: 2 }) }]), id: 1 }",
        """
        $({})->fusion__apollo_merge([$(true)->fusion__apollo_root()->fusion__apollo_match(["a", x => $({})->fusion__apollo_merge({ sky: $(true)->fusion__apollo_root()->fusion__apollo_prop("a", true)->fusion__optional() }, { land: $(1) }, { sky: $(2) })]), $(["sky", "land"])], { id: $(1) })
        """)]
    public void Convert_Should_PreserveContributionOrder_When_SpreadContainsMatch(
        string source,
        string snapshot)
    {
        // arrange
        var document = ApolloMappingParser.Parse(source, ConnectVersion.V04);

        // act
        var native = ApolloMappingConverter.Convert(
            document, new Dictionary<string, IValueSelectionNode>(), source, null);

        // assert
        AssertRoundTrip(native);
        Assert.Equal(snapshot, native);
    }

    [Fact]
    public void Parse_Should_RejectSpread_When_VersionIsV03()
    {
        // arrange
        const string source = "...$->match(['a', { id: 1 }])";

        // act and assert
        Assert.Throws<ApolloMappingSyntaxException>(() => ApolloMappingParser.Parse(source, ConnectVersion.V03));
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

    private sealed record UnknownExpression(ApolloMappingLocation Location) : IApolloExpressionNode;

    private sealed record UnknownSelection(ApolloMappingLocation Location) : IApolloSelectionNode;

    private sealed record UnknownPathHead(ApolloMappingLocation Location) : IApolloPathHeadNode;
}
