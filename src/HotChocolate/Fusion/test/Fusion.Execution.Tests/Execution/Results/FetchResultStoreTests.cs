using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
#if !NET9_0_OR_GREATER
using System.Text.Json.Nodes;
#endif
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
using HotChocolate.Features;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using FusionNameNode = HotChocolate.Fusion.Language.NameNode;
using IntValueNode = HotChocolate.Language.IntValueNode;
using StringValueNode = HotChocolate.Language.StringValueNode;
using ListValueNode = HotChocolate.Language.ListValueNode;
using ObjectValueNode = HotChocolate.Language.ObjectValueNode;
using ObjectFieldNode = HotChocolate.Language.ObjectFieldNode;
using IValueNode = HotChocolate.Language.IValueNode;

namespace HotChocolate.Fusion.Execution.Results;

public sealed class FetchResultStoreTests : FusionTestBase
{
    private static readonly FieldInfo s_dataElementStagingField =
        typeof(FetchResultStore).GetField(
            "_dataElementStaging",
            BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException(
            "FetchResultStore no longer contains a non-public instance field named '_dataElementStaging'. Update the tests accordingly.");
    private static readonly byte[] s_fieldPayload = """{"data":{"field":"value"}}"""u8.ToArray();

    private static readonly FusionSchemaDefinition s_snapshotSchema = ComposeSchema(
        """
        # name: test
        type Query {
          noop: String
        }
        """);

    private static readonly Operation s_snapshotOperation = PlanOperation(s_snapshotSchema, "{ noop }").Operation;

    [Theory]
    [InlineData("""["items",0]""", "items[0]")]
    [InlineData("""["items",0,"detail"]""", "items[0].detail")]
    public void AddPartialResults_Should_ReportOneError_When_ObjectHasBothDataAndAnError(
        string sourcePath,
        string expectedPath)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query { items: [Item] }
            type Item { detail: Detail }
            type Detail { name: String }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();

        // act
        using var store = CreateLiveStore(
            schema,
            "{ items { detail { name } } }",
            $$$"""
            {
              "data": {"items":[{"detail":{"name":"kept"}}]},
              "errors": [{"message":"failed","path":{{{sourcePath}}}}]
            }
            """,
            resultArena,
            sourceArena);

        // assert
        RenderData(store).MatchInlineSnapshot("""{"items":[{"detail":{"name":"kept"}}]}""");
        var error = Assert.Single(store.Errors!);
        Assert.Equal(expectedPath, error.Path?.Print());
        Assert.Equal("failed", error.Message);
    }

    [Fact]
    public void AddPartialResults_Should_MatchNames_When_PropertiesAreReorderedOrOmitted()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query { first: Int items: [Item] }
            type Item { a: Int b: Int }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();

        // act
        using var store = CreateLiveStore(
            schema,
            "{ first items { a b } }",
            """{"data":{"items":[{"b":2,"a":1},{"b":3},{"a":4,"b":null}],"first":5}}""",
            resultArena,
            sourceArena);

