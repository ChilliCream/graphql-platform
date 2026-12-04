using System.Buffers;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Execution.Rewriters;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Execution;

public class OperationCompilerTests : FusionTestBase
{
    private readonly ObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>> _fieldMapPool =
        new DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>(new FieldMapPooledObjectPolicy());

    [Fact]
    public async Task Execute_Should_ReturnTheContext_When_AnIncrementalPlanHasAnInvalidRootCondition()
    {
        // arrange
        const string document =
            """
            query ($v: Boolean = true) {
              featured @include(if: $v)
              user(id: "1") {
                name
                ... @defer { email }
              }
            }
            """;
        var schema = ComposeSchemaDocument(
            """
            # name: a
            type Query {
              featured: String
              user(id: ID!): User @lookup
            }
            type User @key(fields: "id") {
              id: ID!
              name: String!
            }
            """,
            """
            # name: b
            type Query {
              userById(id: ID!): User @lookup
            }
            type User @key(fields: "id") {
              id: ID!
              email: String!
            }
            """);
        var serviceCollection = new ServiceCollection();
        var sourceRequests = 0;
        serviceCollection.AddHttpClient();
        serviceCollection.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(
            () => new CountingSourceHandler(() => Interlocked.Increment(ref sourceRequests))));
        serviceCollection.AddGraphQLGateway().AddInMemoryConfiguration(schema);
        await using var services = serviceCollection.BuildServiceProvider();
        var cancellationToken = TestContext.Current.CancellationToken;
        var executor = await services.GetRequestExecutorAsync(cancellationToken: cancellationToken);
        var plan = PlanOperation((FusionSchemaDefinition)executor.Schema, document);
        var pool = executor.Schema.Services.GetRequiredService<OperationPlanContextPool>();
        var originalContext = pool.Rent();
        await originalContext.DisposeAsync();
        var request = OperationRequestBuilder.New()
            .SetDocument(document)
            .SetVariableValues(new Dictionary<string, object?> { ["v"] = null })
            .Build();

        // act
        await using var result = await executor.ExecuteAsync(request, cancellationToken);
        await using var returnedContext = pool.Rent();

