using HotChocolate.Fusion.ApolloConnect.Mapping;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Logging;

namespace HotChocolate.Fusion.ApolloConnect;

public sealed class ApolloTemplateConverterTests
{
    [Theory]
    [InlineData("/users/{$args.id}",
        """/users/{$(true)->fusion__apollo_variable("$args")->fusion__apollo_prop("id")->fusion__apollo_template()}""")]
    [InlineData("/a/{$this.x}/b?c={$args.y->first}",
        """/a/{$(true)->fusion__apollo_variable("$this")->fusion__apollo_prop("x")->fusion__apollo_template()}/b?c={$(true)->fusion__apollo_variable("$args")->fusion__apollo_prop("y")->fusion__apollo_first()->fusion__apollo_template()}""")]
    [InlineData("x{$(\"}\")}y", """x{$("}")->fusion__apollo_template()}y""")]
    [InlineData("{$args.id}{$args.id}",
        """{$(true)->fusion__apollo_variable("$args")->fusion__apollo_prop("id")->fusion__apollo_template()}{$(true)->fusion__apollo_variable("$args")->fusion__apollo_prop("id")->fusion__apollo_template()}""")]
    [InlineData("/static#fragment", """/static#fragment{$("")->fusion__apollo_template()}""")]
    [InlineData("/a b\t%20?x=1#part", """/a b	%20?x=1#part{$("")->fusion__apollo_template()}""")]
    public void ConvertTemplate_Should_ProduceParsableNativeTemplate(string source, string expected)
    {
        // act
        var result = ApolloTemplateConverter.ConvertRoute(
            source, ConnectVersion.V04, new Dictionary<string, IValueSelectionNode>(), new CompositionLog());

        // assert
        MappingTemplateParser.Parse(result);
        result.MatchInlineSnapshot(expected);
    }

    [Theory]
    [InlineData("/static#fragment", """/static#fragment{$("")->fusion__apollo_template()}""")]
    [InlineData("/a b\t%20?x=1#part", """/a b	%20?x=1#part{$("")->fusion__apollo_template()}""")]
    [InlineData("https://example.test/path", """https://example.test/path{$("")->fusion__apollo_template()}""")]
    [InlineData("http://example.test/#", """http://example.test/#{$("")->fusion__apollo_template()}""")]
    [InlineData("/path?", """/path?{$("")->fusion__apollo_template()}""")]
    [InlineData("/path\\", """/path\{$("")->fusion__apollo_template()}""")]
    [InlineData("/path}", """/path}{$("")->fusion__apollo_template()}""")]
    [InlineData("/path ", """/path {$("")->fusion__apollo_template()}""")]
    public void ConvertRoute_Should_KeepStaticLiteralBeforeMarker(string source, string expected)
    {
        // act
        var result = ApolloTemplateConverter.ConvertRoute(
            source, ConnectVersion.V04, new Dictionary<string, IValueSelectionNode>(), new CompositionLog());
        var parsed = MappingTemplateParser.Parse(result);

        // assert
        Assert.Equal(expected, result);
        Assert.Collection(
            parsed.Parts,
            part => Assert.Equal(source, Assert.IsType<TemplateTextNode>(part).Value),
            part => Assert.IsType<TemplateExpressionNode>(part));
    }

    [Fact]
    public void ConvertRoute_Should_RejectUnclosedExpression_When_StaticTextEndsWithOpeningBrace()
    {
        // act and assert
        Assert.Throws<ApolloMappingSyntaxException>(() => ApolloTemplateConverter.ConvertRoute(
            "/path{", ConnectVersion.V04, new Dictionary<string, IValueSelectionNode>(), new CompositionLog()));
    }

    [Fact]
    public void ConvertBaseUrl_Should_KeepAbsoluteStaticPrefix()
    {
        // act
        var result = ApolloTemplateConverter.ConvertBaseUrl(
            "https://example.test", ConnectVersion.V04, new Dictionary<string, IValueSelectionNode>(),
            new CompositionLog(), "api", "products");

        // assert
        Assert.Equal("https://example.test", result);
        var part = Assert.Single(MappingTemplateParser.Parse(result).Parts);
        Assert.Equal(result, Assert.IsType<TemplateTextNode>(part).Value);
    }

    [Theory]
    [InlineData("Bearer {$env.token}",
        """Bearer {$(true)->fusion__apollo_variable("$env")->fusion__apollo_prop("token")->fusion__apollo_template()}""")]
    [InlineData("literal } value", "literal } value")]
    public void ConvertValue_Should_ProduceParsableNativeTemplate_When_HeaderValue(string source, string expected)
    {
        // act
        var result = ApolloTemplateConverter.ConvertValue(
            source, ConnectVersion.V04, new Dictionary<string, IValueSelectionNode>(), new CompositionLog());

        // assert
        MappingTemplateParser.Parse(result);
        result.MatchInlineSnapshot(expected);
    }

    [Fact]
    public void ConvertBaseUrl_Should_ProduceParsableNativeTemplate_When_ConfigAndEnvUsed()
    {
        // act
        var result = ApolloTemplateConverter.ConvertBaseUrl(
            "https://example.test/{$config.region}/{$env.stage}",
            ConnectVersion.V04, new Dictionary<string, IValueSelectionNode>(), new CompositionLog(), "api", "products");

        // assert
        MappingTemplateParser.Parse(result);
        result.MatchInlineSnapshot(
            """https://example.test/{$(true)->fusion__apollo_variable("$config")->fusion__apollo_prop("region")->fusion__apollo_template()}/{$(true)->fusion__apollo_variable("$env")->fusion__apollo_prop("stage")->fusion__apollo_template()}""");
    }