        // assert
        RenderData(store).MatchInlineSnapshot(
            """{"first":5,"items":[{"a":1,"b":2},{"a":null,"b":3},{"a":4,"b":null}]}""");
        Assert.Null(store.Errors);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void CreateVariableValueSets_Should_ReuseOnlyWithoutErrors_When_SharedNullIsPending(
        bool hasError,
        int expectedReuse)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: A
            type Query { foos: [Foo] bars: [Foo] detail: Detail @shareable }
            type Foo { key: String name: String }
            type Detail @shareable { material: String! }
            """,
            """
            # name: B
            type Query { detail: Detail @shareable }
            type Detail @shareable { weight: Int }
            """);
        var plan = PlanOperation(schema, "{ foos { key name } bars { key name } detail { material weight } }");
        var node = plan.RootNodes.Cast<OperationExecutionNode>().Single(n => n.SchemaName == "A");
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);
        var errors = hasError ? ""","errors":[{"message":"failed","path":["detail"]}]""" : "";
        var source = CreateSourceSchemaResult(
            sourceArena,
            CompactPath.Root,
            $$"""
            {
              "data":{"foos":[{"key":"a"}],"bars":[{"key":"a","name":"kept"}],"detail":null}
              {{errors}}
            }
            """);
        store.AddPartialResult(SelectionPath.Root, source, node.ResultSelectionSet, hasError);
        var requirement = new OperationRequirement(
            "__fusion_1_key",
            new NamedTypeNode("String"),
            SelectionPath.Root,
            new FieldSelectionMapParser("key").Parse(),
            [],
            null);
        var candidates = new EntityReuseCandidateList(
            [SelectionPath.Root.AppendField("bars")], ["name"], ["key"], []);

        // act
        var remaining = store.CreateVariableValueSets(
            [SelectionPath.Root.AppendField("foos")], [], [requirement], candidates, out var reused);

        // assert
        Assert.Equal(expectedReuse, reused);
        Assert.Equal(1 - expectedReuse, remaining.Length);
    }

    [Fact]
    public void AddPartialResults_Should_UseFirstReportedError_When_SiblingErrorsDoNotExplainNullData()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query { items: [Item] }
            type Item { name: String }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();

        // act
        using var store = CreateLiveStore(
            schema,
            "{ items { name } }",
            """
            {
              "data": null,
              "errors": [
                {"message":"first","path":["items",1,"name"]},
                {"message":"second","path":["items",0,"name"]}
              ]
            }
            """,
            resultArena,
            sourceArena);

        // assert
        RenderData(store).MatchInlineSnapshot("""{"items":null}""");
        var error = Assert.Single(store.Errors!);
        Assert.Equal("items", error.Path?.Print());
        Assert.Equal("first", error.Message);
    }

    [Theory]
    [InlineData("AB", false)]
    [InlineData("BA", false)]
    [InlineData("AB", true)]
    [InlineData("BA", true)]
    public void FinalizeResult_Should_CheckRequiredChildrenOnlyOnPopulatedParents_When_SharedRowsAreNull(
        string order,
        bool populateSecond)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: A
            type Query { rows: [Row] @shareable }
            type Row @shareable { detail: Detail @shareable }
            type Detail @shareable { material: String! }
            """,
            """
            # name: B
            type Query { rows: [Row] @shareable }
            type Row @shareable { detail: Detail @shareable }
            type Detail @shareable { weight: Int }
            """);
        var plan = PlanOperation(schema, "{ rows { detail { material weight } } }");
        var nodes = plan.RootNodes.Cast<OperationExecutionNode>().ToDictionary(n => n.SchemaName!);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        // act
        foreach (var name in order)
        {
            var result = CreateSourceSchemaResult(
                sourceArena,
                CompactPath.Root,
                name == 'B' && populateSecond
                    ? """{"data":{"rows":[{"detail":null},{"detail":{"weight":1}}]}}"""
                    : """{"data":{"rows":[{"detail":null},{"detail":null}]}}""");
            store.AddPartialResult(
                SelectionPath.Root,
                result,
                nodes[name.ToString()].ResultSelectionSet,
                containsErrors: false);
        }

        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        RenderData(store).MatchInlineSnapshot("""{"rows":[{"detail":null},{"detail":null}]}""");
        if (populateSecond)
        {
            var error = Assert.Single(store.Errors!);
            Assert.Equal("HC0018", error.Code);
            Assert.Equal("rows[1].detail.material", error.Path?.Print());
        }
        else
        {
            Assert.Null(store.Errors);
        }
    }

    [Fact]
    public void FinalizeResult_Should_UseCurrentObject_When_ParentWasReplaced()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: A
            type Query { box: Box @shareable }
            type Box @shareable { x: Item @shareable }
            type Item @shareable { name: String! }
            """,
            """
            # name: B
            type Query { box: Box @shareable }
            type Box @shareable { x: Item @shareable }
            type Item @shareable { price: Int }
            """);
        var plan = PlanOperation(schema, "{ box { x { n:name price } } }");
        var nodes = plan.RootNodes.Cast<OperationExecutionNode>().ToDictionary(node => node.SchemaName!);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(resultArena, schema, DefaultErrorHandler.Default, plan.Operation, ErrorHandlingMode.Propagate,
            includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);
        var first = CreateSourceSchemaResult(sourceArena, CompactPath.Root, """{"data":{"box":{"x":null}}}""");
        var second = CreateSourceSchemaResult(sourceArena, CompactPath.Root, """{"data":{"box":{"x":{"price":3}}}}""");
        store.AddPartialResult(SelectionPath.Root, first, nodes["A"].ResultSelectionSet, containsErrors: false);

        // act
        var box = store.Result.Data.GetProperty("box");
        box.SetObjectValue(box.SelectionSet!);
        store.AddPartialResult(SelectionPath.Root, second, nodes["B"].ResultSelectionSet, containsErrors: false);
        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        RenderData(store).MatchInlineSnapshot("""{"box":{"x":null}}""");
        var error = Assert.Single(store.Errors!);
        Assert.Equal("HC0018", error.Code);
        Assert.Equal("box.x.n", error.Path?.Print());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinalizeResult_Should_PreferSourceError_When_SharedNullsOverlap(bool sourceErrorFirst)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: A
            type Query { x: X @shareable }
            type X @shareable { a: String! }
            """,
            """
            # name: B
            type Query { x: X @shareable }
            type X @shareable { b: Int }
            """);
        var plan = PlanOperation(schema, "{ x { n:a b } }");
        var nodes = plan.RootNodes.Cast<OperationExecutionNode>().ToDictionary(node => node.SchemaName!);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(resultArena, schema, DefaultErrorHandler.Default, plan.Operation, ErrorHandlingMode.Propagate,
            includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);
        var clean = CreateSourceSchemaResult(sourceArena, CompactPath.Root, """{"data":{"x":null}}""");
        var failed = CreateSourceSchemaResult(sourceArena, CompactPath.Root,
            """{"data":{"x":null},"errors":[{"message":"name failed","path":["x","n"]}]}""");
        var sibling = CreateSourceSchemaResult(sourceArena, CompactPath.Root, """{"data":{"x":{"b":1}}}""");

        // act
        var first = sourceErrorFirst ? failed : clean;
        var second = sourceErrorFirst ? clean : failed;
        store.AddPartialResult(SelectionPath.Root, first, nodes["A"].ResultSelectionSet, first.HasErrors);
        store.AddPartialResult(SelectionPath.Root, second, nodes["A"].ResultSelectionSet, second.HasErrors);
        store.AddPartialResult(SelectionPath.Root, sibling, nodes["B"].ResultSelectionSet, sibling.HasErrors);
        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        RenderData(store).MatchInlineSnapshot("""{"x":null}""");
        var error = Assert.Single(store.Errors!);
        Assert.Equal("name failed", error.Message);
        Assert.Equal("x.n", error.Path?.Print());
    }

    [Theory]
    [InlineData("ABC", ErrorHandlingMode.Propagate)]
    [InlineData("BCA", ErrorHandlingMode.Propagate)]
    [InlineData("CAB", ErrorHandlingMode.Propagate)]
    [InlineData("ABC", ErrorHandlingMode.Null)]
    [InlineData("BCA", ErrorHandlingMode.Null)]
    [InlineData("CAB", ErrorHandlingMode.Null)]
    public void AddPartialResult_Should_PreserveSiblings_When_SharedParentNullArrivesInAnyOrder(
        string order,
        ErrorHandlingMode mode)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: A
            type Query { x: X @shareable }
            type X @shareable { a: String! }
            """,
            """
            # name: B
            type Query { x: X @shareable }
            type X @shareable { b: String }
            """,
            """
            # name: C
            type Query { x: X @shareable alive: String }
            type X @shareable { c: String }
            """);
        var plan = PlanOperation(schema, "{ x { a b c } alive }");
        var nodes = plan.RootNodes.Cast<OperationExecutionNode>().ToDictionary(node => node.SchemaName!);
        var payloads = new Dictionary<string, string>
        {
            ["A"] = """{"data":{"x":null},"errors":[{"message":"bad a","path":["x","a"]}]}""",
            ["B"] = """{"data":{"x":{"b":"B"}}}""",
            ["C"] = """{"data":{"x":{"c":"C"},"alive":"OK"}}"""
        };
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            mode,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        // act
        foreach (var name in order)
        {
            var source = name.ToString();
            var result = CreateSourceSchemaResult(sourceArena, CompactPath.Root, payloads[source]);
            store.AddPartialResult(SelectionPath.Root, result, nodes[source].ResultSelectionSet, result.HasErrors);
        }

        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        RenderData(store).MatchInlineSnapshot(mode is ErrorHandlingMode.Null
            ? """{"x":{"a":null,"b":"B","c":"C"},"alive":"OK"}"""
            : """{"x":null,"alive":"OK"}""");
        var error = Assert.Single(store.Errors!);
        Assert.Equal("bad a", error.Message);
        Assert.Equal("x.a", error.Path?.Print());
    }

    [Fact]
    public void AddPartialResult_Should_KeepAliasPending_When_NullLookupOnlySelectsItOnAnotherType()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query { content: Content }
            interface Content { id: ID! }
            type Article implements Content { id: ID! label: String! }
            type Video implements Content { id: ID! duration: String! }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateEmptyStore(
            schema,
            """
            {
              content {
                id
                ... on Article { value: label }
                ... on Video { value: duration }
              }
            }
            """,
            resultArena,
            out var rootSelections);
        var root = CreateSourceSchemaResult(
            sourceArena,
            CompactPath.Root,
            """{"data":{"content":{"__typename":"Article","id":"1"}}}""");
        store.AddPartialResult(SelectionPath.Root, root, rootSelections, containsErrors: false);
        var content = store.Result.Data.GetProperty("content");
        var lookup = CreateSourceSchemaResult(
            sourceArena,
            content.CompactPath,
            """{"data":{"byId":null}}""");
        var lookupSelections = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet("{ ... on Video { value: duration } }"),
            schema);

        // act
        store.AddPartialResult(
            SelectionPath.Root.AppendField("byId"),
            lookup,
            lookupSelections,
            containsErrors: false);

        // assert
        Assert.Null(store.Errors);
        Assert.Equal(JsonValueKind.Undefined, content.GetProperty("value").ValueKind);
    }

    [Fact]
    public void AddPartialResult_Should_KeepAliasPending_When_FailedLookupOnlySelectsItOnAnotherType()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query { content: Content }
            interface Content { id: ID! }
            type Article implements Content { id: ID! label: String! }
            type Video implements Content { id: ID! duration: String! }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateEmptyStore(
            schema,
            """
            {
              content {
                id
                ... on Article { value: label }
                ... on Video { value: duration }
              }
            }
            """,
            resultArena,
            out var rootSelections);
        var root = CreateSourceSchemaResult(
            sourceArena,
            CompactPath.Root,
            """{"data":{"content":{"__typename":"Article","id":"1"}}}""");
        store.AddPartialResult(SelectionPath.Root, root, rootSelections, containsErrors: false);
        var content = store.Result.Data.GetProperty("content");
        var lookup = CreateSourceSchemaResult(
            sourceArena,
            content.CompactPath,
            """{"data":{"byId":null},"errors":[{"message":"boom","path":["byId"]}]}""");
        var lookupSelections = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet("{ ... on Video { value: duration } }"),
            schema);

        // act
        store.AddPartialResult(
            SelectionPath.Root.AppendField("byId"),
            lookup,
            lookupSelections,
            containsErrors: true);

        // assert
        Assert.Null(store.Errors);
        Assert.Equal(JsonValueKind.Undefined, content.GetProperty("value").ValueKind);
    }

    [Fact]
    public void AddPartialResult_Should_ReportNonNullViolation_When_NullLookupSelectsFieldBelowExistingObject()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query { article: Article }
            type Article { id: ID! metadata: Metadata! }
            type Metadata { createdAt: String tags: [String!]! }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateEmptyStore(
            schema,
            "{ article { id metadata { createdAt tags } } }",
            resultArena,
            out var rootSelections);
        var root = CreateSourceSchemaResult(
            sourceArena,
            CompactPath.Root,
            """{"data":{"article":{"id":"1","metadata":{"createdAt":"now"}}}}""");
        store.AddPartialResult(SelectionPath.Root, root, rootSelections, containsErrors: false);
        var article = store.Result.Data.GetProperty("article");
        var lookup = CreateSourceSchemaResult(
            sourceArena,
            article.CompactPath,
            """{"data":{"articleById":null}}""");
        var lookupSelections = ResultSelectionSet.Create(
            Utf8GraphQLParser.Syntax.ParseSelectionSet("{ metadata { tags } }"),
            schema);

        // act
        store.AddPartialResult(
            SelectionPath.Root.AppendField("articleById"),
            lookup,
            lookupSelections,
            containsErrors: false);

        // assert
        RenderData(store).MatchInlineSnapshot("""{"article":null}""");
        var error = Assert.Single(store.Errors!);
        Assert.Equal(ErrorCodes.Execution.NonNullViolation, error.Code);
        Assert.Equal("article.metadata.tags", error.Path?.Print());
    }

    [Theory]
    [InlineData("AB", true, ErrorHandlingMode.Propagate)]
    [InlineData("BA", true, ErrorHandlingMode.Propagate)]
    [InlineData("AB", false, ErrorHandlingMode.Propagate)]
    [InlineData("BA", false, ErrorHandlingMode.Propagate)]
    [InlineData("AB", true, ErrorHandlingMode.Null)]
    [InlineData("BA", true, ErrorHandlingMode.Null)]
    public void FinalizeResult_Should_RespectChildNullability_When_SharedRootFetchFails(
        string order,
        bool required,
        ErrorHandlingMode mode)
    {
        // arrange
        var fieldType = required ? "String!" : "String";
        var schema = ComposeSchema(
            $$"""
            # name: A
            type Query { x: X! @shareable }
            type X @shareable { a: {{fieldType}} }
            """,
            """
            # name: B
            type Query { x: X! @shareable }
            type X @shareable { b: String }
            """);
        var plan = PlanOperation(schema, "{ x { a b } }");
        var nodes = plan.RootNodes.Cast<OperationExecutionNode>().ToDictionary(n => n.SchemaName!);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateEmptyStore(schema, plan.Operation, resultArena, mode);

        // act
        foreach (var name in order)
        {
            var payload = name == 'A'
                ? """{"data":null,"errors":[{"message":"down"}]}"""
                : """{"data":{"x":{"b":"yes"}}}""";
            var source = CreateSourceSchemaResult(sourceArena, CompactPath.Root, payload);
            store.AddPartialResult(
                SelectionPath.Root,
                source,
                nodes[name.ToString()].ResultSelectionSet,
                source.HasErrors);
        }

        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        if (required && mode is ErrorHandlingMode.Propagate)
        {
            Assert.True(store.Result.Data.IsInvalidated);
        }
        else
        {
            RenderData(store).MatchInlineSnapshot("""{"x":{"a":null,"b":"yes"}}""");
        }

        var error = Assert.Single(store.Errors!);
        Assert.Equal("x", error.Path?.Print());
        Assert.Equal("down", error.Message);
    }

    [Theory]
    [InlineData("AB")]
    [InlineData("BA")]
    public void FinalizeResult_Should_KeepUnionMember_When_ProviderWithoutLookupReturnsNull(
        string order)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: A
            type Query { x: Content @shareable xById(id: ID!): Content @lookup @internal }
            union Content = X
            type X @key(fields: "id") { id: ID! @shareable a: String }
            """,
            """
            # name: B
            type Query { x: Content @shareable }
            union Content = X
            type X @key(fields: "id") { id: ID! @shareable b: String }
            """);
        var plan = PlanOperation(schema, "{ x { __typename ... on X { a b } } }");
        var nodes = plan.RootNodes.Cast<OperationExecutionNode>().ToDictionary(n => n.SchemaName!);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateEmptyStore(
            schema,
            plan.Operation,
            resultArena,
            ErrorHandlingMode.Propagate);

        // act
        foreach (var name in order)
        {
            var payload = name == 'A'
                ? """{"data":{"x":{"__typename":"X","a":"yes"}}}"""
                : """{"data":{"x":null}}""";
            var source = CreateSourceSchemaResult(sourceArena, CompactPath.Root, payload);
            store.AddPartialResult(
                SelectionPath.Root,
                source,
                nodes[name.ToString()].ResultSelectionSet,
                containsErrors: false);
        }

        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        RenderData(store).MatchInlineSnapshot("""{"x":{"__typename":"X","a":"yes","b":null}}""");
        Assert.Null(store.Errors);
    }

    [Theory]
    [InlineData("""{"data":{"byId":null}}""", null)]
    [InlineData("""{"data":null,"errors":[{"message":"failed"}]}""", "product.items")]
    [InlineData(
        """{"data":{"byId":null},"errors":[{"message":"failed","path":["byId"]}]}""",
        "product.items")]
    [InlineData(
        """{"data":{"byId":null},"errors":[{"message":"failed","path":["byId","items",0,"name"]}]}""",
        "product.items[0].name")]
    public void FinalizeResult_Should_CompleteEachNullableItem_When_LookupReturnsNull(
        string payload,
        string? sourceErrorPath)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: A
            type Query { product: Product localProduct(id: Int!): Product @lookup }
            type Product @key(fields: "id") { id: Int! items: [Item] @shareable }
            type Item @shareable { price: Int }
            """,
            """
            # name: B
            type Query { byId(id: Int!): Product @lookup }
            type Product @key(fields: "id") { id: Int! items: [Item] @shareable }
            type Item @shareable { name: String! }
            """);
        var plan = PlanOperation(schema, "{ product { items { price name } } }");
        var nodes = plan.AllNodes.OfType<OperationExecutionNode>().ToDictionary(n => n.SchemaName!);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateEmptyStore(
            schema,
            plan.Operation,
            resultArena,
            ErrorHandlingMode.Propagate);
        var root = CreateSourceSchemaResult(
            sourceArena,
            CompactPath.Root,
            """{"data":{"product":{"id":1,"items":[{"price":1},{"price":2}]}}}""");
        store.AddPartialResult(SelectionPath.Root, root, nodes["A"].ResultSelectionSet, false);
        var product = store.Result.Data.GetProperty("product");
        var lookup = CreateSourceSchemaResult(sourceArena, product.CompactPath, payload);

        // act
        store.AddPartialResult(
            SelectionPath.Root.AppendField("byId"),
            lookup,
            nodes["B"].ResultSelectionSet,
            lookup.HasErrors);
        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        RenderData(store).MatchInlineSnapshot("""{"product":{"items":[null,null]}}""");
        if (sourceErrorPath is not null)
        {
            var error = Assert.Single(store.Errors!);
            Assert.Equal("failed", error.Message);
            Assert.Equal(sourceErrorPath, error.Path?.Print());
        }
        else
        {
            Assert.Equal(
                ["product.items[0].name", "product.items[1].name"],
                store.Errors!.Select(e => e.Path?.Print()));
        }
    }

    [Theory]
    [InlineData("AB")]
    [InlineData("BA")]
    public void AddPartialResult_Should_KeepSharedEntity_When_ProviderWithoutLookupReturnsNull(
        string order)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: A
            type Query { x: X @shareable xById(id: ID!): X @lookup @internal }
            type X @key(fields: "id") { id: ID! @shareable a: String }
            """,
            """
            # name: B
            type Query { x: X @shareable }
            type X @key(fields: "id") { id: ID! @shareable b: String }
            """);
        var plan = PlanOperation(schema, "{ x { a b } }");
        var nodes = plan.RootNodes.Cast<OperationExecutionNode>().ToDictionary(node => node.SchemaName!);
        var payloads = new Dictionary<string, string>
        {
            ["A"] = """{"data":{"x":{"a":"A"}}}""",
            ["B"] = """{"data":{"x":null}}"""
        };
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        // act
        foreach (var name in order)
        {
            var source = name.ToString();
            var result = CreateSourceSchemaResult(sourceArena, CompactPath.Root, payloads[source]);
            store.AddPartialResult(SelectionPath.Root, result, nodes[source].ResultSelectionSet, false);
        }

        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        RenderData(store).MatchInlineSnapshot("""{"x":{"a":"A","b":null}}""");
        Assert.Null(store.Errors);
    }

    [Theory]
    [InlineData("AB", ErrorHandlingMode.Propagate)]
    [InlineData("BA", ErrorHandlingMode.Propagate)]
    [InlineData("AB", ErrorHandlingMode.Null)]
    [InlineData("BA", ErrorHandlingMode.Null)]
    public void FinalizeResult_Should_ReportNonNullViolation_When_SharedEntityProviderReturnsNull(
        string order,
        ErrorHandlingMode mode)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: A
            type Query { x: X @shareable }
            type X @key(fields: "id") { id: ID! @shareable a: String! }
            """,
            """
            # name: B
            type Query { x: X @shareable }
            type X @key(fields: "id") { id: ID! @shareable b: String }
            """,
            """
            # name: C
            type Query { xById(id: ID!): X @lookup @internal }
            type X @key(fields: "id") { id: ID! @shareable c: String }
            """);
        var plan = PlanOperation(schema, "{ x { a b } }");
        var nodes = plan.RootNodes.Cast<OperationExecutionNode>().ToDictionary(node => node.SchemaName!);
        var payloads = new Dictionary<string, string>
        {
            ["A"] = """{"data":{"x":null}}""",
            ["B"] = """{"data":{"x":{"b":"B"}}}"""
        };
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            mode,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        foreach (var name in order)
        {
            var source = name.ToString();
            var result = CreateSourceSchemaResult(sourceArena, CompactPath.Root, payloads[source]);
            store.AddPartialResult(SelectionPath.Root, result, nodes[source].ResultSelectionSet, false);
        }

        // act
        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        RenderData(store).MatchInlineSnapshot(mode is ErrorHandlingMode.Null
            ? """{"x":{"a":null,"b":"B"}}"""
            : """{"x":null}""");
        var error = Assert.Single(store.Errors!);
        Assert.Equal(ErrorCodes.Execution.NonNullViolation, error.Code);
        Assert.Equal("x.a", error.Path?.Print());
    }

    [Fact]
    public void GetResultPaths_Should_ThrowInvalidOperationException_When_TargetTraversesScalar()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              field: String
            }
            """);
        var plan = PlanOperation(schema, "{ field }");
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        var document = SourceResultDocument.Parse(
            sourceArena,
            s_fieldPayload,
            s_fieldPayload.Length);
        store.AddPartialResult(
            SelectionPath.Root,
            new SourceSchemaResult(CompactPath.Root, document),
            node.ResultSelectionSet,
            containsErrors: false);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => store.GetResultPaths(SelectionPath.Root.AppendField("field")));

        // assert
        Assert.Equal(
            "Expected the value at result path 'field' for selection path '$.field' to be an object or list, "
                + "but found 'String'.",
            exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddPartialResults_Should_RegisterAllResults_When_MergeThrows(bool containsErrors)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              field: String
            }
            """);
        var plan = PlanOperation(schema, "{ field }");
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        var results = new[]
        {
            CreateSourceSchemaResult(sourceArena, CompactPath.Root),
            CreateSourceSchemaResult(sourceArena, Path(~0)),
            CreateSourceSchemaResult(sourceArena, CompactPath.Root)
        };

        // act
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => store.AddPartialResults(
                SelectionPath.Root,
                results,
                node.ResultSelectionSet,
                containsErrors));

        // assert
        Assert.Contains("Expected StartArray but found StartObject.", exception.Message);
        Assert.Contains(results[0], store.MemoryOwners);
        Assert.Contains(results[1], store.MemoryOwners);
        Assert.Contains(results[2], store.MemoryOwners);

        if (!containsErrors)
        {
            AssertDataElementStagingCleared(store, results.Length);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(11)]
    [InlineData(64)]
    public void AddPartialResults_Should_ReuseRetainedStaging_When_NoErrorBatchIsWithinLimit(int count)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              field: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateEmptyStore(schema, "{ field }", resultArena, out var resultSelectionSet);
        var first = CreateSourceSchemaResults(sourceArena, count, "warm");
        var second = CreateSourceSchemaResults(sourceArena, count, "final");

        // act
        Assert.True(
            store.AddPartialResults(
                SelectionPath.Root,
                first,
                resultSelectionSet,
                containsErrors: false));

        var staging = GetDataElementStaging(store);
        Assert.Equal(256, staging.Length);
        AssertDataElementStagingCleared(store, count);
        AssertResultsRegisteredInOrder(store, first);

        using (var dirt = CreateSourceSchemaResult(
                   sourceArena,
                   CompactPath.Root,
                   """{"data":{"field":"dirt"}}"""))
        {
            staging.AsSpan(0, count).Fill(dirt.Data);

            Assert.True(
                store.AddPartialResults(
                    SelectionPath.Root,
                    second,
                    resultSelectionSet,
                    containsErrors: false));
        }

        // assert
        Assert.Same(staging, GetDataElementStaging(store));
        AssertDataElementStagingCleared(store, count);
        AssertResultsRegisteredInOrder(store, second);
        Assert.Equal($"{{\"field\":\"final-{count - 1}\"}}", RenderData(store));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddPartialResults_Should_MergeCorrectValue_When_SourcePathHasMultipleSegments(bool containsErrors)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              field: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateEmptyStore(schema, "{ field }", resultArena, out var resultSelectionSet);
        var sourcePath = SelectionPath.Root.AppendField("wrapper").AppendField("nested");

        var results = new SourceSchemaResult[3];
        for (var i = 0; i < results.Length; i++)
        {
            results[i] = CreateSourceSchemaResult(
                sourceArena,
                CompactPath.Root,
                $"{{\"data\":{{\"wrapper\":{{\"nested\":{{\"field\":\"value-{i}\"}}}}}}}}");
        }

        // act
        var added = store.AddPartialResults(sourcePath, results, resultSelectionSet, containsErrors);

        // assert
        Assert.True(added);
        Assert.Equal("{\"field\":\"value-2\"}", RenderData(store));
    }

    [Fact]
    public void AddPartialResults_Should_ClearRetainedStaging_When_DataReadThrows()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              field: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateEmptyStore(schema, "{ field }", resultArena, out var resultSelectionSet);
        var results = CreateSourceSchemaResults(sourceArena, 3, "value");
        results[1].Dispose();

        try
        {
            // act
            Assert.Throws<ObjectDisposedException>(
                () => store.AddPartialResults(
                    SelectionPath.Root,
                    results,
                    resultSelectionSet,
                    containsErrors: false));

            // assert
            AssertDataElementStagingCleared(store, results.Length);
            var memory = Assert.Single(store.MemoryOwners);
            Assert.Same(store.Result, memory);
        }
        finally
        {
            results[0].Dispose();
            results[2].Dispose();
        }
    }

    [Fact]
    public void AddPartialResults_Should_ClearRetainedStaging_When_MergeStopsEarly()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              field: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateEmptyStore(schema, "{ field }", resultArena, out var resultSelectionSet);
        var results = CreateSourceSchemaResults(sourceArena, 3, "value");
        store.Result.Data.Invalidate();

        // act
        var added = store.AddPartialResults(
            SelectionPath.Root,
            results,
            resultSelectionSet,
            containsErrors: false);

        // assert
        Assert.False(added);
        AssertDataElementStagingCleared(store, results.Length);
        AssertResultsRegisteredInOrder(store, results);
        Assert.Equal("{\"field\":null}", RenderData(store));
    }

    [Fact]
    public void AddPartialResults_Should_GrowRetainedStagingGeometrically_When_NoErrorBatchCrossesBoundaries()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              field: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateEmptyStore(schema, "{ field }", resultArena, out var resultSelectionSet);

        // act
        var retained256 = AddBatch(256, "retained256");
        var retained512 = AddBatch(257, "retained512Start");
        var reused512 = AddBatch(512, "retained512End");
        var retained1024 = AddBatch(513, "retained1024Start");
        var reused1024 = AddBatch(1024, "retained1024End");
        var afterFallback = AddBatch(1025, "pooled");

        // assert
        Assert.Equal(256, retained256.Length);
        Assert.Equal(512, retained512.Length);
        Assert.NotSame(retained256, retained512);
        Assert.Same(retained512, reused512);
        Assert.Equal(1024, retained1024.Length);
        Assert.NotSame(retained512, retained1024);
        Assert.Same(retained1024, reused1024);
        Assert.Same(retained1024, afterFallback);
        AssertDataElementStagingCleared(store, retained1024.Length);

        SourceResultElement[] AddBatch(int count, string valuePrefix)
        {
            var results = CreateSourceSchemaResults(sourceArena, count, valuePrefix);
            Assert.True(
                store.AddPartialResults(
                    SelectionPath.Root,
                    results,
                    resultSelectionSet,
                    containsErrors: false));

            var staging = GetDataElementStaging(store);
            AssertDataElementStagingCleared(store, Math.Min(count, staging.Length));
            AssertResultsRegisteredInOrder(store, results);
            Assert.Equal(
                $"{{\"field\":\"{valuePrefix}-{count - 1}\"}}",
                RenderData(store));
            return staging;
        }
    }

    [Fact]
    public void AddErrors_Should_UseAliasesAndPreserveSiblings_When_NonNullFieldNullsParent()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              name: String
              sku: String!
            }
            """);
        var plan = PlanOperation(
            schema,
            "{ aliasedFoos: foos { aliasedId: id name aliasedSku: sku } }");
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));
        var elementSelectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Parse("{ aliasedId: id name aliasedSku: sku }")
                .Definitions
                .OfType<OperationDefinitionNode>()
                .Single()
                .SelectionSet,
            schema);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        var payload =
            """{"data":{"aliasedFoos":[{"name":"one","aliasedSku":"sku-1"},{"aliasedId":"2","name":"two","aliasedSku":"sku-2"}]}}"""u8
                .ToArray();
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        var added = store.AddPartialResults(
            SelectionPath.Root,
            [new SourceSchemaResult(CompactPath.Root, document)],
            node.ResultSelectionSet,
            containsErrors: false);

        var error = ErrorBuilder.New()
            .SetMessage("boom")
            .Build();

        // act
        var completed = store.AddErrors(
            error,
            elementSelectionSet,
            HotChocolate.Path.Root.Append("aliasedFoos").Append(0));

        // assert
        Assert.True(added);
        Assert.True(completed);
        store.Errors!.Select(e => $"{e.Message} at {e.Path?.Print()}").MatchInlineSnapshots(
            [
                "boom at aliasedFoos[0].aliasedId",
                "boom at aliasedFoos[0].name",
                "boom at aliasedFoos[0].aliasedSku"
            ]);
        RenderData(store).MatchInlineSnapshot(
            """
            {"aliasedFoos":[null,{"aliasedId":"2","name":"two","aliasedSku":"sku-2"}]}
            """);
    }

    [Fact]
    public void AddErrors_Should_NullFieldAndPreserveSiblings_When_FieldIsNullable()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foo: Foo
              sibling: String
            }

            type Foo {
              id: ID!
              value: String
            }
            """);
        var plan = PlanOperation(
            schema,
            "{ foo { id value } sibling }");
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));
        var fieldSelectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Parse("{ value }")
                .Definitions
                .OfType<OperationDefinitionNode>()
                .Single()
                .SelectionSet,
            schema);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        var payload =
            """{"data":{"foo":{"id":"1"},"sibling":"sibling"}}"""u8
                .ToArray();
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        var added = store.AddPartialResults(
            SelectionPath.Root,
            [new SourceSchemaResult(CompactPath.Root, document)],
            node.ResultSelectionSet,
            containsErrors: false);

        var error = ErrorBuilder.New()
            .SetMessage("boom")
            .Build();

        // act
        var completed = store.AddErrors(
            error,
            fieldSelectionSet,
            HotChocolate.Path.Root.Append("foo"));

        // assert
        Assert.True(added);
        Assert.True(completed);
        var storedError = Assert.Single(store.Errors!);
        Assert.Equal("boom", storedError.Message);
        Assert.Equal("foo.value", storedError.Path?.Print());
        RenderData(store).MatchInlineSnapshot(
            """
            {"foo":{"id":"1","value":null},"sibling":"sibling"}
            """);
    }

    [Fact]
    public void FinalizeInaccessibleRuntimeTypes_Should_MaskNullableAbstractValue_AndPreserveStoredValue()
    {
        // arrange
        var schema = ComposeInaccessibleAbstractSchema("Foo");
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ value { __typename name } sibling }",
            """{"data":{"value":{"__typename":"Baz","name":"secret"},"sibling":"visible"}}""",
            resultArena,
            sourceArena);

        // act
        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        RenderData(store).MatchInlineSnapshot(
            """
            {"value":null,"sibling":"visible"}
            """);
        var storedValue = store.Result.Data.GetProperty("value");
        Assert.Equal(JsonValueKind.Object, storedValue.ValueKind);
        Assert.Equal("Baz", storedValue.GetProperty("__typename").AssertString());
        Assert.Equal("secret", storedValue.GetProperty("name").AssertString());
        Assert.Null(store.Errors);
    }

    [Fact]
    public void FinalizeInaccessibleRuntimeTypes_Should_PropagateThroughNonNullAbstractField()
    {
        // arrange
        var schema = ComposeInaccessibleAbstractSchema("Foo!");
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ value { __typename name } sibling }",
            """{"data":{"value":{"__typename":"Baz","name":"secret"},"sibling":"visible"}}""",
            resultArena,
            sourceArena);

        // act
        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        Assert.Equal("null", RenderData(store));
        Assert.Null(store.Errors);
    }

    [Theory]
    [InlineData("[Foo]", "{\"value\":[null,{\"__typename\":\"Qux\",\"name\":\"visible\"}],\"sibling\":\"visible\"}")]
    [InlineData("[Foo!]", "{\"value\":null,\"sibling\":\"visible\"}")]
    [InlineData("[Foo!]!", "null")]
    public void FinalizeInaccessibleRuntimeTypes_Should_PropagateAccordingToListNullability(
        string fieldType,
        string expected)
    {
        // arrange
        var schema = ComposeInaccessibleAbstractSchema(fieldType);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ value { __typename name } sibling }",
            """
            {"data":{"value":[
              {"__typename":"Baz","name":"secret"},
              {"__typename":"Qux","name":"visible"}],
              "sibling":"visible"}}
            """,
            resultArena,
            sourceArena);

        // act
        store.FinalizeResult(PolicyEvaluationResult.Empty);

        // assert
        Assert.Equal(expected, RenderData(store));
        Assert.Null(store.Errors);
    }

    [Fact]
    public void AddPartialResults_Should_MaskUnknownEnumValue_When_EnumValueIsListElement()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              colors: [Color]
            }

            enum Color {
              RED
              GREEN
              BLUE
            }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();

        // act
        using var store = CreateLiveStore(
            schema,
            "{ colors }",
            """{"data":{"colors":["RED","YELLOW","BLUE"]}}""",
            resultArena,
            sourceArena);

        // assert
        RenderData(store).MatchInlineSnapshot(
            """
            {"colors":["RED",null,"BLUE"]}
            """);
        Assert.Null(store.Errors);
    }

    [Fact]
    public void AddPartialResults_Should_MaskEnumValue_When_PayloadContainsEscapeSequence()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              color: Color
              sibling: String
            }

            enum Color {
              RED
              GREEN
            }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();

        // act
        // the payload spells RED with a JSON escape sequence, which can never match an enum name
        using var store = CreateLiveStore(
            schema,
            "{ color sibling }",
            """{"data":{"color":"R\u0045D","sibling":"visible"}}""",
            resultArena,
            sourceArena);

        // assert
        RenderData(store).MatchInlineSnapshot(
            """
            {"color":null,"sibling":"visible"}
            """);
        Assert.Null(store.Errors);
    }

    [Fact]
    public void AddPartialResults_Should_PreserveNullableObjectLists_When_ListsAreEmptyOrContainNulls()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              empty: [Item]
              allNull: [Item]
              mixed: [Item]
            }
            type Item {
              name: String
            }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();

        // act
        using var store = CreateLiveStore(
            schema,
            "{ empty { name } allNull { name } mixed { label: name } }",
            """
            {"data":{"empty":[],"allNull":[null,null],"mixed":[{"label":"first","ignored":42},null,{"label":"last"}]}}
            """,
            resultArena,
            sourceArena);

        // assert
        Assert.Equal(
            """
            {"empty":[],"allNull":[null,null],"mixed":[{"label":"first"},null,{"label":"last"}]}
            """,
            RenderData(store));
        Assert.Null(store.Errors);
    }

    [Theory]
    [InlineData(
        "[[Int]]",
        """{"data":{"matrix":[[1,2],null,[3,null]]}}""",
        """{"matrix":[[1,2],null,[3,null]]}""")]
    [InlineData(
        "[[Int!]!]",
        """{"data":{"matrix":[[1,2],[3]]}}""",
        """{"matrix":[[1,2],[3]]}""")]
    public void AddPartialResults_Should_CompleteNestedLists_When_FieldIsListOfList(
        string fieldType,
        string payload,
        string expected)
    {
        // arrange
        var schema = ComposeSchema(
            $$"""
            # name: test
            type Query {
              matrix: {{fieldType}}
            }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();

        // act
        using var store = CreateLiveStore(
            schema,
            "{ matrix }",
            payload,
            resultArena,
            sourceArena);

        // assert
        Assert.Equal(expected, RenderData(store));
        Assert.Null(store.Errors);
    }

    [Fact]
    public void AddPartialResults_Should_PropagateNullToList_When_NonNullListElementIsNull()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              sibling: String
              tags: [String!]
            }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();

        // act
        // a null element in a non-null element list nulls the nullable list itself
        using var store = CreateLiveStore(
            schema,
            "{ sibling tags }",
            """{"data":{"sibling":"ok","tags":["a",null]}}""",
            resultArena,
            sourceArena);

        // assert
        RenderData(store).MatchInlineSnapshot(
            """
            {"sibling":"ok","tags":null}
            """);
        var error = Assert.Single(store.Errors!);
        Assert.Equal(ErrorCodes.Execution.NonNullViolation, error.Code);
        Assert.Equal("tags[1]", error.Path?.Print());
    }

    [Theory]
    [InlineData("RED", """{"color":"RED","broken":null}""")]
    [InlineData("YELLOW", """{"color":null,"broken":null}""")]
    public void AddPartialResults_Should_CompleteEnumOnSlowPath_When_ErrorTrieIsPresent(
        string enumValue,
        string expected)
    {
        // arrange
        // the error trie disables the scalar fast path, so enums complete on the slow path
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              color: Color
              broken: String
            }

            enum Color {
              RED
              GREEN
            }
            """);
        var plan = PlanOperation(schema, "{ color broken }");
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        var payload = Encoding.UTF8.GetBytes(
            $$"""{"data":{"color":"{{enumValue}}","broken":null},"errors":[{"message":"boom","path":["broken"]}]}""");
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);

        // act
        var added = store.AddPartialResults(
            SelectionPath.Root,
            [new SourceSchemaResult(CompactPath.Root, document)],
            node.ResultSelectionSet,
            containsErrors: true);

        // assert
        Assert.True(added);
        Assert.Equal(expected, RenderData(store));
        Assert.NotNull(store.Errors);
        var error = Assert.Single(store.Errors);
        Assert.Equal("boom", error.Message);
    }

    [Fact]
    public void AddPartialResults_Should_ResolveRuntimeTypes_When_AbstractTypeExceedsTypeNameLookupLimit()
    {
        // arrange
        // Node has five implementers, which exceeds the type name lookup limit,
        // so runtime type resolution goes through the schema lookup fallback.
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              nodes: [Node]
            }

            interface Node {
              common: String
            }

            type A implements Node {
              common: String
              a: String
            }

            type B implements Node {
              common: String
              b: String
            }

            type C implements Node {
              common: String
              c: String
            }

            type D implements Node {
              common: String
              d: String
            }

            type E implements Node {
              common: String
              e: String
            }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();

        // act
        // repeated and alternating type names cover repeat, alternation, and first-seen elements
        using var store = CreateLiveStore(
            schema,
            """
            {
              nodes {
                __typename
                common
                ... on A { a }
                ... on B { b }
                ... on C { c }
              }
            }
            """,
            """
            {"data":{"nodes":[
              {"__typename":"A","common":"1","a":"a-1"},
              {"__typename":"A","common":"2","a":"a-2"},
              {"__typename":"B","common":"3","b":"b-3"},
              {"__typename":"A","common":"4","a":"a-4"},
              {"__typename":"C","common":"5","c":"c-5"}
            ]}}
            """,
            resultArena,
            sourceArena);

        // assert
        RenderData(store).MatchInlineSnapshot(
            """
            {"nodes":[{"__typename":"A","common":"1","a":"a-1"},{"__typename":"A","common":"2","a":"a-2"},{"__typename":"B","common":"3","b":"b-3"},{"__typename":"A","common":"4","a":"a-4"},{"__typename":"C","common":"5","c":"c-5"}]}
            """);
        Assert.Null(store.Errors);
    }

    [Fact]
    public void AddErrors_Should_UseAliasesInErrorPath()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foo: Foo
            }

            type Foo {
              id: ID!
              value: String
            }
            """);
        var plan = PlanOperation(
            schema,
            "{ aliasedFoo: foo { id aliasedValue: value } }");
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));
        var fieldSelectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Parse("{ aliasedValue: value }")
                .Definitions
                .OfType<OperationDefinitionNode>()
                .Single()
                .SelectionSet,
            schema);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        var payload =
            """{"data":{"aliasedFoo":{"id":"1","aliasedValue":"value"}}}"""u8.ToArray();
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        var added = store.AddPartialResults(
            SelectionPath.Root,
            [new SourceSchemaResult(CompactPath.Root, document)],
            node.ResultSelectionSet,
            containsErrors: false);

        var error = ErrorBuilder.New()
            .SetMessage("boom")
            .Build();

        // act
        var completed = store.AddErrors(
            error,
            fieldSelectionSet,
            HotChocolate.Path.Root.Append("aliasedFoo"));

        // assert
        Assert.True(added);
        Assert.True(completed);
        var storedError = Assert.Single(store.Errors!);
        Assert.Equal("aliasedFoo.aliasedValue", storedError.Path?.Print());
    }

    [Fact]
    public void Reset_Should_ClearAccumulatedErrors_When_ReusedForNextEvent()
    {
        // arrange
        var schema = CreateCompositeSchema();
        var plan = PlanOperation(
            schema,
            """
            {
                productBySlug(slug: "1") {
                    id
                }
            }
            """);

        using var initialArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            initialArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        store.AddError(ErrorBuilder.New().SetMessage("event 1").Build());
        var firstError = Assert.Single(store.Errors!);
        Assert.Equal("event 1", firstError.Message);

        // act
        store.Reset(new MemoryArena());

        // assert
        Assert.Empty(store.Errors!);

        store.AddError(ErrorBuilder.New().SetMessage("event 2").Build());
        var secondError = Assert.Single(store.Errors!);
        Assert.Equal("event 2", secondError.Message);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_MergeForwardedVariables_When_RequirementsAreImported()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var imported = CreateVariableValues(
            source,
            CompactPath.Root,
            Field("__fusion_1_id", new StringValueNode("1")),
            Field("__fusion_2_sku", new StringValueNode("sku-1")));

        // act
        var result = target.CreateVariableValueSetsFromSnapshot(
            [imported],
            ImportedKeys("__fusion_1_id", "__fusion_2_sku"),
            [Field("limit", new IntValueNode(10))],
            [Requirement("__fusion_1_id")]);

        // assert
        var entry = Assert.Single(result);
        Assert.Equal(CompactPath.Root, entry.Path);
        Assert.True(entry.AdditionalPaths.IsDefaultOrEmpty);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"limit":10,"__fusion_1_id":"1"}
            """);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_PreserveAdditionalPaths_When_FilteredRequirementsDeduplicate()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var primaryPath = Path(1);
        var primaryAdditionalPath = Path(2);
        var duplicatePath = Path(3);
        var duplicateAdditionalPath = Path(4);

        var first = WithAdditionalPaths(
            CreateVariableValues(
                source,
                primaryPath,
                Field("__fusion_1_id", new StringValueNode("1")),
                Field("__fusion_2_sku", new StringValueNode("sku-1"))),
            primaryAdditionalPath);

        var second = WithAdditionalPaths(
            CreateVariableValues(
                source,
                duplicatePath,
                Field("__fusion_1_id", new StringValueNode("1")),
                Field("__fusion_2_sku", new StringValueNode("sku-2"))),
            duplicateAdditionalPath);

        // act
        var result = target.CreateVariableValueSetsFromSnapshot(
            [first, second],
            ImportedKeys("__fusion_1_id", "__fusion_2_sku"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        var entry = Assert.Single(result);
        Assert.Equal(primaryPath, entry.Path);
        Assert.Equal(
            [primaryAdditionalPath, duplicatePath, duplicateAdditionalPath],
            entry.AdditionalPaths.AsSpan().ToArray());
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_1_id":"1"}
            """);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_CopyCompositeValues_When_ImportedRequirementIsNested()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var imported = CreateVariableValues(
            source,
            CompactPath.Root,
            Field(
                "__fusion_1_filter",
                new ObjectValueNode(
                    Field("tags", new ListValueNode(new StringValueNode("a"), new StringValueNode("b"))),
                    Field("size", new IntValueNode(2)))));

        // act
        var result = target.CreateVariableValueSetsFromSnapshot(
            [imported],
            ImportedKeys("__fusion_1_filter"),
            [],
            [Requirement("__fusion_1_filter")]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_1_filter":{"tags":["a","b"],"size":2}}
            """);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_Throw_When_RequirementWasNotImported()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var imported = CreateVariableValues(
            source,
            CompactPath.Root,
            Field("__fusion_1_id", new StringValueNode("1")));

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => target.CreateVariableValueSetsFromSnapshot(
                [imported],
                ImportedKeys("__fusion_1_id"),
                [],
                [Requirement("__fusion_2_sku")]));

        // assert
        Assert.Equal(
            "A deferred incremental plan fetch references a requirement that was not imported.",
            exception.Message);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_CopyCompositeArrayValues_When_ImportedRequirementIsArray()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var imported = CreateVariableValues(
            source,
            CompactPath.Root,
            Field(
                "__fusion_1_ids",
                new ListValueNode(
                    new ObjectValueNode(
                        Field("id", new StringValueNode("a")),
                        Field("kind", new StringValueNode("X"))),
                    new ObjectValueNode(
                        Field("id", new StringValueNode("b")),
                        Field("kind", new StringValueNode("Y"))))));

        // act
        var result = target.CreateVariableValueSetsFromSnapshot(
            [imported],
            ImportedKeys("__fusion_1_ids"),
            [],
            [Requirement("__fusion_1_ids")]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_1_ids":[{"id":"a","kind":"X"},{"id":"b","kind":"Y"}]}
            """);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_CopyValueAcrossChunks_When_ValueSpansChunkBoundary()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        // The value alone exceeds one 128KB ChunkedArrayWriter chunk so the
        // imported entry's JsonSegment spans more than one chunk.
        var largeValue = new string('a', 200_000);
        var imported = CreateVariableValues(
            source,
            CompactPath.Root,
            Field("__fusion_1_blob", new StringValueNode(largeValue)));

        // act
        var result = target.CreateVariableValueSetsFromSnapshot(
            [imported],
            ImportedKeys("__fusion_1_blob"),
            [],
            [Requirement("__fusion_1_blob")]);

        // assert
        var entry = Assert.Single(result);
        using var document = JsonDocument.Parse(entry.Values.AsSequence());
        Assert.Equal(largeValue, document.RootElement.GetProperty("__fusion_1_blob").GetString());
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_MatchPropertyName_When_PropertyNameSpansChunkBoundary()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        // Pad the source writer so the next entry's property name straddles
        // a 128KB ChunkedArrayWriter chunk boundary.
        PadSourceWriterTo(source, position: 131_065);

        var imported = CreateVariableValues(
            source,
            CompactPath.Root,
            Field("__fusion_1_id", new StringValueNode("1")));

        // act
        var result = target.CreateVariableValueSetsFromSnapshot(
            [imported],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_1_id":"1"}
            """);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_EmitInRequestedOrder_When_ImportedSnapshotOrderDiffers()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        // Imported snapshot has properties in order a, b, c.
        var imported = CreateVariableValues(
            source,
            CompactPath.Root,
            Field("__fusion_1_a", new StringValueNode("aa")),
            Field("__fusion_2_b", new StringValueNode("bb")),
            Field("__fusion_3_c", new StringValueNode("cc")));

        // act
        // Requirements are passed in c, a, b order; output must follow this order.
        var result = target.CreateVariableValueSetsFromSnapshot(
            [imported],
            ImportedKeys("__fusion_1_a", "__fusion_2_b", "__fusion_3_c"),
            [],
            [
                Requirement("__fusion_3_c"),
                Requirement("__fusion_1_a"),
                Requirement("__fusion_2_b")
            ]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_3_c":"cc","__fusion_1_a":"aa","__fusion_2_b":"bb"}
            """);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_ReturnEmpty_When_ImportedEntriesIsEmpty()
    {
        // arrange
        using var arena = new MemoryArena();
        using var target = CreateSnapshotStore(arena);

        // act
        var result = target.CreateVariableValueSetsFromSnapshot(
            [],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        Assert.True(result.IsDefaultOrEmpty);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_SkipEmptyEntries_When_EntryValuesIsEmpty()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var realEntry = CreateVariableValues(
            source,
            CompactPath.Root,
            Field("__fusion_1_id", new StringValueNode("1")));

        // act
        // VariableValues.Empty has IsEmpty == true (default JsonSegment) and is skipped.
        var result = target.CreateVariableValueSetsFromSnapshot(
            [VariableValues.Empty, realEntry],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_1_id":"1"}
            """);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_ReinitializeDeduplicationTable_When_Reused()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var firstEntries = new[]
        {
            CreateVariableValues(
                source,
                Path(1),
                Field("__fusion_1_id", new StringValueNode("shared"))),
            CreateVariableValues(
                source,
                Path(2),
                Field("__fusion_1_id", new StringValueNode("first-only")))
        };
        var secondEntries = new[]
        {
            CreateVariableValues(
                source,
                Path(3),
                Field("__fusion_1_id", new StringValueNode("shared"))),
            CreateVariableValues(
                source,
                Path(4),
                Field("__fusion_1_id", new StringValueNode("second-only")))
        };

        // act
        var first = target.CreateVariableValueSetsFromSnapshot(
            [.. firstEntries],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);
        var second = target.CreateVariableValueSetsFromSnapshot(
            [.. secondEntries],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        ("first:\n" + Normalize(first) + "\nsecond:\n" + Normalize(second)).MatchInlineSnapshot(
            """
            first:
            path=[1]; additional=[]; values={"__fusion_1_id":"shared"}
            path=[2]; additional=[]; values={"__fusion_1_id":"first-only"}
            second:
            path=[3]; additional=[]; values={"__fusion_1_id":"shared"}
            path=[4]; additional=[]; values={"__fusion_1_id":"second-only"}
            """);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_ReinitializeDeduplicationTable_When_SparseTrackingOverflows()
    {
        // arrange
        const int entryCount = 17;
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var entries = new VariableValues[entryCount];

        for (var i = 0; i < entries.Length; i++)
        {
            entries[i] = CreateVariableValues(
                source,
                Path(i + 1),
                Field("__fusion_1_id", new StringValueNode($"value-{i}")));
        }

        var reusedEntry = CreateVariableValues(
            source,
            Path(101),
            Field("__fusion_1_id", new StringValueNode("value-16")));

        // act
        var overflowed = target.CreateVariableValueSetsFromSnapshot(
            [.. entries],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);
        var reused = target.CreateVariableValueSetsFromSnapshot(
            [reusedEntry],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        var expected = Enumerable
            .Range(0, entryCount)
            .Select(static i =>
                $"path=[{i + 1}]; additional=[]; values={{\"__fusion_1_id\":\"value-{i}\"}}")
            .Append(
                "path=[101]; additional=[]; values={\"__fusion_1_id\":\"value-16\"}")
            .ToArray();
        var actual = overflowed
            .Concat(reused)
            .Select(Describe)
            .ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_ReinitializeDeduplicationTable_When_GrowthIsFollowedByReuse()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        // The serialized values have distinct hashes. The eight values after the first fill a bucket and
        // its neighbor, so the last value makes the table of sixteen buckets grow.
        string[] values =
        [
            "value-1", "value-0", "value-19", "value-27", "value-28",
            "value-35", "value-36", "value-43", "value-44", "value-52"
        ];
        var entries = new VariableValues[values.Length];
        var reusedEntries = new VariableValues[values.Length];

        for (var i = 0; i < entries.Length; i++)
        {
            entries[i] = CreateVariableValues(
                source,
                Path(i + 1),
                Field("__fusion_1_id", new StringValueNode(values[i])));
            reusedEntries[i] = CreateVariableValues(
                source,
                Path(i + 101),
                Field("__fusion_1_id", new StringValueNode(values[i])));
        }

        // act
        var grown = target.CreateVariableValueSetsFromSnapshot(
            [.. entries],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);
        var reused = target.CreateVariableValueSetsFromSnapshot(
            [.. reusedEntries],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        var expected = values
            .Select(static value => $"{{\"__fusion_1_id\":\"{value}\"}}")
            .Concat(values.Select(static value => $"{{\"__fusion_1_id\":\"{value}\"}}"))
            .ToArray();
        var actual = grown
            .Select(static entry => Normalize(entry.Values))
            .Concat(reused.Select(static entry => Normalize(entry.Values)))
            .ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_MergeEqualValues_When_FiveValuesShareABucket()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        // The serialized values have distinct hashes that share a bucket of four entries.
        string[] values = ["value-58", "value-106", "value-191", "value-227", "value-310"];
        var entries = new VariableValues[values.Length * 2];

        for (var i = 0; i < entries.Length; i++)
        {
            entries[i] = CreateVariableValues(
                source,
                Path(i + 1),
                Field("__fusion_1_id", new StringValueNode(values[i % values.Length])));
        }

        // act
        var result = target.CreateVariableValueSetsFromSnapshot(
            [.. entries],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        var expected = values
            .Select(static (value, i) =>
                $"path=[{i + 1}]; additional=[{i + 6}]; values={{\"__fusion_1_id\":\"{value}\"}}")
            .ToArray();

        Assert.Equal(expected, result.Select(Describe).ToArray());
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_ReinitializeDeduplicationTable_When_PreviousCallThrows()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);
        using var malformedWriter = new ChunkedArrayWriter();

        var valid = CreateVariableValues(
            source,
            Path(1),
            Field("__fusion_1_id", new StringValueNode("shared")));
        var malformedJson = """{"__fusion_1_id":"""u8;
        malformedJson.CopyTo(malformedWriter.GetSpan(malformedJson.Length));
        malformedWriter.Advance(malformedJson.Length);
        var malformed = new VariableValues(
            Path(2),
            JsonSegment.Create(malformedWriter.GetSequence(0, malformedJson.Length)));

        Assert.ThrowsAny<JsonException>(
            () => target.CreateVariableValueSetsFromSnapshot(
                [valid, malformed],
                ImportedKeys("__fusion_1_id"),
                [],
                [Requirement("__fusion_1_id")]));

        // act
        var healed = target.CreateVariableValueSetsFromSnapshot(
            [valid],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        Normalize(healed).MatchInlineSnapshot(
            """
            path=[1]; additional=[]; values={"__fusion_1_id":"shared"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_ShipNestedNull_When_NonNullInputFieldValueIsNull()
    {
        // arrange
        // The requirement map projects 'name' into the non-null input field
        // 'FooKeyInput.name', but nested input-object field nullability is not
        // enforced during projection, so the null value ships and the downstream
        // subgraph owns it. No element is skipped.
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
              fooByKey(key: FooKeyInput): Foo
            }

            type Foo {
              id: ID!
              name: String
            }

            input FooKeyInput {
              name: String!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id name } }",
            """{"data":{"foos":[{"id":"1","name":null},{"id":"2","name":"n"}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [Requirement("__fusion_1_key", "{ name }", new NamedTypeNode("FooKeyInput"))]);

        // assert
        Assert.Collection(
            result,
            entry => Normalize(entry.Values).MatchInlineSnapshot(
                """
                {"__fusion_1_key":{"name":null}}
                """),
            entry => Normalize(entry.Values).MatchInlineSnapshot(
                """
                {"__fusion_1_key":{"name":"n"}}
                """));
    }

    [Fact]
    public void CreateVariableValueSets_Should_WriteForwardedVariablesForEveryEntity_When_RequestHasForwardedVariables()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id } }",
            """{"data":{"foos":[{"id":"1"},{"id":"2"},{"id":"3"}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [
                Field("first", new IntValueNode(10)),
                Field("filter", new ObjectValueNode(Field("name", new StringValueNode("a\"b"))))
            ],
            [Requirement("__fusion_1_id", "id", new NamedTypeNode("ID"))]);

        // assert
        result.Select(entry => Normalize(entry.Values)).MatchInlineSnapshots(
            [
                """
                {"first":10,"filter":{"name":"a\u0022b"},"__fusion_1_id":"1"}
                """,
                """
                {"first":10,"filter":{"name":"a\u0022b"},"__fusion_1_id":"2"}
                """,
                """
                {"first":10,"filter":{"name":"a\u0022b"},"__fusion_1_id":"3"}
                """
            ]);
    }

    [Fact]
    public void CreateVariableValueSets_Should_WriteForwardedVariables_When_RequestHasSingleEntity()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id } }",
            """{"data":{"foos":[{"id":"1"}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [
                Field("first", new IntValueNode(10)),
                Field("filter", new ObjectValueNode(Field("name", new StringValueNode("a\"b"))))
            ],
            [Requirement("__fusion_1_id", "id", new NamedTypeNode("ID"))]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"first":10,"filter":{"name":"a\u0022b"},"__fusion_1_id":"1"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_WriteForwardedVariablesForRemainingEntities_When_FirstEntityFailsRequirement()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id } }",
            """{"data":{"foos":[{"id":null},{"id":"2"},{"id":"3"}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [Field("first", new IntValueNode(10))],
            [Requirement("__fusion_1_id", "id", new NonNullTypeNode(new NamedTypeNode("ID")))]);

        // assert
        result.Select(entry => Normalize(entry.Values)).MatchInlineSnapshots(
            [
                """
                {"first":10,"__fusion_1_id":"2"}
                """,
                """
                {"first":10,"__fusion_1_id":"3"}
                """
            ]);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_WriteForwardedVariablesForEveryEntry_When_MultipleEntriesAreImported()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var first = CreateVariableValues(source, Path(1), Field("__fusion_1_id", new StringValueNode("1")));
        var second = CreateVariableValues(source, Path(2), Field("__fusion_1_id", new StringValueNode("2")));
        var third = CreateVariableValues(source, Path(3), Field("__fusion_1_id", new StringValueNode("3")));

        // act
        var result = target.CreateVariableValueSetsFromSnapshot(
            [first, second, third],
            ImportedKeys("__fusion_1_id"),
            [
                Field("first", new IntValueNode(10)),
                Field("filter", new ObjectValueNode(Field("name", new StringValueNode("a\"b"))))
            ],
            [Requirement("__fusion_1_id")]);

        // assert
        result.Select(entry => Normalize(entry.Values)).MatchInlineSnapshots(
            [
                """
                {"first":10,"filter":{"name":"a\u0022b"},"__fusion_1_id":"1"}
                """,
                """
                {"first":10,"filter":{"name":"a\u0022b"},"__fusion_1_id":"2"}
                """,
                """
                {"first":10,"filter":{"name":"a\u0022b"},"__fusion_1_id":"3"}
                """
            ]);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_WriteForwardedVariables_When_StoreIsReusedAfterLargeInputWasCleaned()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var first = CreateVariableValues(source, Path(1), Field("__fusion_1_id", new StringValueNode("1")));
        var second = CreateVariableValues(source, Path(2), Field("__fusion_1_id", new StringValueNode("2")));

        // a forwarded value above the retained capacity grows the forwarded variable buffer, so Clean releases it
        var payload = new string('a', 40_000);

        var largeValues = target.CreateVariableValueSetsFromSnapshot(
                [first, second],
                ImportedKeys("__fusion_1_id"),
                [Field("payload", new StringValueNode(payload))],
                [Requirement("__fusion_1_id")])
            .Select(entry => Normalize(entry.Values))
            .ToArray();

        target.Clean(maxCollectTargetRetainLength: 256, maxDictionaryRetainCapacity: 256);
        using var nextArena = new MemoryArena();
        InitializeSnapshotStore(target, nextArena);

        // act
        var result = target.CreateVariableValueSetsFromSnapshot(
            [first, second],
            ImportedKeys("__fusion_1_id"),
            [Field("first", new IntValueNode(10))],
            [Requirement("__fusion_1_id")]);

        // assert
        string[] expectedLargeValues =
        [
            $$"""{"payload":"{{payload}}","__fusion_1_id":"1"}""",
            $$"""{"payload":"{{payload}}","__fusion_1_id":"2"}"""
        ];
        Assert.Equal(expectedLargeValues, largeValues);

        result.Select(entry => Normalize(entry.Values)).MatchInlineSnapshots(
            [
                """
                {"first":10,"__fusion_1_id":"1"}
                """,
                """
                {"first":10,"__fusion_1_id":"2"}
                """
            ]);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_ReuseValueSetArray_When_StoreIsCleanedAndReused()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var first = CreateVariableValues(source, Path(1), Field("__fusion_1_id", new StringValueNode("1")));
        var second = CreateVariableValues(source, Path(2), Field("__fusion_1_id", new StringValueNode("2")));

        var firstRequest = target.CreateVariableValueSetsFromSnapshot(
            [first, second],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);
        var firstRequestArray = ImmutableCollectionsMarshal.AsArray(firstRequest);

        target.Clean(maxCollectTargetRetainLength: 256, maxDictionaryRetainCapacity: 256);
        using var nextArena = new MemoryArena();
        InitializeSnapshotStore(target, nextArena);

        // act
        var secondRequest = target.CreateVariableValueSetsFromSnapshot(
            [second, first],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        Assert.Same(firstRequestArray, ImmutableCollectionsMarshal.AsArray(secondRequest));
        Normalize(secondRequest).MatchInlineSnapshot(
            """
            path=[2]; additional=[]; values={"__fusion_1_id":"2"}
            path=[1]; additional=[]; values={"__fusion_1_id":"1"}
            """);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_ReturnDistinctArrays_When_StoreIsNotCleanedBetweenCalls()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var first = CreateVariableValues(source, Path(1), Field("__fusion_1_id", new StringValueNode("1")));
        var second = CreateVariableValues(source, Path(2), Field("__fusion_1_id", new StringValueNode("2")));

        // act
        var firstCall = target.CreateVariableValueSetsFromSnapshot(
            [first, second],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);
        var secondCall = target.CreateVariableValueSetsFromSnapshot(
            [second, first],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        Assert.NotSame(
            ImmutableCollectionsMarshal.AsArray(firstCall),
            ImmutableCollectionsMarshal.AsArray(secondCall));
        new[] { Normalize(firstCall), Normalize(secondCall) }.MatchInlineSnapshots(
            [
                """
                path=[1]; additional=[]; values={"__fusion_1_id":"1"}
                path=[2]; additional=[]; values={"__fusion_1_id":"2"}
                """,
                """
                path=[2]; additional=[]; values={"__fusion_1_id":"2"}
                path=[1]; additional=[]; values={"__fusion_1_id":"1"}
                """
            ]);
    }

    [Fact]
    public void Reset_Should_ReuseEventValueSetArray_When_NextEventCreatesValueSets()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var first = CreateVariableValues(source, Path(1), Field("__fusion_1_id", new StringValueNode("1")));
        var second = CreateVariableValues(source, Path(2), Field("__fusion_1_id", new StringValueNode("2")));

        // the value sets of the subscription setup stay valid for every event
        var setup = target.CreateVariableValueSetsFromSnapshot(
            [first, second],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        target.Reset(new MemoryArena());
        var firstEvent = target.CreateVariableValueSetsFromSnapshot(
            [first, second],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);
        var firstEventArray = ImmutableCollectionsMarshal.AsArray(firstEvent);

        // the first event completes and hands its memory to its result
        var eventMemory = target.MemoryOwners.ToArray();
        target.MemoryOwners.Clear();
        Array.ForEach(eventMemory, static memory => memory.Dispose());

        // act
        target.Reset(new MemoryArena());
        var secondEvent = target.CreateVariableValueSetsFromSnapshot(
            [second, first],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        Assert.Same(firstEventArray, ImmutableCollectionsMarshal.AsArray(secondEvent));
        Assert.NotSame(ImmutableCollectionsMarshal.AsArray(setup), firstEventArray);
        new[] { Normalize(setup), Normalize(secondEvent) }.MatchInlineSnapshots(
            [
                """
                path=[1]; additional=[]; values={"__fusion_1_id":"1"}
                path=[2]; additional=[]; values={"__fusion_1_id":"2"}
                """,
                """
                path=[2]; additional=[]; values={"__fusion_1_id":"2"}
                path=[1]; additional=[]; values={"__fusion_1_id":"1"}
                """
            ]);
    }

    [Fact]
    public void Clean_Should_ClearAndDropValueSetArray_When_ArrayExceedsRetainedEntryLimit()
    {
        // arrange
        const int entryCount = 257;
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);

        var entries = new VariableValues[entryCount];

        for (var i = 0; i < entries.Length; i++)
        {
            entries[i] = CreateVariableValues(
                source,
                Path(i + 1),
                Field("__fusion_1_id", new StringValueNode($"value-{i}")));
        }

        var firstRequest = target.CreateVariableValueSetsFromSnapshot(
            [.. entries],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);
        var firstRequestArray = ImmutableCollectionsMarshal.AsArray(firstRequest)!;

        // act
        target.Clean(maxCollectTargetRetainLength: 256, maxDictionaryRetainCapacity: 256);
        using var nextArena = new MemoryArena();
        InitializeSnapshotStore(target, nextArena);
        var secondRequest = target.CreateVariableValueSetsFromSnapshot(
            [.. entries],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        Assert.Equal(new VariableValues[entryCount], firstRequestArray);
        Assert.NotSame(firstRequestArray, ImmutableCollectionsMarshal.AsArray(secondRequest));
        Assert.Equal(entryCount, secondRequest.Length);
    }

    [Fact]
    public void Clean_Should_TrimReturnedValueSetArrays_When_EveryLeasedArrayWasReturned()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
              bars: [Foo]
            }

            type Foo {
              key: String
              name: String
            }
            """);
        var plan = PlanOperation(schema, "{ foos { key name } bars { key name } }");
        var node = (OperationExecutionNode)plan.RootNodes.Single();
        var requirement = Requirement("__fusion_1_key", "key", new NamedTypeNode("String"));
        var foos = SelectionPath.Root.AppendField("foos");
        var bars = SelectionPath.Root.AppendField("bars");
        var candidates = new EntityReuseCandidateList([bars], ["name"], ["key"], []);

        // every foo has a bar with the same key, so the lookup for the foos returns both of its
        // value set arrays, which hold 300 entries together
        var foosJson = string.Join(",", Enumerable.Range(0, 100).Select(i => $$"""{"key":"{{i}}","name":"foo"}"""));
        var barsJson = string.Join(",", Enumerable.Range(0, 200).Select(i => $$"""{"key":"{{i}}","name":"bar"}"""));
        var payload = Encoding.UTF8.GetBytes($$$"""{"data":{"foos":[{{{foosJson}}}],"bars":[{{{barsJson}}}]}}""");

        using var sourceArena = new MemoryArena();
        using var firstArena = new MemoryArena();
        using var secondArena = new MemoryArena();
        using var thirdArena = new MemoryArena();
        using var store = new FetchResultStore();

        // the first request retains the array that the producers of the lookup rent next
        Initialize(firstArena);
        var producerArray = ImmutableCollectionsMarshal.AsArray(store.CreateVariableValueSets(bars, [], [requirement]));
        store.Clean(maxCollectTargetRetainLength: 256, maxDictionaryRetainCapacity: 256);

        Initialize(secondArena);
        var remaining = store.CreateVariableValueSets([foos], [], [requirement], candidates, out var reusedCount);

        // act
        store.Clean(maxCollectTargetRetainLength: 256, maxDictionaryRetainCapacity: 256);
        Initialize(thirdArena);
        var nextProducers = store.CreateVariableValueSets(bars, [], [requirement]);

        // assert
        Assert.Empty(remaining);
        Assert.Equal(100, reusedCount);
        Assert.NotSame(producerArray, ImmutableCollectionsMarshal.AsArray(nextProducers));
        Assert.Equal(200, nextProducers.Length);

        void Initialize(MemoryArena resultArena)
        {
            store.Initialize(
                resultArena,
                schema,
                DefaultErrorHandler.Default,
                plan.Operation,
                ErrorHandlingMode.Propagate,
                includeFlags: default,
                deferFlags: default,
                pathSegmentLocalPoolCapacity: 16);

            var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
            store.AddPartialResults(
                SelectionPath.Root,
                [new SourceSchemaResult(CompactPath.Root, document)],
                node.ResultSelectionSet,
                containsErrors: false);
        }
    }

    [Fact]
    public void Initialize_Should_ApplyErrorHandlingMode_When_StoreIsReusedAfterClean()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              sibling: String
              tags: [String!]
            }
            """);
        var plan = PlanOperation(schema, "{ sibling tags }");
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));

        using var firstArena = new MemoryArena();
        using var secondArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();

        // act
        var propagated = Complete(firstArena, ErrorHandlingMode.Propagate);
        store.Clean(maxCollectTargetRetainLength: 256, maxDictionaryRetainCapacity: 256);
        var nulled = Complete(secondArena, ErrorHandlingMode.Null);

        // assert
        new[] { propagated, nulled }.MatchInlineSnapshots(
            [
                """
                {"sibling":"ok","tags":null}
                """,
                """
                {"sibling":"ok","tags":["a",null]}
                """
            ]);

        string Complete(MemoryArena resultArena, ErrorHandlingMode errorHandlingMode)
        {
            store.Initialize(
                resultArena,
                schema,
                DefaultErrorHandler.Default,
                plan.Operation,
                errorHandlingMode,
                includeFlags: default,
                deferFlags: default,
                pathSegmentLocalPoolCapacity: 16);

            var payload = """{"data":{"sibling":"ok","tags":["a",null]}}"""u8.ToArray();
            var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
            Assert.True(
                store.AddPartialResults(
                    SelectionPath.Root,
                    [new SourceSchemaResult(CompactPath.Root, document)],
                    node.ResultSelectionSet,
                    containsErrors: false));

            return RenderData(store);
        }
    }

    [Fact]
    public void CreateVariableValueSets_Should_ResolveInvariantNames_When_SelectionSetOrdinalsDiffer()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              nodes: [Node]
            }

            interface Node {
              target: Target
            }

            type A implements Node {
              a: String
              target: Target
            }

            type B implements Node {
              target: Target
              b: String
            }

            type Target {
              pad: String
              common: String
              aliasSource: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            """
            {
              nodes {
                __typename
                ... on A {
                  a
                  target {
                    pad
                    common
                    __fusion_internal_alias: aliasSource
                  }
                }
                ... on B {
                  target {
                    __fusion_internal_alias: aliasSource
                    pad
                    common
                  }
                  b
                }
              }
            }
            """,
            """
            {"data":{"nodes":[
              {"__typename":"A","a":"a-0","target":{"pad":"pad-a-0","common":"common-a-0","__fusion_internal_alias":"alias-a-0"}},
              {"__typename":"A","a":"a-1","target":{"pad":"pad-a-1","common":"common-a-1","__fusion_internal_alias":"alias-a-1"}},
              {"__typename":"B","target":{"__fusion_internal_alias":"alias-b-2","pad":"pad-b-2","common":"common-b-2"},"b":"b-2"}
            ]}}
            """,
            resultArena,
            sourceArena);

        var aliasRequirement = new OperationRequirement(
            "__fusion_2_alias",
            new NamedTypeNode("String"),
            SelectionPath.Root,
            new FieldSelectionMapParser("aliasSource").Parse(),
            [],
            "__fusion_internal_alias");

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("nodes").AppendField("target"),
            [],
            [
                Requirement("__fusion_1_common", "common", new NamedTypeNode("String")),
                aliasRequirement
            ]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: nodes[0].target
            Additional paths: []
            Variables: {"__fusion_1_common":"common-a-0","__fusion_2_alias":"alias-a-0"}
            Path: nodes[1].target
            Additional paths: []
            Variables: {"__fusion_1_common":"common-a-1","__fusion_2_alias":"alias-a-1"}
            Path: nodes[2].target
            Additional paths: []
            Variables: {"__fusion_1_common":"common-b-2","__fusion_2_alias":"alias-b-2"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_ResolveHit_When_PreviousSelectionSetMemoizedMiss()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              nodes: [Node]
            }

            interface Node {
              common: String
            }

            type A implements Node {
              common: String
            }

            type B implements Node {
              common: String
              onlyB: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            """
            {
              nodes {
                __typename
                common
                ... on B {
                  onlyB
                }
              }
            }
            """,
            """
            {"data":{"nodes":[
              {"__typename":"A","common":"a-0"},
              {"__typename":"A","common":"a-1"},
              {"__typename":"B","common":"b-2","onlyB":"hit"}
            ]}}
            """,
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("nodes"),
            [],
            [Requirement("__fusion_1_only_b", "onlyB", new NamedTypeNode("String"))]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: nodes[2]
            Additional paths: []
            Variables: {"__fusion_1_only_b":"hit"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_ReadInternalAlias_When_RequirementHasInternalAlias()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { __fusion_internal_id: id } }",
            """{"data":{"foos":[{"__fusion_internal_id":"1"}]}}""",
            resultArena,
            sourceArena);

        var requirement = new OperationRequirement(
            "__fusion_1_id",
            new NamedTypeNode("String"),
            SelectionPath.Root,
            new FieldSelectionMapParser("id").Parse(),
            [],
            "__fusion_internal_id");

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [requirement]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_1_id":"1"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_WriteNullInputField_When_NullableInputFieldValueIsNull()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
              fooByKey(key: FooKeyInput): Foo
            }

            type Foo {
              id: ID!
              name: String
            }

            input FooKeyInput {
              name: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id name } }",
            """{"data":{"foos":[{"id":"1","name":null}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [Requirement("__fusion_1_key", "{ name }", new NamedTypeNode("FooKeyInput"))]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_1_key":{"name":null}}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_SkipElement_When_NonNullRequirementPathResolvesNull()
    {
        // arrange
        // A null intermediate resolves 'brand.name' to null, which cannot
        // satisfy the non-null requirement type.
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              brand: Brand
            }

            type Brand {
              name: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id brand { name } } }",
            """{"data":{"foos":[{"id":"1","brand":null}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [
                Requirement("__fusion_1_bn", "brand.name", new NonNullTypeNode(new NamedTypeNode("String")))
            ]);

        // assert
        Assert.True(result.IsDefaultOrEmpty);
    }

    [Fact]
    public void CreateVariableValueSets_Should_ReadContextFromAncestor_When_TransactionsShareOneUser()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              me: User
            }

            type User {
              userCurrency: Currency
              transactions: [Transaction]
            }

            type Transaction {
              id: ID
            }

            type Currency {
              isoCode: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ me { userCurrency { isoCode } transactions { id } } }",
            """
            {"data":{"me":{
              "userCurrency":{"isoCode":"EUR"},
              "transactions":[{"id":"t1"},{"id":"t2"},{"id":"t3"}]
            }}}
            """,
            resultArena,
            sourceArena);

        var requirement = ContextRequirement(
            "__fusion_1_currency",
            "$userContext.userCurrency.isoCode",
            new NamedTypeNode("String"),
            new RequirementContextRoot("userContext", SelectionPath.Root.AppendField("me"), []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("me").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: me.transactions[0]
            Additional paths: [me.transactions[1], me.transactions[2]]
            Variables: {"__fusion_1_currency":"EUR"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_ReadAliasedContextField_When_ContextPathStartsWithAlias()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              me: User
            }

            type User {
              userCurrency(region: String): Currency
              transactions: [Transaction]
            }

            type Transaction {
              id: ID
            }

            type Currency {
              isoCode: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            """
            {
              me {
                userCurrency { isoCode }
                fusion__requirement_userCurrency_0: userCurrency { isoCode }
                transactions { id }
              }
            }
            """,
            """
            {"data":{"me":{
              "userCurrency":{"isoCode":"EUR"},
              "fusion__requirement_userCurrency_0":{"isoCode":"USD"},
              "transactions":[{"id":"t1"}]
            }}}
            """,
            resultArena,
            sourceArena);

        var requirement = ContextRequirement(
            "__fusion_1_currency",
            "$userContext.fusion__requirement_userCurrency_0.isoCode",
            new NamedTypeNode("String"),
            new RequirementContextRoot("userContext", SelectionPath.Root.AppendField("me"), []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("me").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: me.transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_currency":"USD"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_ReadContextFromDataRoot_When_ContextRootIsTheOperationRoot()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              tenantSettings: TenantSettings
              products: [Product]
            }

            type TenantSettings {
              currency: String
            }

            type Product {
              variants: [Variant]
            }

            type Variant {
              id: ID
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ tenantSettings { currency } products { variants { id } } }",
            """
            {"data":{
              "tenantSettings":{"currency":"EUR"},
              "products":[{"variants":[{"id":"v1"},{"id":"v2"}]}]
            }}
            """,
            resultArena,
            sourceArena);

        var requirement = ContextRequirement(
            "__fusion_1_currency",
            "$tenant.tenantSettings.currency",
            new NamedTypeNode("String"),
            new RequirementContextRoot("tenant", SelectionPath.Root, []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("products").AppendField("variants"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: products[0].variants[0]
            Additional paths: [products[0].variants[1]]
            Variables: {"__fusion_1_currency":"EUR"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_ReadContextOfOwnUser_When_TransactionsBelongToListOfUsers()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              users: [User]
            }

            type User {
              userCurrency: Currency
              transactions: [Transaction]
            }

            type Transaction {
              id: ID
            }

            type Currency {
              isoCode: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ users { userCurrency { isoCode } transactions { id } } }",
            """
            {"data":{"users":[
              {"userCurrency":{"isoCode":"EUR"},"transactions":[{"id":"t1"},{"id":"t2"}]},
              {"userCurrency":{"isoCode":"USD"},"transactions":[{"id":"t3"}]}
            ]}}
            """,
            resultArena,
            sourceArena);

        var requirement = ContextRequirement(
            "__fusion_1_currency",
            "$userContext.userCurrency.isoCode",
            new NamedTypeNode("String"),
            new RequirementContextRoot("userContext", SelectionPath.Root.AppendField("users"), []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("users").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: users[0].transactions[0]
            Additional paths: [users[0].transactions[1]]
            Variables: {"__fusion_1_currency":"EUR"}
            Path: users[1].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_currency":"USD"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_ReadContextOfOwnUser_When_TargetsAtTheSameDepthShareTheRoots()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              users: [User]
            }

            type User {
              userCurrency: Currency
              transactions: [Transaction]
              pending: [Transaction]
            }

            type Transaction {
              id: ID
            }

            type Currency {
              isoCode: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ users { userCurrency { isoCode } transactions { id } pending { id } } }",
            """
            {"data":{"users":[
              {"userCurrency":{"isoCode":"EUR"},"transactions":[{"id":"t1"}],"pending":[{"id":"p1"}]},
              {"userCurrency":{"isoCode":"USD"},"transactions":[{"id":"t2"}],"pending":[{"id":"p2"}]}
            ]}}
            """,
            resultArena,
            sourceArena);

        var requirement = ContextRequirement(
            "__fusion_1_currency",
            "$userContext.userCurrency.isoCode",
            new NamedTypeNode("String"),
            new RequirementContextRoot("userContext", SelectionPath.Root.AppendField("users"), []));

        // act
        var result = store.CreateVariableValueSets(
            [
                SelectionPath.Root.AppendField("users").AppendField("transactions"),
                SelectionPath.Root.AppendField("users").AppendField("pending")
            ],
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: users[0].transactions[0]
            Additional paths: [users[0].pending[0]]
            Variables: {"__fusion_1_currency":"EUR"}
            Path: users[1].transactions[0]
            Additional paths: [users[1].pending[0]]
            Variables: {"__fusion_1_currency":"USD"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_ReturnAllVariableValueSets_When_EntityReuseTargetReadsContextRoots()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              users: [User]
            }

            type User {
              userCurrency: Currency
              transactions: [Transaction]
            }

            type Transaction {
              id: ID
            }

            type Currency {
              isoCode: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ users { userCurrency { isoCode } transactions { id } } }",
            """
            {"data":{"users":[
              {"userCurrency":{"isoCode":"EUR"},"transactions":[{"id":"t1"},{"id":"t2"}]},
              {"userCurrency":{"isoCode":"USD"},"transactions":[{"id":"t3"}]}
            ]}}
            """,
            resultArena,
            sourceArena);

        var transactions = SelectionPath.Root.AppendField("users").AppendField("transactions");
        var candidates = new EntityReuseCandidateList([transactions], ["id"], ["id"], []);
        var requirement = ContextRequirement(
            "__fusion_1_currency",
            "$userContext.userCurrency.isoCode",
            new NamedTypeNode("String"),
            new RequirementContextRoot("userContext", SelectionPath.Root.AppendField("users"), []));

        // act
        var result = store.CreateVariableValueSets(
            [transactions],
            [],
            [requirement],
            candidates,
            out var reusedCount);

        // assert
        Assert.Equal(0, reusedCount);
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: users[0].transactions[0]
            Additional paths: [users[0].transactions[1]]
            Variables: {"__fusion_1_currency":"EUR"}
            Path: users[1].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_currency":"USD"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_CombineContextAndEntityValue_When_MapMixesBoth()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              me: User
            }

            type User {
              userCurrency: Currency
              transactions: [Transaction]
            }

            type Transaction {
              id: ID
              amount: Int
            }

            type Currency {
              isoCode: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ me { userCurrency { isoCode } transactions { id amount } } }",
            """
            {"data":{"me":{
              "userCurrency":{"isoCode":"EUR"},
              "transactions":[{"id":"t1","amount":10},{"id":"t2","amount":20}]
            }}}
            """,
            resultArena,
            sourceArena);

        var requirement = ContextRequirement(
            "__fusion_1_input",
            "{ currency: $userContext.userCurrency.isoCode, amount: amount }",
            new NamedTypeNode("ConversionInput"),
            new RequirementContextRoot("userContext", SelectionPath.Root.AppendField("me"), []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("me").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: me.transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_input":{"currency":"EUR","amount":10}}
            Path: me.transactions[1]
            Additional paths: []
            Variables: {"__fusion_1_input":{"currency":"EUR","amount":20}}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_PreferNearestRoot_When_ItsTypeMatches()
    {
        // arrange
        using var accounts = new AccountStoreFixture();
        var store = accounts.Store;

        var requirement = ContextRequirement(
            "__fusion_1_currency",
            "$ctx.currency.isoCode",
            new NamedTypeNode("String"),
            new RequirementContextRoot(
                "ctx",
                SelectionPath.Root.AppendField("me").AppendField("accounts"),
                ["Savings"]),
            new RequirementContextRoot("ctx", SelectionPath.Root.AppendField("me"), []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("me").AppendField("accounts").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: me.accounts[0].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_currency":"EUR"}
            Path: me.accounts[1].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_currency":"GBP"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_SkipTarget_When_NoContextRootMatchesRuntimeType()
    {
        // arrange
        using var accounts = new AccountStoreFixture();
        var store = accounts.Store;

        var requirement = ContextRequirement(
            "__fusion_1_currency",
            "$ctx.currency.isoCode",
            new NamedTypeNode("String"),
            new RequirementContextRoot(
                "ctx",
                SelectionPath.Root.AppendField("me").AppendField("accounts"),
                ["Savings"]));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("me").AppendField("accounts").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: me.accounts[1].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_currency":"GBP"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_SkipBranch_When_ContextPathTypeDoesNotMatchRoot()
    {
        // arrange
        using var accounts = new AccountStoreFixture();
        var store = accounts.Store;

        var requirement = ContextRequirement(
            "__fusion_1_value",
            "$ctx<Savings>.currency.isoCode | $ctx<Checking>.currency.isoCode",
            new NamedTypeNode("String"),
            new RequirementContextRoot("ctx", SelectionPath.Root.AppendField("me").AppendField("accounts"), []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("me").AppendField("accounts").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: me.accounts[0].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_value":"USD"}
            Path: me.accounts[1].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_value":"GBP"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_WriteNull_When_NullableArgumentHasNoAlternativeForTheContextRoot()
    {
        // arrange
        using var accounts = new AccountStoreFixture();
        var store = accounts.Store;

        var requirement = ContextRequirement(
            "__fusion_1_value",
            "$ctx<Savings>.currency.isoCode",
            new NamedTypeNode("String"),
            new RequirementContextRoot("ctx", SelectionPath.Root.AppendField("me").AppendField("accounts"), []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("me").AppendField("accounts").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: me.accounts[0].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_value":null}
            Path: me.accounts[1].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_value":"GBP"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_SkipTarget_When_NonNullArgumentHasNoAlternativeForTheContextRoot()
    {
        // arrange
        using var accounts = new AccountStoreFixture();
        var store = accounts.Store;

        var requirement = ContextRequirement(
            "__fusion_1_value",
            "$ctx<Savings>.currency.isoCode",
            new NonNullTypeNode(new NamedTypeNode("String")),
            new RequirementContextRoot("ctx", SelectionPath.Root.AppendField("me").AppendField("accounts"), []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("me").AppendField("accounts").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: me.accounts[1].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_value":"GBP"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_WriteNull_When_NullableObjectValueHasNoAlternativeForTheContextRoot()
    {
        // arrange
        using var accounts = new AccountStoreFixture();
        var store = accounts.Store;

        var requirement = ContextRequirement(
            "__fusion_1_value",
            "{ currency: $ctx<Savings>.currency.isoCode }",
            new NamedTypeNode("ConversionInput"),
            new RequirementContextRoot("ctx", SelectionPath.Root.AppendField("me").AppendField("accounts"), []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("me").AppendField("accounts").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: me.accounts[0].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_value":null}
            Path: me.accounts[1].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_value":{"currency":"GBP"}}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_MapThePlainBranch_When_NoContextBranchMatchesTheContextRoot()
    {
        // arrange
        using var accounts = new AccountStoreFixture();
        var store = accounts.Store;

        var requirement = ContextRequirement(
            "__fusion_1_value",
            "$ctx<Savings>.currency.isoCode | id",
            new NonNullTypeNode(new NamedTypeNode("String")),
            new RequirementContextRoot("ctx", SelectionPath.Root.AppendField("me").AppendField("accounts"), []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("me").AppendField("accounts").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: me.accounts[0].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_value":"t1"}
            Path: me.accounts[1].transactions[0]
            Additional paths: []
            Variables: {"__fusion_1_value":"GBP"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_SkipTarget_When_ContextNameHasNoRoot()
    {
        // arrange
        using var accounts = new AccountStoreFixture();
        var store = accounts.Store;

        var requirement = ContextRequirement(
            "__fusion_1_currency",
            "$other.currency.isoCode",
            new NamedTypeNode("String"),
            new RequirementContextRoot("ctx", SelectionPath.Root.AppendField("me"), []));

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("me").AppendField("accounts").AppendField("transactions"),
            [],
            [requirement]);

        // assert
        Assert.True(result.IsDefaultOrEmpty);
    }

    [Fact]
    public void CreateVariableValueSets_Should_MapFromRequirementPath_When_RequirementIsAnchoredBelowTarget()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              products: [Product]
            }

            type Product {
              id: Int!
              details: Details
            }

            type Details {
              weight: Int
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ products { id details { weight } } }",
            """{"data":{"products":[{"id":1,"details":{"weight":10}},{"id":2,"details":{"weight":20}}]}}""",
            resultArena,
            sourceArena);

        var products = SelectionPath.Root.AppendField("products");

        // act
        var result = store.CreateVariableValueSets(
            products,
            [],
            [
                new OperationRequirement(
                    "__fusion_1_id",
                    new NonNullTypeNode(new NamedTypeNode("Int")),
                    products,
                    new FieldSelectionMapParser("id").Parse(),
                    []),
                new OperationRequirement(
                    "__fusion_2_weight",
                    new NamedTypeNode("Int"),
                    products.AppendField("details"),
                    new FieldSelectionMapParser("weight").Parse(),
                    [])
            ]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: products[0]
            Additional paths: []
            Variables: {"__fusion_1_id":1,"__fusion_2_weight":10}
            Path: products[1]
            Additional paths: []
            Variables: {"__fusion_1_id":2,"__fusion_2_weight":20}
            """);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateVariableValueSets_Should_SkipElement_When_RequirementAnchorIsNull(bool nonNullRequirement)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              products: [Product]
            }

            type Product {
              id: Int!
              details: Details
            }

            type Details {
              weight: Int
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ products { id details { weight } } }",
            """{"data":{"products":[{"id":1,"details":{"weight":10}},{"id":2,"details":null}]}}""",
            resultArena,
            sourceArena);

        var products = SelectionPath.Root.AppendField("products");

        // act
        var result = store.CreateVariableValueSets(
            products,
            [],
            [
                new OperationRequirement(
                    "__fusion_1_id",
                    new NonNullTypeNode(new NamedTypeNode("Int")),
                    products,
                    new FieldSelectionMapParser("id").Parse(),
                    []),
                new OperationRequirement(
                    "__fusion_2_weight",
                    nonNullRequirement ? new NonNullTypeNode(new NamedTypeNode("Int")) : new NamedTypeNode("Int"),
                    products.AppendField("details"),
                    new FieldSelectionMapParser("weight").Parse(),
                    [])
            ]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: products[0]
            Additional paths: []
            Variables: {"__fusion_1_id":1,"__fusion_2_weight":10}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_MapFromRequirementPath_When_AnchorIsBelowTypeCondition()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              items: [Item]
            }

            interface Item {
              id: Int!
            }

            type Book implements Item {
              id: Int!
              pages: Int
            }

            type Movie implements Item {
              id: Int!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ items { __typename id ... on Book { pages } } }",
            """{"data":{"items":[{"__typename":"Book","id":1,"pages":100},{"__typename":"Movie","id":2}]}}""",
            resultArena,
            sourceArena);

        var items = SelectionPath.Root.AppendField("items");

        // act
        var result = store.CreateVariableValueSets(
            items,
            [],
            [
                new OperationRequirement(
                    "__fusion_1_pages",
                    new NamedTypeNode("Int"),
                    items.AppendFragment("Book"),
                    new FieldSelectionMapParser("pages").Parse(),
                    [])
            ]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: items[0]
            Additional paths: []
            Variables: {"__fusion_1_pages":100}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_MapFromRequirementPath_When_TargetsAreMerged()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              products: [Product]
              featured: Product
            }

            type Product {
              id: Int!
              details: Details
            }

            type Details {
              weight: Int
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ products { id details { weight } } featured { id details { weight } } }",
            """
            {"data":{
              "products":[{"id":1,"details":{"weight":10}},{"id":2,"details":{"weight":20}}],
              "featured":{"id":3,"details":{"weight":30}}
            }}
            """,
            resultArena,
            sourceArena);

        var products = SelectionPath.Root.AppendField("products");

        // act
        var result = store.CreateVariableValueSets(
            [products, SelectionPath.Root.AppendField("featured")],
            [],
            [
                new OperationRequirement(
                    "__fusion_1_weight",
                    new NamedTypeNode("Int"),
                    products.AppendField("details"),
                    new FieldSelectionMapParser("weight").Parse(),
                    [])
            ]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: products[0]
            Additional paths: []
            Variables: {"__fusion_1_weight":10}
            Path: products[1]
            Additional paths: []
            Variables: {"__fusion_1_weight":20}
            Path: featured
            Additional paths: []
            Variables: {"__fusion_1_weight":30}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_SkipElement_When_RequirementAnchorIsBelowList()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              products: [Product]
            }

            type Product {
              id: Int!
              details: [Details]
            }

            type Details {
              weight: Int
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ products { id details { weight } } }",
            """{"data":{"products":[{"id":1,"details":[{"weight":10},{"weight":20}]}]}}""",
            resultArena,
            sourceArena);

        var products = SelectionPath.Root.AppendField("products");

        // act
        var result = store.CreateVariableValueSets(
            products,
            [],
            [
                new OperationRequirement(
                    "__fusion_1_weight",
                    new NamedTypeNode("Int"),
                    products.AppendField("details"),
                    new FieldSelectionMapParser("weight").Parse(),
                    [])
            ]);

        // assert
        Assert.Empty(result);
    }

    [Fact]
    public void CreateVariableValueSets_Should_SkipElement_When_NonNullListElementValueIsNull()
    {
        // arrange
        // The requirement type '[String!]' does not allow null elements, so the
        // element with a null tag is skipped.
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              tags: [String]
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id tags } }",
            """{"data":{"foos":[{"id":"1","tags":["a",null]},{"id":"2","tags":["b"]}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [
                Requirement(
                    "__fusion_1_tags",
                    "tags",
                    new ListTypeNode(new NonNullTypeNode(new NamedTypeNode("String"))))
            ]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_1_tags":["b"]}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_WriteNullListElement_When_NullableListElementValueIsNull()
    {
        // arrange
        // The requirement type '[String]' allows null elements, so the null
        // tag ships as part of the list value.
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              tags: [String]
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id tags } }",
            """{"data":{"foos":[{"id":"1","tags":["a",null]}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [
                Requirement("__fusion_1_tags", "tags", new ListTypeNode(new NamedTypeNode("String")))
            ]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_1_tags":["a",null]}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_CopyObjectScalarElements_When_RequirementIsObjectValuedScalarList()
    {
        // arrange
        // Elements of a 'JSON' scalar list are JSON objects, which the
        // list-typed requirement routes through the type-aware mapper.
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              dimensions: [JSON!]
            }

            scalar JSON
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id dimensions } }",
            """{"data":{"foos":[{"id":"1","dimensions":[{"width":1},{"height":2}]}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [
                Requirement(
                    "__fusion_1_dims",
                    "dimensions",
                    new ListTypeNode(new NonNullTypeNode(new NamedTypeNode("JSON"))))
            ]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_1_dims":[{"width":1},{"height":2}]}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_CopyObjectScalarValue_When_RequirementPathResolvesObjectValuedScalar()
    {
        // arrange
        // The multi-segment path routes through the type-aware mapper, whose
        // leaf value is a JSON object of the 'JSON' scalar.
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              meta: Meta
            }

            type Meta {
              size: JSON
            }

            scalar JSON
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id meta { size } } }",
            """{"data":{"foos":[{"id":"1","meta":{"size":{"width":1,"height":2}}}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [Requirement("__fusion_1_size", "meta.size", new NamedTypeNode("JSON"))]);

        // assert
        var entry = Assert.Single(result);
        Normalize(entry.Values).MatchInlineSnapshot(
            """
            {"__fusion_1_size":{"width":1,"height":2}}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_AddRepeatedTargetsAsAdditionalPaths_When_RequirementValuesRepeat()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id } }",
            """{"data":{"foos":[{"id":"1"},{"id":"2"},{"id":"1"},{"id":"2"},{"id":"1"}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [Requirement("__fusion_1_id", "id", new NamedTypeNode("ID"))]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: foos[0]
            Additional paths: [foos[2], foos[4]]
            Variables: {"__fusion_1_id":"1"}
            Path: foos[1]
            Additional paths: [foos[3]]
            Variables: {"__fusion_1_id":"2"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_KeepKeysApart_When_StringAndNumberHaveSameText()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id } }",
            """{"data":{"foos":[{"id":"1"},{"id":1},{"id":"1"},{"id":1}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [
                Requirement("__fusion_1_id", "id", new NamedTypeNode("ID"))
            ]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: foos[0]
            Additional paths: [foos[2]]
            Variables: {"__fusion_1_id":"1"}
            Path: foos[1]
            Additional paths: [foos[3]]
            Variables: {"__fusion_1_id":1}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_MatchNullValues_When_RequirementIsNullable()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              key: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { key } }",
            """{"data":{"foos":[{"key":null},{"key":"a"},{"key":null},{"key":"a"}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [
                Requirement("__fusion_1_key", "key", new NamedTypeNode("String"))
            ]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: foos[0]
            Additional paths: [foos[2]]
            Variables: {"__fusion_1_key":null}
            Path: foos[1]
            Additional paths: [foos[3]]
            Variables: {"__fusion_1_key":"a"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_MatchTwoRequirements_When_ValuesRepeat()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              a: String
              b: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { a b } }",
            """{"data":{"foos":[{"a":"ab","b":"c"},{"a":"a","b":"bc"},{"a":"ab","b":"c"},{"a":"a","b":null},{"a":"a","b":null},{"a":"ab","b":"d"}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [
                Requirement("__fusion_1_a", "a", new NamedTypeNode("String")),
                Requirement("__fusion_2_b", "b", new NamedTypeNode("String"))
            ]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: foos[0]
            Additional paths: [foos[2]]
            Variables: {"__fusion_1_a":"ab","__fusion_2_b":"c"}
            Path: foos[1]
            Additional paths: []
            Variables: {"__fusion_1_a":"a","__fusion_2_b":"bc"}
            Path: foos[3]
            Additional paths: [foos[4]]
            Variables: {"__fusion_1_a":"a","__fusion_2_b":null}
            Path: foos[5]
            Additional paths: []
            Variables: {"__fusion_1_a":"ab","__fusion_2_b":"d"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_MatchThreeRequirements_When_ValuesRepeat()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              a: String
              b: String
              c: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { a b c } }",
            """{"data":{"foos":[{"a":"ab","b":"c","c":"x"},{"a":"a","b":"bc","c":"x"},{"a":"ab","b":"c","c":"x"},{"a":"a","b":"b","c":null},{"a":"a","b":"b","c":null},{"a":"ab","b":"c","c":"y"}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [
                Requirement("__fusion_1_a", "a", new NamedTypeNode("String")),
                Requirement("__fusion_2_b", "b", new NamedTypeNode("String")),
                Requirement("__fusion_3_c", "c", new NamedTypeNode("String"))
            ]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: foos[0]
            Additional paths: [foos[2]]
            Variables: {"__fusion_1_a":"ab","__fusion_2_b":"c","__fusion_3_c":"x"}
            Path: foos[1]
            Additional paths: []
            Variables: {"__fusion_1_a":"a","__fusion_2_b":"bc","__fusion_3_c":"x"}
            Path: foos[3]
            Additional paths: [foos[4]]
            Variables: {"__fusion_1_a":"a","__fusion_2_b":"b","__fusion_3_c":null}
            Path: foos[5]
            Additional paths: []
            Variables: {"__fusion_1_a":"ab","__fusion_2_b":"c","__fusion_3_c":"y"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_KeepNumbersApart_When_DigitsShiftBetweenRequirements()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              a: Int
              b: Int
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { a b } }",
            """{"data":{"foos":[{"a":12,"b":3},{"a":1,"b":23},{"a":12,"b":3},{"a":1,"b":23}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [
                Requirement("__fusion_1_a", "a", new NamedTypeNode("Int")),
                Requirement("__fusion_2_b", "b", new NamedTypeNode("Int"))
            ]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: foos[0]
            Additional paths: [foos[2]]
            Variables: {"__fusion_1_a":12,"__fusion_2_b":3}
            Path: foos[1]
            Additional paths: [foos[3]]
            Variables: {"__fusion_1_a":1,"__fusion_2_b":23}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_ContinueKeys_When_NullFollowsFullKeyChunk()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              key: String
            }
            """);

        // 32 keys of 32 bytes (marker, length, quoted 25 character string) fill the first arena segment
        var foos = Enumerable.Range(0, 32)
            .Select(i => $$"""{"key":"{{i:D25}}"}""")
            .Append("""{"key":null}""")
            .Append("""{"key":"last"}""");

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { key } }",
            $$$"""{"data":{"foos":[{{{string.Join(",", foos)}}}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [
                Requirement("__fusion_1_key", "key", new NamedTypeNode("String"))
            ]);

        // assert
        RenderVariableValueSets(store, result.Skip(31)).MatchInlineSnapshot(
            """
            Path: foos[31]
            Additional paths: []
            Variables: {"__fusion_1_key":"0000000000000000000000031"}
            Path: foos[32]
            Additional paths: []
            Variables: {"__fusion_1_key":null}
            Path: foos[33]
            Additional paths: []
            Variables: {"__fusion_1_key":"last"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_MatchKeys_When_KeySpansArenaSegments()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              key: String
            }
            """);

        // keys of 30 bytes (marker, length, quoted 23 character string), so key 34 spans the first segment end
        var foos = Enumerable.Range(0, 35)
            .Append(34)
            .Select(i => $$"""{"key":"{{i:D23}}"}""");

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { key } }",
            $$$"""{"data":{"foos":[{{{string.Join(",", foos)}}}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [
                Requirement("__fusion_1_key", "key", new NamedTypeNode("String"))
            ]);

        // assert
        RenderVariableValueSets(store, result.Skip(34)).MatchInlineSnapshot(
            """
            Path: foos[34]
            Additional paths: [foos[35]]
            Variables: {"__fusion_1_key":"00000000000000000000034"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_WriteKeysToCurrentArena_When_StoreIsResetForNextEvent()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              key: String
            }
            """);
        var plan = PlanOperation(schema, "{ foos { key } }");
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));
        var requirement = Requirement("__fusion_1_key", "key", new NamedTypeNode("String"));

        var firstArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            firstArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);
        AddKeyResults(store, node, sourceArena, count: 1);
        store.CreateVariableValueSets(SelectionPath.Root.AppendField("foos"), [], [requirement]);

        // the first event completes and releases its memory
        var firstEventMemory = store.MemoryOwners.ToArray();
        store.MemoryOwners.Clear();
        store.Reset(new MemoryArena());
        Array.ForEach(firstEventMemory, memory => memory.Dispose());
        firstArena.Dispose();

        // 40 keys of 32 bytes need a second arena segment
        AddKeyResults(store, node, sourceArena, count: 40);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result.Skip(39)).MatchInlineSnapshot(
            """
            Path: foos[39]
            Additional paths: []
            Variables: {"__fusion_1_key":"0000000000000000000000039"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_WriteKeysToCurrentArena_When_StoreIsReusedAfterClean()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              key: String
            }
            """);
        var plan = PlanOperation(schema, "{ foos { key } }");
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));
        var requirement = Requirement("__fusion_1_key", "key", new NamedTypeNode("String"));

        var firstArena = new MemoryArena();
        using var secondArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            firstArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);
        AddKeyResults(store, node, sourceArena, count: 1);
        store.CreateVariableValueSets(SelectionPath.Root.AppendField("foos"), [], [requirement]);
        store.Clean(maxCollectTargetRetainLength: 256, maxDictionaryRetainCapacity: 256);
        firstArena.Dispose();

        store.Initialize(
            secondArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        // 40 keys of 32 bytes need a second arena segment
        AddKeyResults(store, node, sourceArena, count: 40);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [requirement]);

        // assert
        RenderVariableValueSets(store, result.Skip(39)).MatchInlineSnapshot(
            """
            Path: foos[39]
            Additional paths: []
            Variables: {"__fusion_1_key":"0000000000000000000000039"}
            """);
    }

    [Fact]
    public void CreateVariableValueSets_Should_KeepEarlierVariableValues_When_StoreIsResetForNextEvent()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              key: String
            }
            """);
        var plan = PlanOperation(schema, "{ foos { key } }");
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));
        var requirement = Requirement("__fusion_1_key", "key", new NamedTypeNode("String"));

        using var requestArena = new MemoryArena();
        using var eventArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            requestArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);
        AddKeyResults(store, node, sourceArena, count: 1);
        var requestValues = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [requirement]);

        // the subscription setup completes and the first event starts
        var requestMemory = store.MemoryOwners.ToArray();
        store.MemoryOwners.Clear();
        Array.ForEach(requestMemory, memory => memory.Dispose());
        requestArena.Seal();
        store.Reset(eventArena);

        // 40 keys of 32 bytes need a second arena segment
        var foos = Enumerable.Range(0, 40).Select(i => $$"""{"key":"event-{{i:D19}}"}""");
        var payload = Encoding.UTF8.GetBytes($$$"""{"data":{"foos":[{{{string.Join(",", foos)}}}]}}""");
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        Assert.True(
            store.AddPartialResults(
                SelectionPath.Root,
                [new SourceSchemaResult(CompactPath.Root, document)],
                node.ResultSelectionSet,
                containsErrors: false));

        // act
        var eventValues = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [requirement]);

        // assert
        new[] { requestValues[0], eventValues[39] }
            .Select(values => Encoding.UTF8.GetString(values.Values.AsSequence()))
            .MatchInlineSnapshots(
            [
                """{"__fusion_1_key":"0000000000000000000000000"}""",
                """{"__fusion_1_key":"event-0000000000000000039"}"""
            ]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clean_Should_ReleaseArenaPages_When_StoreIsReturnedToPool(bool lastTargetIsDuplicate)
    {
        // arrange
        var (store, page) = CreateCleanedStoreWithAbandonedArena(lastTargetIsDuplicate);
        using var retainedStore = store;

        // act
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // assert
        Assert.False(page.IsAlive);
    }

    [Fact]
    public void Clean_Should_ReleaseCollectedFieldNames_When_ShorterPathWasCollectedAfterShapeChange()
    {
        // arrange
        var (store, fieldName) = CreateCleanedStoreAfterShorterCollection();
        using var retainedStore = store;

        // act
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // assert
        Assert.False(fieldName.IsAlive);
    }

    [Fact]
    public void CreateVariableValueSets_Should_KeepDistinctTargets_When_VariableHashesCollide()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
            }
            """);

        // "Aa" and "BB" have the same hash, so these variable values all share one hash
        string[] ids = ["AaAaAa", "AaAaBB", "AaBBAa", "AaBBBB", "BBAaAa", "AaAaAa"];
        var foos = ids.Select(id => $$"""{"id":"{{id}}"}""");

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id } }",
            $$$"""{"data":{"foos":[{{{string.Join(",", foos)}}}]}}""",
            resultArena,
            sourceArena);

        // act
        var result = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [Requirement("__fusion_1_id", "id", new NamedTypeNode("ID"))]);

        // assert
        RenderVariableValueSets(store, result).MatchInlineSnapshot(
            """
            Path: foos[0]
            Additional paths: [foos[5]]
            Variables: {"__fusion_1_id":"AaAaAa"}
            Path: foos[1]
            Additional paths: []
            Variables: {"__fusion_1_id":"AaAaBB"}
            Path: foos[2]
            Additional paths: []
            Variables: {"__fusion_1_id":"AaBBAa"}
            Path: foos[3]
            Additional paths: []
            Variables: {"__fusion_1_id":"AaBBBB"}
            Path: foos[4]
            Additional paths: []
            Variables: {"__fusion_1_id":"BBAaAa"}
            """);
    }

    [Fact]
    public void AddPartialResult_Should_CompleteTargetsFromRoot_When_LayoutChangedAfterCollection()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              name: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id name } }",
            """{"data":{"foos":[{"id":"1"},{"id":"1"},{"id":"1"}]}}""",
            resultArena,
            sourceArena);
        var entry = Assert.Single(
            store.CreateVariableValueSets(
                SelectionPath.Root.AppendField("foos"),
                [],
                [Requirement("__fusion_1_id", "id", new NamedTypeNode("ID"))]));

        // replace the list so the collected cursors point to detached elements
        var foos = store.Result.Data.GetProperty("foos");
        Assert.True(foos[0].TryGetObjectContext(out var context));
        foos.SetArrayValue(3);
        foos = store.Result.Data.GetProperty("foos");
        foos[0].SetObjectValue(context.SelectionSet!);
        foos[1].SetObjectValue(context.SelectionSet!);
        foos[2].SetObjectValue(context.SelectionSet!);

        var resultSelectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Parse("{ name }")
                .Definitions
                .OfType<OperationDefinitionNode>()
                .Single()
                .SelectionSet,
            schema);
        var payload = """{"data":{"name":"One"}}"""u8.ToArray();
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        var result = new SourceSchemaResult(entry.Path, document, additionalPaths: entry.AdditionalPaths);

        // act
        store.AddPartialResult(SelectionPath.Root, result, resultSelectionSet, containsErrors: false);

        // assert
        RenderData(store).MatchInlineSnapshot(
            """
            {"foos":[{"id":null,"name":"One"},{"id":null,"name":"One"},{"id":null,"name":"One"}]}
            """);
    }

    [Fact]
    public void GetResultPaths_Should_ContinueFromEarlierPath_When_PathExtendsCollectedPath()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              bar: Bar
            }

            type Bar {
              id: ID!
              bazs: [Baz]
            }

            type Baz {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id bar { id bazs { id } } } }",
            """
            {"data":{"foos":[
              {"id":"1","bar":{"id":"b1","bazs":[{"id":"z1"},null,{"id":"z2"}]}},
              {"id":"2","bar":null},
              {"id":"3","bar":{"id":"b3","bazs":[]}}]}}
            """,
            resultArena,
            sourceArena);
        var foos = SelectionPath.Root.AppendField("foos");
        var bars = foos.AppendField("bar");
        var bazs = bars.AppendField("bazs");

        // act
        var collected = new[]
        {
            store.GetResultPaths(bars),
            store.GetResultPaths(bazs),
            store.GetResultPaths(SelectionPath.Parse("$.foos")),
            store.GetResultPaths(SelectionPath.Parse("$.foos.bar.bazs"))
        };

        // assert
        RenderResultPaths(store, collected).MatchInlineSnapshot(
            """
            [foos[0].bar, foos[2].bar]
            [foos[0].bar.bazs[0], foos[0].bar.bazs[2]]
            [foos[0], foos[1], foos[2]]
            [foos[0].bar.bazs[0], foos[0].bar.bazs[2]]
            """);
    }

    [Fact]
    public void GetResultPaths_Should_ReturnObjectsAddedByMerge_When_PathWasCollectedBefore()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              bar: Bar
            }

            type Bar {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id bar { id } } }",
            """{"data":{"foos":[{"id":"1"},{"id":"2"}]}}""",
            resultArena,
            sourceArena);
        var foos = SelectionPath.Root.AppendField("foos");
        var bars = foos.AppendField("bar");
        var before = store.GetResultPaths(bars);
        var resultSelectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Parse("{ bar { id } }")
                .Definitions
                .OfType<OperationDefinitionNode>()
                .Single()
                .SelectionSet,
            schema);
        var payload = """{"data":{"bar":{"id":"b2"}}}"""u8.ToArray();
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        store.AddPartialResult(
            SelectionPath.Root,
            new SourceSchemaResult(store.GetResultPaths(foos)[1], document),
            resultSelectionSet,
            containsErrors: false);

        // act
        var after = store.GetResultPaths(bars);

        // assert
        RenderResultPaths(store, [before, after]).MatchInlineSnapshot(
            """
            []
            [foos[1].bar]
            """);
    }

    [Fact]
    public void GetResultPaths_Should_ReturnNewElements_When_ListWasReplacedAfterCollection()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id } }",
            """{"data":{"foos":[{"id":"1"},{"id":"2"},{"id":"3"}]}}""",
            resultArena,
            sourceArena);
        var path = SelectionPath.Root.AppendField("foos");
        var before = store.GetResultPaths(path);

        var foos = store.Result.Data.GetProperty("foos");
        Assert.True(foos[0].TryGetObjectContext(out var context));
        foos.SetArrayValue(2);
        store.Result.Data.GetProperty("foos")[1].SetObjectValue(context.SelectionSet!);

        // act
        var after = store.GetResultPaths(path);

        // assert
        RenderResultPaths(store, [before, after]).MatchInlineSnapshot(
            """
            [foos[0], foos[1], foos[2]]
            [foos[1]]
            """);
    }

    [Fact]
    public void GetResultPaths_Should_MatchTypeCondition_When_PrefixWasCollectedBefore()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              items: [Item]
            }

            interface Item {
              id: ID!
            }

            type A implements Item {
              id: ID!
              inner: Inner
            }

            type B implements Item {
              id: ID!
            }

            type Inner {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ items { __typename id ... on A { inner { id } } } }",
            """
            {"data":{"items":[
              {"__typename":"A","id":"1","inner":{"id":"i1"}},
              {"__typename":"B","id":"2"},
              {"__typename":"A","id":"3","inner":{"id":"i3"}}]}}
            """,
            resultArena,
            sourceArena);
        var items = SelectionPath.Root.AppendField("items");

        // act
        var collected = new[]
        {
            store.GetResultPaths(items),
            store.GetResultPaths(items.AppendFragment("A").AppendField("inner"))
        };

        // assert
        RenderResultPaths(store, collected).MatchInlineSnapshot(
            """
            [items[0], items[1], items[2]]
            [items[0].inner, items[2].inner]
            """);
    }

    [Fact]
    public void GetResultPaths_Should_SkipObjectsBelowNulledParent_When_LookupErrorPropagatedNull()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              bar: Bar!
            }

            type Bar {
              id: ID!
              name: String!
              qux: Qux
            }

            type Qux {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id bar { id name qux { id } } } }",
            """
            {"data":{"foos":[
              {"id":"1","bar":{"id":"b1","qux":{"id":"q1"}}},
              {"id":"2","bar":{"id":"b2","name":"Two","qux":{"id":"q2"}}}]}}
            """,
            resultArena,
            sourceArena);
        var bars = SelectionPath.Root.AppendField("foos").AppendField("bar");
        var quxs = bars.AppendField("qux");
        var before = store.GetResultPaths(quxs);
        var resultSelectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Parse("{ name }")
                .Definitions
                .OfType<OperationDefinitionNode>()
                .Single()
                .SelectionSet,
            schema);
        // the non-null name invalidates the non-null bar and nulls the first list element
        var payload = """{"data":{"name":null},"errors":[{"message":"boom","path":["name"]}]}"""u8.ToArray();
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        store.AddPartialResult(
            SelectionPath.Root,
            new SourceSchemaResult(store.GetResultPaths(bars)[0], document),
            resultSelectionSet,
            containsErrors: true);

        // act
        var after = store.GetResultPaths(quxs);

        // assert
        RenderResultPaths(store, [before, after]).MatchInlineSnapshot(
            """
            [foos[0].bar.qux, foos[1].bar.qux]
            [foos[1].bar.qux]
            """);
        RenderData(store).MatchInlineSnapshot(
            """
            {"foos":[null,{"id":"2","bar":{"id":"b2","name":"Two","qux":{"id":"q2"}}}]}
            """);
    }

    [Fact]
    public void GetResultPaths_Should_SkipObjectsBelowNulledField_When_LookupRequestFailed()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              bar: Bar
            }

            type Bar {
              id: ID!
              name: String!
              qux: Qux
            }

            type Qux {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id bar { id name qux { id } } } }",
            """
            {"data":{"foos":[
              {"id":"1","bar":{"id":"b1","qux":{"id":"q1"}}},
              {"id":"2","bar":{"id":"b2","name":"Two","qux":{"id":"q2"}}}]}}
            """,
            resultArena,
            sourceArena);
        var bars = SelectionPath.Root.AppendField("foos").AppendField("bar");
        var quxs = bars.AppendField("qux");
        var before = store.GetResultPaths(quxs);
        var resultSelectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Parse("{ name }")
                .Definitions
                .OfType<OperationDefinitionNode>()
                .Single()
                .SelectionSet,
            schema);
        var error = ErrorBuilder.New()
            .SetMessage("boom")
            .Build();
        // the error on the non-null name nulls the nullable bar of the first foo
        store.AddErrors(error, resultSelectionSet, [store.GetResultPaths(bars)[0]]);

        // act
        var after = store.GetResultPaths(quxs);

        // assert
        RenderResultPaths(store, [before, after]).MatchInlineSnapshot(
            """
            [foos[0].bar.qux, foos[1].bar.qux]
            [foos[1].bar.qux]
            """);
        RenderData(store).MatchInlineSnapshot(
            """
            {"foos":[{"id":"1","bar":null},{"id":"2","bar":{"id":"b2","name":"Two","qux":{"id":"q2"}}}]}
            """);
    }

    [Fact]
    public void AdditionalPaths_Should_Throw_When_StoreWasCleaned()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              name: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id name } }",
            """{"data":{"foos":[{"id":"1"},{"id":"1"}]}}""",
            resultArena,
            sourceArena);
        var entry = Assert.Single(
            store.CreateVariableValueSets(
                SelectionPath.Root.AppendField("foos"),
                [],
                [Requirement("__fusion_1_id", "id", new NamedTypeNode("ID"))]));
        store.Clean(maxCollectTargetRetainLength: 256, maxDictionaryRetainCapacity: 256);

        // act
        var exception = Assert.Throws<InvalidOperationException>(() => entry.AdditionalPaths[0]);

        // assert
        Assert.Equal(
            "The paths of lookup targets can only be created while their result document is in use.",
            exception.Message);
    }

    [Fact]
    public void ApplyTo_Should_KeepTargetOrder_When_PathsAndCursorsAreMixed()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              name: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id name } }",
            """{"data":{"foos":[{"id":"1"},{"id":"2"},{"id":"3"}]}}""",
            resultArena,
            sourceArena);
        var foos = store.Result.Data.GetProperty("foos");
        var variableValueSets = new[] { CreateVariableValues(store, foos[0].CompactPath) };
        var accumulator = new AdditionalPathAccumulator(capacityHint: 2);
        accumulator.Add(0, foos[1].CompactPath);
        accumulator.Add(0, foos[2]);

        // act
        accumulator.ApplyTo(variableValueSets, 1, store, store.Result);
        accumulator.Dispose();

        // assert
        RenderVariableValueSets(store, variableValueSets).MatchInlineSnapshot(
            """
            Path: foos[0]
            Additional paths: [foos[1], foos[2]]
            Variables: {}
            """);
    }

    [Fact]
    public void AddPartialResults_Should_CompleteRepeatedTargetsOfEachEntry_When_TargetsAreCurrent()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              name: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id name } }",
            """{"data":{"foos":[{"id":"1"},{"id":"2"},{"id":"1"},{"id":"2"}]}}""",
            resultArena,
            sourceArena);
        var entries = store.CreateVariableValueSets(
            SelectionPath.Root.AppendField("foos"),
            [],
            [Requirement("__fusion_1_id", "id", new NamedTypeNode("ID"))]);
        var resultSelectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Parse("{ name }")
                .Definitions
                .OfType<OperationDefinitionNode>()
                .Single()
                .SelectionSet,
            schema);
        var one = """{"data":{"name":"One"}}"""u8.ToArray();
        var two = """{"data":{"name":"Two"}}"""u8.ToArray();
        SourceSchemaResult[] results =
        [
            new(
                entries[0].Path,
                SourceResultDocument.Parse(sourceArena, one, one.Length),
                additionalPaths: entries[0].AdditionalPaths),
            new(
                entries[1].Path,
                SourceResultDocument.Parse(sourceArena, two, two.Length),
                additionalPaths: entries[1].AdditionalPaths)
        ];
        var layoutVersion = store.Result.LayoutVersion;

        // act
        store.AddPartialResults(SelectionPath.Root, results, resultSelectionSet, containsErrors: false);

        // assert
        Assert.Equal(layoutVersion, store.Result.LayoutVersion);
        RenderData(store).MatchInlineSnapshot(
            """
            {"foos":[{"id":"1","name":"One"},{"id":"2","name":"Two"},{"id":"1","name":"One"},{"id":"2","name":"Two"}]}
            """);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddPartialResult_Should_CompleteRepeatedTargets_When_SourceResultHasErrors(bool duplicatePaths)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              name: String
              code: String
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            "{ foos { id name code } }",
            """{"data":{"foos":[{"id":"1"},{"id":"1"}]}}""",
            resultArena,
            sourceArena);
        var entry = Assert.Single(
            store.CreateVariableValueSets(
                SelectionPath.Root.AppendField("foos"),
                [],
                [Requirement("__fusion_1_id", "id", new NamedTypeNode("ID"))]));

        if (duplicatePaths)
        {
            var second = entry.AdditionalPaths[0];
            entry = WithAdditionalPaths(entry, entry.Path, second, second);
        }
        var resultSelectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Parse("{ name code }")
                .Definitions
                .OfType<OperationDefinitionNode>()
                .Single()
                .SelectionSet,
            schema);
        var payload =
            """{"data":{"name":"One","code":null},"errors":[{"message":"boom","path":["code"]}]}"""u8.ToArray();
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        var result = new SourceSchemaResult(entry.Path, document, additionalPaths: entry.AdditionalPaths);

        // act
        store.AddPartialResult(SelectionPath.Root, result, resultSelectionSet, containsErrors: true);

        // assert
        Assert.Equal(
            ["foos[0].code", "foos[1].code"],
            store.Errors!.Select(error => error.Path!.Print()));
        RenderData(store).MatchInlineSnapshot(
            """
            {"foos":[{"id":"1","name":"One","code":null},{"id":"1","name":"One","code":null}]}
            """);
    }

    [Fact]
    public void CreateVariableValueSetsFromSnapshot_Should_PreserveAdditionalPaths_When_PathsExceedInitialCapacity()
    {
        // arrange
        using var arena = new MemoryArena();
        using var source = CreateSnapshotStore(arena);
        using var target = CreateSnapshotStore(arena);
        var additionalPaths = Enumerable.Range(1, 20).Select(i => Path(i)).ToArray();
        var entry = WithAdditionalPaths(
            CreateVariableValues(source, Path(0), Field("__fusion_1_id", new StringValueNode("1"))),
            additionalPaths);

        // act
        var result = target.CreateVariableValueSetsFromSnapshot(
            [entry],
            ImportedKeys("__fusion_1_id"),
            [],
            [Requirement("__fusion_1_id")]);

        // assert
        Assert.Equal(additionalPaths, Assert.Single(result).AdditionalPaths.AsSpan().ToArray());
    }

    [Theory]
    [InlineData(
        "price",
        "\"price\":899",
        "{\"first\":{\"name\":\"Table\"},\"second\":{\"name\":\"Table\",\"price\":899}}")]
    [InlineData(
        "dimensions { width }",
        "\"dimensions\":{\"width\":120}",
        "{\"first\":{\"name\":\"Table\"},\"second\":{\"name\":\"Table\",\"dimensions\":{\"width\":120}}}")]
    [InlineData(
        "price",
        "\"price\":null",
        "{\"first\":{\"name\":\"Table\"},\"second\":null}")]
    public void AddPartialResult_Should_CompleteAdditionalFields_When_DuplicateTargetsHaveDifferentSelections(
        string additionalSelection,
        string additionalProperty,
        string expected)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              product: Product
            }

            type Product {
              name: String
              price: Int!
              dimensions: Dimensions
            }

            type Dimensions {
              width: Int
            }
            """);
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = CreateLiveStore(
            schema,
            $"{{ first: product {{ name }} second: product {{ name {additionalSelection} }} }}",
            """{"data":{"first":{},"second":{}}}""",
            resultArena,
            sourceArena);
        var first = store.Result.Data.GetProperty("first").CompactPath;
        var second = store.Result.Data.GetProperty("second").CompactPath;
        var resultSelectionSet = ResultSelectionSet.Create(
            Utf8GraphQLParser.Parse($"{{ name {additionalSelection} }}")
                .Definitions
                .OfType<OperationDefinitionNode>()
                .Single()
                .SelectionSet,
            schema);
        var payload = Encoding.UTF8.GetBytes($"{{\"data\":{{\"name\":\"Table\",{additionalProperty}}}}}");
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        var result = new SourceSchemaResult(
            first,
            document,
            additionalPaths: new CompactPathSegment([second], 0, 1));

        // act
        store.AddPartialResult(SelectionPath.Root, result, resultSelectionSet, containsErrors: false);

        // assert
        Assert.Equal(expected, RenderData(store));
    }

    private sealed class AccountStoreFixture : IDisposable
    {
        private readonly MemoryArena _resultArena = new();
        private readonly MemoryArena _sourceArena = new();

        public AccountStoreFixture()
        {
            var schema = ComposeSchema(
                """
                # name: test
                type Query {
                  me: User
                }

                type User {
                  currency: Currency
                  accounts: [Account]
                }

                interface Account {
                  currency: Currency
                  transactions: [Transaction]
                }

                type Checking implements Account {
                  currency: Currency
                  transactions: [Transaction]
                }

                type Savings implements Account {
                  currency: Currency
                  transactions: [Transaction]
                }

                type Transaction {
                  id: ID
                }

                type Currency {
                  isoCode: String
                }
                """);

            Store = CreateLiveStore(
                schema,
                """
                {
                  me {
                    currency { isoCode }
                    accounts {
                      __typename
                      currency { isoCode }
                      transactions { id }
                    }
                  }
                }
                """,
                """
                {"data":{"me":{
                  "currency":{"isoCode":"EUR"},
                  "accounts":[
                    {"__typename":"Checking","currency":{"isoCode":"USD"},"transactions":[{"id":"t1"}]},
                    {"__typename":"Savings","currency":{"isoCode":"GBP"},"transactions":[{"id":"t2"}]}
                  ]
                }}}
                """,
                _resultArena,
                _sourceArena);
        }

        public FetchResultStore Store { get; }

        public void Dispose()
        {
            Store.Dispose();
            _resultArena.Dispose();
            _sourceArena.Dispose();
        }
    }

    private static OperationRequirement ContextRequirement(
        string key,
        string map,
        ITypeNode type,
        params RequirementContextRoot[] contextRoots)
        => new(
            key,
            type,
            SelectionPath.Root,
            new FieldSelectionMapParser(map).Parse(),
            [.. contextRoots]);

    private static FetchResultStore CreateLiveStore(
        FusionSchemaDefinition schema,
        string operationText,
        string payloadJson,
        MemoryArena resultArena,
        MemoryArena sourceArena)
    {
        var plan = PlanOperation(schema, operationText);
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));
        var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        var payload = Encoding.UTF8.GetBytes(payloadJson);
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        var result = new SourceSchemaResult(CompactPath.Root, document);
        var added = store.AddPartialResults(
            SelectionPath.Root,
            [result],
            node.ResultSelectionSet,
            result.HasErrors);
        Assert.True(added);

        return store;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (FetchResultStore Store, WeakReference Page) CreateCleanedStoreWithAbandonedArena(
        bool lastTargetIsDuplicate)
    {
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              key: String
            }
            """);
        var plan = PlanOperation(schema, "{ foos { key } }");
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));
        var requirement = Requirement("__fusion_1_key", "key", new NamedTypeNode("String"));

        // the request arena is disposed without being sealed, so its pages are left to the GC
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        // 16 keys of 600 KB fill several arena pages with variables and leaf keys; the key of a
        // duplicate last target takes the last pages, which only the leaf key writer holds
        var foos = Enumerable.Range(0, 16)
            .Concat(lastTargetIsDuplicate ? [15] : [])
            .Select(i => $$"""{"key":"{{i}}{{new string('x', 600_000)}}"}""");
        var payload = Encoding.UTF8.GetBytes($$$"""{"data":{"foos":[{{{string.Join(",", foos)}}}]}}""");
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        Assert.True(
            store.AddPartialResults(
                SelectionPath.Root,
                [new SourceSchemaResult(CompactPath.Root, document)],
                node.ResultSelectionSet,
                containsErrors: false));
        store.CreateVariableValueSets(SelectionPath.Root.AppendField("foos"), [], [requirement]);

        var page = new WeakReference(resultArena.Rent(0).Buffer);
        store.Clean(maxCollectTargetRetainLength: 256, maxDictionaryRetainCapacity: 256);
        return (store, page);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (FetchResultStore Store, WeakReference FieldName) CreateCleanedStoreAfterShorterCollection()
    {
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              foos: [Foo]
            }

            type Foo {
              id: ID!
              bar: Bar
            }

            type Bar {
              id: ID!
            }
            """);

        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        var store = CreateLiveStore(
            schema,
            "{ foos { id bar { id } } }",
            """{"data":{"foos":[{"id":"1","bar":{"id":"b1"}},{"id":"2","bar":{"id":"b2"}}]}}""",
            resultArena,
            sourceArena);

        // a field name instance that only the store can keep alive after this method returns
        var barName = new string("bar".AsSpan());
        var foos = SelectionPath.Root.AppendField("foos");
        Assert.Equal(2, store.GetResultPaths(foos.AppendField(barName)).Length);
        store.Result.Data.GetProperty("foos").SetArrayValue(1);
        Assert.Empty(store.GetResultPaths(foos));

        var fieldName = new WeakReference(barName);
        store.Clean(maxCollectTargetRetainLength: 256, maxDictionaryRetainCapacity: 256);
        return (store, fieldName);
    }

    private static void AddKeyResults(
        FetchResultStore store,
        OperationExecutionNode node,
        MemoryArena sourceArena,
        int count)
    {
        var foos = Enumerable.Range(0, count).Select(i => $$"""{"key":"{{i:D25}}"}""");
        var payload = Encoding.UTF8.GetBytes($$$"""{"data":{"foos":[{{{string.Join(",", foos)}}}]}}""");
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        var added = store.AddPartialResults(
            SelectionPath.Root,
            [new SourceSchemaResult(CompactPath.Root, document)],
            node.ResultSelectionSet,
            containsErrors: false);
        Assert.True(added);
    }

    private static FetchResultStore CreateEmptyStore(
        FusionSchemaDefinition schema,
        string operationText,
        MemoryArena resultArena,
        out ResultSelectionSet resultSelectionSet)
    {
        var plan = PlanOperation(schema, operationText);
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));
        resultSelectionSet = node.ResultSelectionSet;
        return CreateEmptyStore(schema, plan.Operation, resultArena, ErrorHandlingMode.Propagate);
    }

    private static FetchResultStore CreateEmptyStore(
        FusionSchemaDefinition schema,
        Operation operation,
        MemoryArena resultArena,
        ErrorHandlingMode mode)
    {
        var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            operation,
            mode,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);
        return store;
    }

    private static FusionSchemaDefinition ComposeInaccessibleAbstractSchema(string fieldType)
        => ComposeSchema(
            $$"""
            # name: test
            type Query {
              value: {{fieldType}}
              sibling: String
            }

            interface Foo {
              name: String
            }

            type Baz implements Foo @inaccessible {
              name: String
            }

            type Qux implements Foo {
              name: String
            }
            """);

    [Fact]
    public void CreateVariableValueSets_Should_WriteForwardedVariablesAsUtf8_When_ValuesAreEscapedOrNonAscii()
    {
        // arrange
        var schema = ComposeSchema(
            """
            type Query {
              field(text: String, plain: String, color: Color, plainColor: Color, count: Int, ratio: Float): String
            }

            enum Color {
              RED
              GREEN
            }
            """);
        var variableDefinitions = new List<VariableDefinitionNode>
        {
            VariableDefinition("text", "String"),
            VariableDefinition("plain", "String"),
            VariableDefinition("color", "Color"),
            VariableDefinition("plainColor", "Color"),
            VariableDefinition("count", "Int"),
            VariableDefinition("ratio", "Float")
        };
        using var variables = JsonDocument.Parse(
            """
            {
              "text": "café \"quoted\" \\ \n 😀 über",
              "plain": "plain",
              "color": "GREEN",
              "plainColor": "RED",
              "count": 42,
              "ratio": 1.5e3
            }
            """);
        Assert.True(
            VariableCoercionHelper.TryCoerceVariableValues(
                new FeatureProvider(),
                schema,
                variableDefinitions,
                variables.RootElement,
                ignoreAdditionalInputFields: false,
                out var coercedVariableValues,
                out var error),
            error?.Message);
        using var arena = new MemoryArena();
        using var store = CreateSnapshotStore(arena);

        // act
        var result = store.CreateVariableValueSets(
            CompactPath.Root,
            variableDefinitions
                .Select(t => Field(t.Variable.Name.Value, coercedVariableValues[t.Variable.Name.Value].Value))
                .ToArray());

        // assert
        var json = Encoding.UTF8.GetString(result.Values.AsSequence());
        json.MatchInlineSnapshot(
            """
            {"text":"caf\u00E9 \u0022quoted\u0022 \\ \n \uD83D\uDE00 \u00FCber","plain":"plain","color":"GREEN","plainColor":"RED","count":42,"ratio":1.5e3}
            """);
        using var forwarded = JsonDocument.Parse(json);
#if NET9_0_OR_GREATER
        Assert.True(JsonElement.DeepEquals(variables.RootElement, forwarded.RootElement));
#else
        Assert.True(
            JsonNode.DeepEquals(
                JsonNode.Parse(variables.RootElement.GetRawText()),
                JsonNode.Parse(forwarded.RootElement.GetRawText())));
#endif
    }

    private static FetchResultStore CreateSnapshotStore(MemoryArena arena)
    {
        var store = new FetchResultStore();
        InitializeSnapshotStore(store, arena);
        return store;
    }

    private static void InitializeSnapshotStore(FetchResultStore store, MemoryArena arena)
        => store.Initialize(
            arena,
            s_snapshotSchema,
            DefaultErrorHandler.Default,
            s_snapshotOperation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

    private static VariableValues CreateVariableValues(
        FetchResultStore store,
        CompactPath path,
        params ObjectFieldNode[] fields)
        => store.CreateVariableValueSets(path, fields);

    private static VariableValues WithAdditionalPaths(
        VariableValues values,
        params CompactPath[] additionalPaths)
        => values with
        {
            AdditionalPaths = new CompactPathSegment(additionalPaths, 0, additionalPaths.Length)
        };

    private static VariableDefinitionNode VariableDefinition(string name, string typeName)
        => new(null, new VariableNode(name), description: null, new NamedTypeNode(typeName), null, []);

    private sealed class FeatureProvider : IFeatureProvider
    {
        public IFeatureCollection Features { get; } = new FeatureCollection();
    }

    private static ObjectFieldNode Field(string name, IValueNode value)
        => new(name, value);

    private static OperationRequirement Requirement(string key)
        => new(
            key,
            new NamedTypeNode("String"),
            SelectionPath.Root,
            new PathNode(new PathSegmentNode(new FusionNameNode(key))),
            [],
            null);

    private static OperationRequirement Requirement(string key, string map, ITypeNode type)
        => new(
            key,
            type,
            SelectionPath.Root,
            new FieldSelectionMapParser(map).Parse(),
            [],
            null);

    private static HashSet<string> ImportedKeys(params string[] keys)
        => new(keys, StringComparer.Ordinal);

    private static CompactPath Path(params int[] segments)
    {
        var buffer = new int[segments.Length + 1];
        buffer[0] = segments.Length;
        segments.CopyTo(buffer.AsSpan(1));
        return new CompactPath(buffer);
    }

    private static SourceSchemaResult CreateSourceSchemaResult(
        IMemoryArena arena,
        CompactPath path)
    {
        var document = SourceResultDocument.Parse(arena, s_fieldPayload, s_fieldPayload.Length);
        return new SourceSchemaResult(path, document);
    }

    private static SourceSchemaResult CreateSourceSchemaResult(
        IMemoryArena arena,
        CompactPath path,
        string payloadJson)
    {
        var payload = Encoding.UTF8.GetBytes(payloadJson);
        var document = SourceResultDocument.Parse(arena, payload, payload.Length);
        return new SourceSchemaResult(path, document);
    }

    private static SourceSchemaResult[] CreateSourceSchemaResults(
        IMemoryArena arena,
        int count,
        string valuePrefix)
    {
        var results = new SourceSchemaResult[count];

        for (var i = 0; i < results.Length; i++)
        {
            results[i] = CreateSourceSchemaResult(
                arena,
                CompactPath.Root,
                $"{{\"data\":{{\"field\":\"{valuePrefix}-{i}\"}}}}");
        }

        return results;
    }

    private static SourceResultElement[] GetDataElementStaging(FetchResultStore store)
        => Assert.IsType<SourceResultElement[]>(s_dataElementStagingField.GetValue(store));

    private static void AssertDataElementStagingCleared(FetchResultStore store, int count)
    {
        var staging = GetDataElementStaging(store);
        Assert.True(staging.Length >= count);

        for (var i = 0; i < count; i++)
        {
            Assert.Null(staging[i]._parent);
        }
    }

    private static void AssertResultsRegisteredInOrder(
        FetchResultStore store,
        ReadOnlySpan<SourceSchemaResult> results)
    {
        var owners = store.MemoryOwners;
        var offset = owners.Count - results.Length;
        Assert.True(offset >= 0);

        for (var i = 0; i < results.Length; i++)
        {
            Assert.Same(results[i], owners[offset + i]);
        }
    }

    private static string Normalize(JsonSegment segment)
    {
        using var document = JsonDocument.Parse(segment.AsSequence());
        return JsonSerializer.Serialize(document.RootElement);
    }

    private static string Normalize(IEnumerable<VariableValues> entries)
        => string.Join("\n", entries.Select(Describe));

    private static string Describe(VariableValues entry)
    {
        var path = string.Join(",", entry.Path.Segments.ToArray());
        var additionalPaths = string.Join(
            "|",
            entry.AdditionalPaths
                .AsSpan()
                .ToArray()
                .Select(static path => string.Join(",", path.Segments.ToArray())));

        return $"path=[{path}]; additional=[{additionalPaths}]; values={Normalize(entry.Values)}";
    }

    private static string RenderVariableValueSets(
        FetchResultStore store,
        IEnumerable<VariableValues> entries)
    {
        var operation = store.Result.Data.Operation;
        var output = new StringBuilder();

        foreach (var entry in entries)
        {
            output.Append("Path: ");
            output.AppendLine(entry.Path.ToPath(operation).Print());
            output.Append("Additional paths: [");

            var additionalPaths = entry.AdditionalPaths.AsSpan();
            for (var i = 0; i < additionalPaths.Length; i++)
            {
                if (i > 0)
                {
                    output.Append(", ");
                }

                output.Append(additionalPaths[i].ToPath(operation).Print());
            }

            output.AppendLine("]");
            output.Append("Variables: ");
            output.AppendLine(Normalize(entry.Values));
        }

        return output.ToString().TrimEnd();
    }

    private static string RenderResultPaths(
        FetchResultStore store,
        IEnumerable<ImmutableArray<CompactPath>> collected)
    {
        var operation = store.Result.Data.Operation;
        var output = new StringBuilder();

        foreach (var paths in collected)
        {
            output.Append('[');
            output.AppendJoin(", ", paths.Select(path => path.ToPath(operation).Print()));
            output.AppendLine("]");
        }

        return output.ToString().TrimEnd();
    }

    private static string RenderData(FetchResultStore store)
    {
        using var buffer = new PooledArrayWriter();
        store.Result.Data.WriteTo(buffer);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void PadSourceWriterTo(FetchResultStore store, int position)
    {
        // A padding entry has shape {"k":"<filler>"} which is 8 + filler.Length bytes.
        var fillerLength = position - 8;

        if (fillerLength < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(position),
                "Position must leave room for the {\"k\":\"\"} padding shell.");
        }

        _ = CreateVariableValues(
            store,
            CompactPath.Root,
            Field("k", new StringValueNode(new string('p', fillerLength))));
    }

    [Fact]
    public async Task TransferMemoryOwnersTo_Should_DetachPathPoolFromResult_When_Called()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: test
            type Query {
              field: String
            }
            """);
        var plan = PlanOperation(schema, "{ field }");

        using var resultArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            resultArena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);

        var document = store.Result;
        var field = document.Data.GetProperty("field");
        var pooledPath = field.CompactPath;
        var pool = store.PathPool;
        var freeBeforeTransfer = pool.FreeCount;
        await using var operationResult = new OperationResult(
            new OperationResultData(document, false, document, document));

        // act
        store.TransferMemoryOwnersTo(operationResult);
        store.Clean(256, 256);
        var allocatedPath = field.CompactPath;

        // assert
        // the reset kept the configured 16 arrays, the handed off document must not rent them
        Assert.Equal(31, freeBeforeTransfer);
        Assert.Equal(16, pool.FreeCount);
        Assert.Empty(store.MemoryOwners);
        Assert.NotSame(pooledPath.UnsafeGetBackingArray(), allocatedPath.UnsafeGetBackingArray());
        Assert.Equal(pooledPath, allocatedPath);
    }
}