        // assert
        Assert.Single(plan.IncrementalPlans);
        Assert.Equal(0, sourceRequests);
        result.MatchInlineSnapshot("""
            {
              "errors": [
                {
                  "message": "Argument \"@include(if:)\" has invalid value: Expected variable \"$v\" provided to non-null type \"Boolean!\" not to be null."
                }
              ],
              "data": null
            }
            """);
        Assert.Same(originalContext, returnedContext);
    }

    [Fact]
    public void Query_NoName_No_Skip_No_Include_No_Internal()
    {
        // arrange
        const string sourceText =
            """
            query {
                product {
                    id
                }
            }
            """;

        var document = Utf8GraphQLParser.Parse(sourceText);
        var operationDefinition = document.Definitions.OfType<OperationDefinitionNode>().First();
        var schema = CreateSchema();

        // act
        var compiler = new OperationCompiler(schema, _fieldMapPool);
        var operation = compiler.Compile("1", "1", "1", operationDefinition);

        // assert
        Assert.Equal("1", operation.Id);
        Assert.Equal(OperationType.Query, operation.Definition.Operation);
        Assert.Equal(schema.GetOperationType(OperationType.Query), operation.RootType);
        Assert.Equal(schema, operation.Schema);

        var root = operation.RootSelectionSet;
        Assert.Equal(1, root.Selections.Length);

        var product = root.Selections[0];
        Assert.Equal("product", product.Field.Name);
        Assert.True(product.IsIncluded(new ConditionFlags(0)));

        var productSelectionSet =
            operation.GetSelectionSet(
                product,
                product.Type.NamedType<IObjectTypeDefinition>());
        Assert.Equal(1, productSelectionSet.Selections.Length);

        var id = productSelectionSet.Selections[0];
        Assert.Equal("id", id.Field.Name);
        Assert.True(id.IsIncluded(new ConditionFlags(0)));
    }

    [Fact]
    public void Query_NoName_With_Skip_No_Include_No_Internal()
    {
        // arrange
        const string sourceText =
            """
            query ($if1: Boolean!) {
                product @skip(if: $if1) {
                    id
                }
            }
            """;

        var document = Utf8GraphQLParser.Parse(sourceText);
        var operationDefinition = document.Definitions.OfType<OperationDefinitionNode>().First();
        var schema = CreateSchema();

        var booleanType = schema.Types.GetType<IScalarTypeDefinition>("Boolean");
        var nonNullBooleanType = new NonNullType(booleanType);

        var variableValues = new VariableValueCollection(
            new Dictionary<string, VariableValue>
            {
                { "if1", new VariableValue("if1", nonNullBooleanType, BooleanValueNode.True) }
            });

        // act
        var compiler = new OperationCompiler(schema, _fieldMapPool);
        var operation = compiler.Compile("1", "1", "1", operationDefinition);
        var flags = operation.CreateIncludeConditionFlags(variableValues);

        // assert
        Assert.Equal("1", operation.Id);
        Assert.Equal(OperationType.Query, operation.Definition.Operation);
        Assert.Equal(schema.GetOperationType(OperationType.Query), operation.RootType);
        Assert.Equal(schema, operation.Schema);

        var root = operation.RootSelectionSet;
        Assert.Equal(1, root.Selections.Length);

        var product = root.Selections[0];
        Assert.Equal("product", product.Field.Name);
        Assert.False(product.IsIncluded(flags));

        var productSelectionSet =
            operation.GetSelectionSet(
                product,
                product.Type.NamedType<IObjectTypeDefinition>());
        Assert.Equal(1, productSelectionSet.Selections.Length);

        var id = productSelectionSet.Selections[0];
        Assert.Equal("id", id.Field.Name);
        Assert.False(id.IsIncluded(flags));
    }

    [Fact]
    public void Query_NoName_With_Internal_Id()
    {
        // arrange
        const string sourceText =
            """
            query {
                product {
                    id @fusion__requirement
                    name
                }
            }
            """;

        var document = Utf8GraphQLParser.Parse(sourceText);
        var operationDefinition = document.Definitions.OfType<OperationDefinitionNode>().First();
        var schema = CreateSchema();

        var variableValues = new VariableValueCollection([]);

        // act
        var compiler = new OperationCompiler(schema, _fieldMapPool);
        var operation = compiler.Compile("1", "1", "1", operationDefinition);
        var flags = operation.CreateIncludeConditionFlags(variableValues);

        // assert
        Assert.Equal("1", operation.Id);
        Assert.Equal(OperationType.Query, operation.Definition.Operation);
        Assert.Equal(schema.GetOperationType(OperationType.Query), operation.RootType);
        Assert.Equal(schema, operation.Schema);

        var root = operation.RootSelectionSet;
        Assert.Equal(1, root.Selections.Length);

        var product = root.Selections[0];
        Assert.Equal("product", product.Field.Name);
        Assert.True(product.IsIncluded(flags));

        var productSelectionSet =
            operation.GetSelectionSet(
                product,
                product.Type.NamedType<IObjectTypeDefinition>());
        Assert.Equal(2, productSelectionSet.Selections.Length);

        var id = productSelectionSet.Selections[0];
        Assert.True(id.IsInternal);
    }

    [Fact]
    public void Complementary_Fragment_Spreads_Should_Use_Full_Fragment_When_Minimal_Is_False()
    {
        // arrange
        var includedResponseNames = GetComplementaryFragmentIncludedResponseNames(minimal: false);

        // assert
        includedResponseNames.MatchInlineSnapshot(
            """
            __typename
            id
            hasDrm
            title
            publishedAt
            """);
    }

    [Fact]
    public void Complementary_Fragment_Spreads_Should_Use_Minimal_Fragment_When_Minimal_Is_True()
    {
        // arrange
        var includedResponseNames = GetComplementaryFragmentIncludedResponseNames(minimal: true);

        // assert
        includedResponseNames.MatchInlineSnapshot(
            """
            __typename
            id
            hasDrm
            """);
    }

    [Fact]
    public void Unconditional_Field_Should_Remain_Included_When_Conditional_Duplicate_Is_Excluded()
    {
        // arrange
        const string sourceText =
            """
            query ($if1: Boolean!) {
                product {
                    name
                    name @include(if: $if1)
                }
            }
            """;

        var document = Utf8GraphQLParser.Parse(sourceText);
        var operationDefinition = document.Definitions.OfType<OperationDefinitionNode>().First();
        var schema = CreateSchema();

        var booleanType = schema.Types.GetType<IScalarTypeDefinition>("Boolean");
        var nonNullBooleanType = new NonNullType(booleanType);

        var variableValues = new VariableValueCollection(
            new Dictionary<string, VariableValue>
            {
                { "if1", new VariableValue("if1", nonNullBooleanType, BooleanValueNode.False) }
            });

        // act
        var compiler = new OperationCompiler(schema, _fieldMapPool);
        var operation = compiler.Compile("1", "1", "1", operationDefinition);
        var flags = operation.CreateIncludeConditionFlags(variableValues);

        // assert
        var product = GetSelection(operation.RootSelectionSet, "product");
        var productSelectionSet = operation.GetSelectionSet(product);
        var name = GetSelection(productSelectionSet, "name");

        Assert.True(name.IsIncluded(flags));
    }

    [Fact]
    public void CreateIncludeConditionFlags_Should_MarkConditionsInvalid_When_ConditionVariableIsNull()
    {
        // arrange
        const string sourceText =
            """
            query ($if1: Boolean, $if2: Boolean) {
                product {
                    id @include(if: $if1)
                    name @skip(if: $if2)
                }
            }
            """;

        var document = Utf8GraphQLParser.Parse(sourceText);
        var operationDefinition = document.Definitions.OfType<OperationDefinitionNode>().First();
        var schema = CreateSchema();

        var booleanType = schema.Types.GetType<IScalarTypeDefinition>("Boolean");

        var variableValues = new VariableValueCollection(
            new Dictionary<string, VariableValue>
            {
                { "if1", new VariableValue("if1", booleanType, NullValueNode.Default) },
                { "if2", new VariableValue("if2", booleanType, NullValueNode.Default) }
            });

        // act
        var compiler = new OperationCompiler(schema, _fieldMapPool);
        var operation = compiler.Compile("1", "1", "1", operationDefinition);
        var flags = operation.CreateIncludeConditionFlags(variableValues, out var invalid, out _);

        // assert
        var product = GetSelection(operation.RootSelectionSet, "product");
        var productSelectionSet = operation.GetSelectionSet(product);

        Assert.False(GetSelection(productSelectionSet, "id").IsIncluded(flags));
        Assert.False(GetSelection(productSelectionSet, "name").IsIncluded(flags));
        Assert.Null(operation.RootSelectionSet.FindInvalidCondition(flags, invalid));
        Assert.Equal(0b11ul, invalid.Word0);
        Assert.Equal("if1", productSelectionSet.FindInvalidCondition(flags, invalid)?.Include);
    }

    [Fact]
    public void Internal_Field_Should_Not_Make_Conditional_User_Field_Always_Included()
    {
        // arrange
        const string sourceText =
            """
            query ($skip: Boolean!) {
                product {
                    __typename @fusion__requirement
                    __typename @skip(if: $skip)
                }
            }
            """;

        var document = Utf8GraphQLParser.Parse(sourceText);
        var operationDefinition = document.Definitions.OfType<OperationDefinitionNode>().First();
        var schema = CreateSchema();

        var booleanType = schema.Types.GetType<IScalarTypeDefinition>("Boolean");
        var nonNullBooleanType = new NonNullType(booleanType);

        var variableValues = new VariableValueCollection(
            new Dictionary<string, VariableValue>
            {
                { "skip", new VariableValue("skip", nonNullBooleanType, BooleanValueNode.True) }
            });

        // act
        var compiler = new OperationCompiler(schema, _fieldMapPool);
        var operation = compiler.Compile("1", "1", "1", operationDefinition);
        var flags = operation.CreateIncludeConditionFlags(variableValues);

        // assert
        var product = GetSelection(operation.RootSelectionSet, "product");
        var productSelectionSet = operation.GetSelectionSet(product);
        var typeName = GetSelection(productSelectionSet, "__typename");

        Assert.False(typeName.IsInternal);
        Assert.False(typeName.IsIncluded(flags));
    }

    [Fact]
    public void Compile_Should_PrepareTypeNameLookup_When_InterfaceHasFourPossibleTypes()
    {
        var schema = ComposeSchema(
            """
            type Query {
                node: Node
            }

            interface Node {
                id: ID
            }

            type Type1 implements Node { id: ID }
            type Type2 implements Node { id: ID }
            type Type3 implements Node { id: ID }
            type Type4 implements Node { id: ID }
            """);
        var interfaceType = schema.Types.GetType<FusionInterfaceTypeDefinition>("Node");

        Assert.True(interfaceType.TypeNameLookupTypes.IsDefault);
        Assert.False(ValueCompletion.TryResolveType(default, interfaceType, out _));

        var operationDefinition = Utf8GraphQLParser.Parse("{ node { id } }")
            .Definitions
            .OfType<OperationDefinitionNode>()
            .First();
        var compiler = new OperationCompiler(schema, _fieldMapPool);
        compiler.Compile("1", "1", "1", operationDefinition);

        Assert.Equal(
            ["Type1", "Type2", "Type3", "Type4"],
            interfaceType.TypeNameLookupTypes.Select(t => t.Name));
        var json = "{\"__typename\":\"Type4\"}"u8.ToArray();
        using var result = SourceResultDocument.Parse(
            CommonTestExtensions.CreateArena(),
            json,
            json.Length);
        Assert.True(ValueCompletion.TryResolveType(
            result.Root.GetProperty("__typename"),
            interfaceType,
            out var resolvedType));
        Assert.Same(schema.Types.GetType<FusionObjectTypeDefinition>("Type4"), resolvedType);
    }

    [Fact]
    public void Compile_Should_DisableTypeNameLookup_When_InterfaceHasMoreThanFourPossibleTypes()
    {
        var schema = ComposeSchema(
            """
            type Query {
                node: Node
            }

            interface Node {
                id: ID
            }

            type Type1 implements Node { id: ID }
            type Type2 implements Node { id: ID }
            type Type3 implements Node { id: ID }
            type Type4 implements Node { id: ID }
            type Type5 implements Node { id: ID }
            """);
        var interfaceType = schema.Types.GetType<FusionInterfaceTypeDefinition>("Node");
        var operationDefinition = Utf8GraphQLParser.Parse("{ node { id } }")
            .Definitions
            .OfType<OperationDefinitionNode>()
            .First();
        var compiler = new OperationCompiler(schema, _fieldMapPool);

        compiler.Compile("1", "1", "1", operationDefinition);

        Assert.True(interfaceType.TypeNameLookupTypes.IsEmpty);
        Assert.False(ValueCompletion.TryResolveType(default, interfaceType, out _));
    }

    [Fact]
    public void Compile_Should_KeepTheShortHash_When_ItHoldsANonNameCharacter()
    {
        // arrange
        var schema = CreateSchema();
        var operationDefinition = Utf8GraphQLParser.Parse("{ product { id } }")
            .Definitions
            .OfType<OperationDefinitionNode>()
            .First();
        var compiler = new OperationCompiler(schema, _fieldMapPool);

        // act
        var operation = compiler.Compile("1", "0123456789abcdef", "BnjEJe8-", operationDefinition);

        // assert
        Assert.Equal("BnjEJe8-", operation.ShortHash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetSelectionById_Should_ReturnSelection_When_ElementStorageGrows(bool lazy)
    {
        // arrange
        var compiler = new OperationCompiler(CreateSchema(), _fieldMapPool);
        var definition = CreateStorageGrowthDefinition(lazy, selectionCount: 160);
        var operation = compiler.Compile("large", "large", "large", definition);
        var rootSelection = operation.RootSelectionSet.Selections[0];

        // act
        var selections = lazy
            ? operation.GetSelectionSet(rootSelection).Selections
            : operation.RootSelectionSet.Selections;

        // assert
        Assert.Equal(160, selections.Length);
        Assert.Same(rootSelection, operation.GetSelectionById(rootSelection.Id));
        Assert.Same(selections[^1], operation.GetSelectionById(selections[^1].Id));
    }

    [Fact]
    public void GetSelectionSet_Should_KeepPreviousElementStorage_When_StorageGrows()
    {
        // arrange
        var compiler = new OperationCompiler(CreateSchema(), _fieldMapPool);
        var definition = CreateStorageGrowthDefinition(lazy: true, selectionCount: 160);
        var operation = compiler.Compile("large", "large", "large", definition);
        var rootSelection = operation.RootSelectionSet.Selections[0];
        var previousStorage = GetElementsById(operation);

        // act
        operation.GetSelectionSet(rootSelection);
        OverwritePooledArray(previousStorage.Length);

        // assert
        Assert.NotSame(previousStorage, GetElementsById(operation));
        Assert.Same(rootSelection, previousStorage[rootSelection.Id]);
    }

    [Fact]
    public void GetSelectionSet_Should_Throw_When_OperationHasTooManySelections()
    {
        // arrange
        var compiler = new OperationCompiler(CreateSchema(), _fieldMapPool) { MaxElementId = 50 };
        var definition = CreateStorageGrowthDefinition(lazy: true, selectionCount: 60);
        var operation = compiler.Compile("large", "large", "large", definition);
        var rootSelection = operation.RootSelectionSet.Selections[0];

        // act
        void Action() => operation.GetSelectionSet(rootSelection);

        // assert
        var exception = Assert.Throws<GraphQLException>(Action);
        Assert.Equal(
            "The operation exceeds the maximum allowed number of selections and selection sets.",
            exception.Errors[0].Message);
    }

    [Fact]
    public void GetSelectionSet_Should_CompileSelections_When_OperationIsWithinSelectionLimit()
    {
        // arrange
        var compiler = new OperationCompiler(CreateSchema(), _fieldMapPool) { MaxElementId = 50 };
        var definition = CreateStorageGrowthDefinition(lazy: true, selectionCount: 40);
        var operation = compiler.Compile("large", "large", "large", definition);
        var rootSelection = operation.RootSelectionSet.Selections[0];

        // act
        var selections = operation.GetSelectionSet(rootSelection).Selections;

        // assert
        Assert.Equal(40, selections.Length);
    }

    [Fact]
    public async Task Compile_Should_ReleasePreviousSchema_When_SchemaIsReplaced()
    {
        // arrange
        var previousSchema = CompileLargeOperationWithDiscardedSchema();
        await using var schema = CreateSchema();
        var compiler = new OperationCompiler(schema, _fieldMapPool);
        var definition = Utf8GraphQLParser.Parse("{ __typename }")
            .Definitions.OfType<OperationDefinitionNode>().Single();

        // act
        var operation = compiler.Compile("current", "current", "current", definition);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // assert
        Assert.False(previousSchema.IsAlive);
        GC.KeepAlive(operation);
    }

    private static OperationDefinitionNode CreateStorageGrowthDefinition(bool lazy, int selectionCount)
    {
        var fields = string.Join(
            " ",
            Enumerable.Range(0, selectionCount).Select(i => lazy ? $"f{i}:id" : $"f{i}:__typename"));
        var document = lazy ? $"{{ product {{ {fields} }} }}" : $"{{ {fields} }}";
        return Utf8GraphQLParser.Parse(document).Definitions.OfType<OperationDefinitionNode>().Single();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference CompileLargeOperationWithDiscardedSchema()
    {
        var schema = CreateSchema();
        var compiler = new OperationCompiler(schema, _fieldMapPool);
        var definition = CreateStorageGrowthDefinition(lazy: false, selectionCount: 160);
        compiler.Compile("previous", "previous", "previous", definition);
        schema.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return new WeakReference(schema);
    }

    private static void OverwritePooledArray(int length)
    {
        var array = ArrayPool<object>.Shared.Rent(length);
        Array.Fill(array, new object());
        ArrayPool<object>.Shared.Return(array, clearArray: true);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_elementsById")]
    private static extern ref object[] GetElementsById(Operation operation);

    public static FusionSchemaDefinition CreateSchema()
    {
        const string sourceText =
            """
            type Query {
                product: Product
            }

            type Product {
                id: ID
                name: String
            }

            scalar Boolean
            """;

        return ComposeSchema(sourceText);
    }

    private static FusionSchemaDefinition CreateStreamSchema()
    {
        const string sourceText =
            """
            type Query {
                series: [Series!]!
            }

            type Series {
                id: ID!
                streams: [Stream!]!
            }

            type Stream {
                id: ID!
                title: String
                hasDrm: Boolean
                publishedAt: String
            }

            scalar Boolean
            """;

        return ComposeSchema(sourceText);
    }

    private string GetComplementaryFragmentIncludedResponseNames(bool minimal)
    {
        const string sourceText =
            """
            query TestQuery($minimal: Boolean = false) {
              series {
                streams {
                  __typename
                  ...streamFields
                }
              }
            }

            fragment streamFields on Stream {
              __typename
              ...MinimalStream @include(if: $minimal)
              ...FullStream @skip(if: $minimal)
            }

            fragment MinimalStream on Stream {
              id
              hasDrm
            }

            fragment FullStream on Stream {
              id
              title
              hasDrm
              publishedAt
            }
            """;

        var document = Utf8GraphQLParser.Parse(sourceText);
        var schema = CreateStreamSchema();
        var rewritten = new DocumentRewriter(schema).RewriteDocument(document);
        var operationDefinition = rewritten.Definitions.OfType<OperationDefinitionNode>().First();
        var booleanType = schema.Types.GetType<IScalarTypeDefinition>("Boolean");
        var variableValues = new VariableValueCollection(
            new Dictionary<string, VariableValue>
            {
                {
                    "minimal",
                    new VariableValue(
                        "minimal",
                        booleanType,
                        minimal ? BooleanValueNode.True : BooleanValueNode.False)
                }
            });

        var compiler = new OperationCompiler(schema, _fieldMapPool);
        var operation = compiler.Compile("1", "1", "1", operationDefinition);
        var flags = operation.CreateIncludeConditionFlags(variableValues);

        var series = GetSelection(operation.RootSelectionSet, "series");
        var seriesSelectionSet = operation.GetSelectionSet(series);
        var streams = GetSelection(seriesSelectionSet, "streams");
        var streamsSelectionSet = operation.GetSelectionSet(streams);

        return GetIncludedResponseNames(streamsSelectionSet, flags);
    }

    private static Selection GetSelection(SelectionSet selectionSet, string responseName)
    {
        if (selectionSet.TryGetSelection(responseName, out var selection))
        {
            return selection;
        }

        throw new InvalidOperationException(
            $"The selection set does not contain a `{responseName}` selection.");
    }

    private static string GetIncludedResponseNames(SelectionSet selectionSet, ConditionFlags flags)
    {
        var result = new StringBuilder();

        foreach (var selection in selectionSet.Selections)
        {
            if (selection.IsIncluded(flags))
            {
                if (result.Length > 0)
                {
                    result.AppendLine();
                }

                result.Append(selection.ResponseName);
            }
        }

        return result.ToString();
    }

    private sealed class CountingSourceHandler(Action onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            onSend();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":null}""", Encoding.UTF8, "application/json")
            });
        }
    }
}