    [Theory]
    [InlineData("{$args.id}")]
    [InlineData("{$config.id->add($request.id)}")]
    [InlineData("{$(2)->as($local, $args.id)->add($local)}")]
    [InlineData("{$(2)->as($local, $local)->add($local)}")]
    [InlineData("{$(2)->as($local)->add($local)}{$local}")]
    [InlineData("{$($(2)->as($local)) ?? $local}")]
    public void ConvertBaseUrl_Should_RejectOtherVariables_When_Referenced(string text)
    {
        // act
        var error = Assert.Throws<InvalidOperationException>(() => ApolloTemplateConverter.ConvertBaseUrl(
            text, ConnectVersion.V04, new Dictionary<string, IValueSelectionNode>(),
            new CompositionLog(), "api", "products"));

        // assert
        Assert.Equal("The baseURL of source 'api' in schema 'products' can only use $config and $env.", error.Message);
    }

    [Theory]
    [InlineData("/items/{$args.items}",
        """/items/{$(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: $(true)->fusion__apollo_root()[id] }]->fusion__apollo_ungroup()->fusion__apollo_template()}""")]
    [InlineData("/items/{$args.items ?? $(\"fallback\")}",
        """/items/{$(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: $(true)->fusion__apollo_root()[id] ?? $("fallback") }]->fusion__apollo_ungroup()->fusion__apollo_template()}""")]
    [InlineData("/items/{$args.items ?! $(\"fallback\")}",
        """/items/{$(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: $(true)->fusion__apollo_root()[id] | $("fallback") }]->fusion__apollo_ungroup()->fusion__apollo_template()}""")]
    [InlineData("/items/{$(42) ?? $args.items}",
        """/items/{$(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: $(42) ?? $(true)->fusion__apollo_root()[id] }]->fusion__apollo_ungroup()->fusion__apollo_template()}""")]
    public void ConvertRoute_Should_NormalizeRootList_When_UsedInTemplate(string source, string expected)
    {
        // arrange
        var bindings = new Dictionary<string, IValueSelectionNode>
        {
            ["$args.items"] = FieldSelectionMapParser.Parse("[id]")
        };

        // act
        var result = ApolloTemplateConverter.ConvertRoute(source, ConnectVersion.V04, bindings, new CompositionLog());

        // assert
        MappingTemplateParser.Parse(result);
        result.MatchInlineSnapshot(expected);
    }

    [Theory]
    [InlineData("[id] ?? $(1)",
        """/items/{$(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: $(true)->fusion__apollo_root()[id] ?? $(1) }]->fusion__apollo_ungroup()->fusion__apollo_template()}""")]
    [InlineData("$(1) | [id]",
        """/items/{$(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: $(1) | $(true)->fusion__apollo_root()[id] }]->fusion__apollo_ungroup()->fusion__apollo_template()}""")]
    public void ConvertRoute_Should_NormalizeRootList_When_BindingContainsOperator(string binding, string expected)
    {
        // arrange
        var bindings = new Dictionary<string, IValueSelectionNode>
        {
            ["$args.items"] = FieldSelectionMapParser.Parse(binding)
        };

        // act
        var result = ApolloTemplateConverter.ConvertRoute(
            "/items/{$args.items}", ConnectVersion.V04, bindings, new CompositionLog());

        // assert
        MappingTemplateParser.Parse(result);
        result.MatchInlineSnapshot(expected);
    }

    [Theory]
    [InlineData("https://example.test/{$(2)->as($local)->add($local)}",
        """https://example.test/{$(2)->fusion__apollo_as(x => x->fusion__apollo_add(x1 => x))->fusion__apollo_template()}""")]
    [InlineData("https://example.test/{$(2)->as($local, $config.value)->add($local)}",
        """https://example.test/{$(2)->fusion__apollo_as(x1 => x1->fusion__apollo_as(x2 => $(true)->fusion__apollo_variable("$config")->fusion__apollo_prop("value"), x => x1->fusion__apollo_add(x3 => x), x4 => $(true)->fusion__apollo_variable("$local")))->fusion__apollo_template()}""")]
    public void ConvertBaseUrl_Should_AllowLocalVariable_When_BoundInPath(string source, string expected)
    {
        // act
        var result = ApolloTemplateConverter.ConvertBaseUrl(
            source,
            ConnectVersion.V04, new Dictionary<string, IValueSelectionNode>(), new CompositionLog(), "api", "products");

        // assert
        MappingTemplateParser.Parse(result);
        result.MatchInlineSnapshot(expected);
    }

    [Fact]
    public void ConvertRoute_Should_UseBindings_When_PostRouteContainsExpression()
    {
        // arrange
        var bindings = new Dictionary<string, IValueSelectionNode>
        {
            ["$args.id"] = FieldSelectionMapParser.Parse("$context.id")
        };

        // act
        var result = ApolloTemplateConverter.ConvertRoute(
            "/orders/{$args.id}", ConnectVersion.V04, bindings, new CompositionLog());

        // assert
        MappingTemplateParser.Parse(result);
        result.MatchInlineSnapshot("""/orders/{$context.id->fusion__apollo_template()}""");
    }

    [Fact]
    public void Parse_Should_LeaveNativeTemplateUnmarked_When_Static()
    {
        // arrange
        const string native = "/static#fragment";

        // act
        var result = MappingTemplateParser.Parse(native);

        // assert
        Assert.Equal(native, Assert.IsType<TemplateTextNode>(Assert.Single(result.Parts)).Value);
    }
}
