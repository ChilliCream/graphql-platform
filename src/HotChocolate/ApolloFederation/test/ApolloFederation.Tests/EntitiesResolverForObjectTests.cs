using GreenDonut;
using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.ApolloFederation.Types;
using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using static HotChocolate.ApolloFederation.TestHelper;

namespace HotChocolate.ApolloFederation;

public sealed class EntitiesResolverForObjectTests
{
    [Fact]
    public async Task TestResolveViaForeignServiceType()
    {
        // arrange
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddQueryType<Query>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var context = CreateResolverContext(schema);

        // act
        var representations = RepresentationsOf(
            nameof(ForeignType),
            new
            {
                id = "1",
                someExternalField = "someExternalField"
            });
        var result =
            await EntitiesResolver.ResolveAsync(schema, representations, context);

        // assert
        var obj = Assert.IsType<ForeignType>(result[0]);
        Assert.Equal("1", obj.Id);
        Assert.Equal("someExternalField", obj.SomeExternalField);
        Assert.Equal("InternalValue", obj.InternalField);
    }

    [Fact]
    public async Task TestResolveViaForeignServiceType_MixedTypes()
    {
        // arrange
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddQueryType<Query>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var context = CreateResolverContext(schema);

        // act
        var representations = new List<Representation>
        {
            new("MixedFieldTypes",
                new ObjectValueNode(
                    new ObjectFieldNode("id", "1"),
                    new ObjectFieldNode("intField", 25)))
        };

        // assert
        var result =
            await EntitiesResolver.ResolveAsync(schema, representations, context);
        var obj = Assert.IsType<MixedFieldTypes>(result[0]);
        Assert.Equal("1", obj.Id);
        Assert.Equal(25, obj.IntField);
        Assert.Equal("InternalValue", obj.InternalField);
    }

    [Fact]
    public async Task TestResolveViaEntityResolver()
    {
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddQueryType<Query>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var context = CreateResolverContext(schema);

        // act
        var representations = new List<Representation>
        {
            new("TypeWithReferenceResolver",
                new ObjectValueNode(new ObjectFieldNode("Id", "1")))
        };

        // assert
        var result = await EntitiesResolver.ResolveAsync(schema, representations, context);
        var obj = Assert.IsType<TypeWithReferenceResolver>(result[0]);
        Assert.Equal("1", obj.Id);
        Assert.Equal("SomeField", obj.SomeField);
    }

    [Fact]
    public async Task ResolveAsync_Should_PreserveOwnedField_When_RepresentationCarriesValue()
    {
        // arrange
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddQueryType<Query>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);
        var context = CreateResolverContext(schema);
        var representations = new List<Representation>
        {
            new("TypeWithReferenceResolver",
                new ObjectValueNode(
                    new ObjectFieldNode("Id", "1"),
                    new ObjectFieldNode("someField", "forged")))
        };

        // act
        var result = await EntitiesResolver.ResolveAsync(schema, representations, context);

        // assert
        var obj = Assert.IsType<TypeWithReferenceResolver>(result[0]);
        Assert.Equal("1", obj.Id);
        Assert.Equal("SomeField", obj.SomeField);
    }

    [Fact]
    public async Task TestResolveViaEntityResolver_WithDataLoader()
    {
        // arrange
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddQueryType<Query>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var batchScheduler = new ManualBatchScheduler();
        var dataLoader = new FederatedTypeDataLoader(batchScheduler, new DataLoaderOptions());

        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock.Setup(c => c.GetService(typeof(FederatedTypeDataLoader))).Returns(dataLoader);

        var context = CreateResolverContext(
            schema,
            null,
            mock => mock.Setup(c => c.Services).Returns(serviceProviderMock.Object));

        var representations = RepresentationsOf(
            nameof(FederatedType),
            new { Id = "1" },
            new { Id = "2" },
            new { Id = "3" });

        // act
        var resultTask = EntitiesResolver.ResolveAsync(schema, representations, context);
        batchScheduler.Dispatch();
        var results = await resultTask;

        // assert
        Assert.Equal(1, dataLoader.TimesCalled);
        Assert.Equal(3, results.Count);
    }

    [Fact]
    public async Task TestResolveViaEntityResolver_NoTypeFound()
    {
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddQueryType<Query>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var context = CreateResolverContext(schema);

        // act
        var representations = new List<Representation>
        {
            new("NonExistingTypeName", new ObjectValueNode())
        };

        // assert
        Task ShouldThrow() => EntitiesResolver.ResolveAsync(schema, representations, context);
        await Assert.ThrowsAsync<SchemaException>(ShouldThrow);
    }

    [Fact]
    public async Task TestResolveViaEntityResolver_NoResolverFound()
    {
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddQueryType<Query>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var context = CreateResolverContext(schema);

        // act
        var representations = new List<Representation>
        {
            new("TypeWithoutRefResolver", new ObjectValueNode())
        };

        // assert
        Task ShouldThrow() => EntitiesResolver.ResolveAsync(schema, representations, context);
        await Assert.ThrowsAsync<SchemaException>(ShouldThrow);
    }

    [Fact]
    public async Task TestDetailFieldResolver_Required()
    {
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddQueryType<Query>()
            .AddType<FederatedTypeWithRequiredDetail>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var context = CreateResolverContext(schema);

        var representations = new List<Representation>
        {
            new("FederatedTypeWithRequiredDetail",
                new ObjectValueNode(
                [
                    new ObjectFieldNode("detail",
                        new ObjectValueNode([new ObjectFieldNode("id", "testId")]))
                ]))
        };

        var result = await EntitiesResolver.ResolveAsync(schema, representations, context);

        var single = Assert.Single(result);
        var obj = Assert.IsType<FederatedTypeWithRequiredDetail>(single);

        Assert.Equal("testId", obj.Id);
        Assert.Equal("testId", obj.Detail.Id);
    }

    [Fact]
    public async Task TestDetailFieldResolver_Optional()
    {
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddQueryType<Query>()
            .AddType<FederatedTypeWithOptionalDetail>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var context = CreateResolverContext(schema);

        var representations = new List<Representation>
        {
            new("FederatedTypeWithOptionalDetail",
                new ObjectValueNode(
                [
                    new ObjectFieldNode("detail",
                        new ObjectValueNode(
                        [
                            new ObjectFieldNode("id", "testId")
                        ]))
                ]))
        };

        var result = await EntitiesResolver.ResolveAsync(schema, representations, context);

        var single = Assert.Single(result);
        var obj = Assert.IsType<FederatedTypeWithOptionalDetail>(single);

        Assert.Equal("testId", obj.Id);
        Assert.Equal("testId", obj.Detail!.Id);
    }

    [Fact]
    public async Task ResolveAsync_Should_NotFaultClonedContext_When_EntitiesResolvedConcurrently()
    {
        // arrange
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddType<AsyncEntity>()
            .AddQueryType()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var executor = schema.MakeExecutable();

        const string request =
            """
            query {
                _entities(representations: [
                    { id: "1", __typename: "AsyncEntity" }
                ]) {
                    ... on AsyncEntity { id }
                }
            }
            """;

        // The entities resolver clones the resolver context per representation and completes each
        // clone as a cleanup task on the shared operation context. When that completion observes
        // the operation context after it has been recycled, it throws an ObjectDisposedException.
        // The faulted completion is never awaited, so it only surfaces through the unobserved task
        // exception event when the faulted task is finalized.
        var unobservedExceptions = new List<Exception>();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            lock (unobservedExceptions)
            {
                unobservedExceptions.AddRange(e.Exception.Flatten().InnerExceptions);
            }

            e.SetObserved();
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;

        try
        {
            // act
            var deadline = DateTimeOffset.UtcNow.AddSeconds(8);
            var workers = new Task[256];

            for (var i = 0; i < workers.Length; i++)
            {
                workers[i] = Task.Run(
                    async () =>
                    {
                        while (DateTimeOffset.UtcNow < deadline && HasNoFault(unobservedExceptions))
                        {
                            await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);
                        }
                    },
                    TestContext.Current.CancellationToken);
            }

            // periodically force finalization so the faulted completion tasks surface quickly.
            while (DateTimeOffset.UtcNow < deadline && HasNoFault(unobservedExceptions))
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }

            await Task.WhenAll(workers);

            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }

        // assert
        // Resolving entities concurrently must never fault a cloned entity context by observing the
        // shared operation context after it has been recycled back to the pool.
        Assert.Empty(
            unobservedExceptions.Select(ex => $"{ex.GetType().Name}: {ex.Message}"));
    }

    [Fact]
    public async Task ResolveAsync_Should_AwaitStartedEntityResolvers_When_LaterRepresentationHasNoResolver()
    {
        // arrange
        var state = new SlowEntityState();

        var executor = await new ServiceCollection()
            .AddSingleton(state)
            .AddGraphQL()
            .AddApolloFederation()
            .AddType<SlowEntity>()
            .AddQueryType()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await executor.ExecuteAsync(
            """
            query {
                _entities(representations: [
                    { id: "1", __typename: "SlowEntity" }
                    { id: "2", __typename: "Unknown" }
                ]) {
                    ... on SlowEntity { id }
                }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        Assert.True(state.Completed);
    }

    [Fact]
    public async Task ResolveAsync_Should_ReturnError_When_RepresentationsExceedLimit()
    {
        // arrange
        var state = new CountedEntityState();

        var executor = await new ServiceCollection()
            .AddSingleton(state)
            .AddGraphQL()
            .AddApolloFederation(o => o.MaxAllowedRepresentations = 2)
            .AddType<CountedEntity>()
            .AddQueryType()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            """
            query {
                _entities(representations: [
                    { id: "1", __typename: "CountedEntity" }
                    { id: "2", __typename: "CountedEntity" }
                    { id: "3", __typename: "CountedEntity" }
                ]) {
                    ... on CountedEntity { id }
                }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(0, state.Calls);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The maximum number of representations that can be resolved in a single request is 2.",
                  "path": [
                    "_entities"
                  ],
                  "extensions": {
                    "code": "HC0140"
                  }
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task ResolveAsync_Should_ReturnError_When_RepresentationsExceedDefaultLimit()
    {
        // arrange
        var state = new CountedEntityState();

        var executor = await new ServiceCollection()
            .AddSingleton(state)
            .AddGraphQL()
            .AddApolloFederation()
            .AddType<CountedEntity>()
            .AddQueryType()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            CreateCountedEntitiesRequest(representationCount: 10_001),
            TestContext.Current.CancellationToken);

        // assert
        var error = Assert.Single(result.ExpectOperationResult().Errors);
        Assert.Equal(
            "The maximum number of representations that can be resolved in a single request "
            + "is 10,000.",
            error.Message);
        Assert.Equal(0, state.Calls);
    }

    [Fact]
    public async Task ResolveAsync_Should_ResolveRepresentations_When_RepresentationsEqualLimit()
    {
        // arrange
        var state = new CountedEntityState();

        var executor = await new ServiceCollection()
            .AddSingleton(state)
            .AddGraphQL()
            .AddApolloFederation(o => o.MaxAllowedRepresentations = 3)
            .AddType<CountedEntity>()
            .AddQueryType()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            CreateCountedEntitiesRequest(representationCount: 3),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(3, state.Calls);
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "_entities": [
                  {
                    "id": "1"
                  },
                  {
                    "id": "2"
                  },
                  {
                    "id": "3"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task ResolveAsync_Should_ResolveOneSelection_When_SelectionsExceedLimit()
    {
        // arrange
        var state = new CountedEntityState();

        var executor = await new ServiceCollection()
            .AddSingleton(state)
            .AddGraphQL()
            .AddApolloFederation(o => o.MaxAllowedRepresentations = 3)
            .AddType<CountedEntity>()
            .AddQueryType()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var request = OperationRequestBuilder.New()
            .SetDocument(
                """
                query($representations: [_Any!]!) {
                    a: _entities(representations: $representations) {
                        ... on CountedEntity { id }
                    }
                    b: _entities(representations: $representations) {
                        ... on CountedEntity { id }
                    }
                }
                """)
            .SetVariableValues(
                """
                {
                    "representations": [
                        { "__typename": "CountedEntity", "id": "1" },
                        { "__typename": "CountedEntity", "id": "2" }
                    ]
                }
                """)
            .Build();

        // act
        var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        var error = Assert.Single(result.ExpectOperationResult().Errors);
        Assert.Equal("HC0140", error.Code);
        Assert.Equal(2, state.Calls);
    }

    [Fact]
    public async Task ResolveAsync_Should_ResolveOneVariableSet_When_VariableSetsExceedLimit()
    {
        // arrange
        var state = new CountedEntityState();

        var executor = await new ServiceCollection()
            .AddSingleton(state)
            .AddGraphQL()
            .AddApolloFederation(o => o.MaxAllowedRepresentations = 3)
            .AddType<CountedEntity>()
            .AddQueryType()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var request = OperationRequestBuilder.New()
            .SetDocument(
                """
                query($representations: [_Any!]!) {
                    _entities(representations: $representations) {
                        ... on CountedEntity { id }
                    }
                }
                """)
            .SetVariableValues(
                """
                [
                    {
                        "representations": [
                            { "__typename": "CountedEntity", "id": "1" },
                            { "__typename": "CountedEntity", "id": "2" }
                        ]
                    },
                    {
                        "representations": [
                            { "__typename": "CountedEntity", "id": "3" },
                            { "__typename": "CountedEntity", "id": "4" }
                        ]
                    }
                ]
                """)
            .Build();

        // act
        var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        var batch = Assert.IsType<OperationResultBatch>(result);
        var error = Assert.Single(batch.Results.SelectMany(t => t.ExpectOperationResult().Errors));
        Assert.Equal("HC0140", error.Code);
        Assert.Equal(2, state.Calls);
    }

    [Fact]
    public async Task ResolveAsync_Should_ReturnEntitiesInOrder_When_ResolversCompleteSynchronouslyAndAsynchronously()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddType<SyncEntity>()
            .AddType<YieldingEntity>()
            .AddQueryType()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            """
            query {
                _entities(representations: [
                    { id: "1", __typename: "SyncEntity" }
                    { code: 2, __typename: "YieldingEntity" }
                    { id: "3", __typename: "SyncEntity" }
                    { code: 4, __typename: "YieldingEntity" }
                ]) {
                    __typename
                    ... on SyncEntity { id }
                    ... on YieldingEntity { code }
                }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "_entities": [
                  {
                    "__typename": "SyncEntity",
                    "id": "1"
                  },
                  {
                    "__typename": "YieldingEntity",
                    "code": 2
                  },
                  {
                    "__typename": "SyncEntity",
                    "id": "3"
                  },
                  {
                    "__typename": "YieldingEntity",
                    "code": 4
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task ResolveAsync_Should_ReportErrorForRepresentation_When_ResolverFailsSynchronouslyOrAsynchronously()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddType<SyncEntity>()
            .AddType<YieldingEntity>()
            .AddQueryType()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            """
            query {
                _entities(representations: [
                    { id: "1", __typename: "SyncEntity" }
                    { id: "fail", __typename: "SyncEntity" }
                    { code: 3, __typename: "YieldingEntity" }
                    { code: -1, __typename: "YieldingEntity" }
                    { id: "5", __typename: "SyncEntity" }
                ]) {
                    __typename
                    ... on SyncEntity { id }
                    ... on YieldingEntity { code }
                }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The entity fail cannot be resolved.",
                  "path": [
                    "_entities"
                  ]
                },
                {
                  "message": "The entity -1 cannot be resolved.",
                  "path": [
                    "_entities"
                  ]
                }
              ],
              "data": {
                "_entities": [
                  {
                    "__typename": "SyncEntity",
                    "id": "1"
                  },
                  null,
                  {
                    "__typename": "YieldingEntity",
                    "code": 3
                  },
                  null,
                  {
                    "__typename": "SyncEntity",
                    "id": "5"
                  }
                ]
              }
            }
            """);
    }

    private static IOperationRequest CreateCountedEntitiesRequest(int representationCount)
    {
        var representations = Enumerable
            .Range(1, representationCount)
            .Select(i => $$"""{ "__typename": "CountedEntity", "id": "{{i}}" }""");

        return OperationRequestBuilder.New()
            .SetDocument(
                """
                query($representations: [_Any!]!) {
                    _entities(representations: $representations) {
                        ... on CountedEntity { id }
                    }
                }
                """)
            .SetVariableValues(
                $$"""{ "representations": [{{string.Join(", ", representations)}}] }""")
            .Build();
    }

    private static bool HasNoFault(List<Exception> exceptions)
    {
        lock (exceptions)
        {
            return exceptions.Count == 0;
        }
    }

    public class Query
    {
        public ForeignType ForeignType { get; set; } = null!;
        public TypeWithReferenceResolver TypeWithReferenceResolver { get; set; } = null!;
        public TypeWithoutRefResolver TypeWithoutRefResolver { get; set; } = null!;
        public MixedFieldTypes MixedFieldTypes { get; set; } = null!;
        public FederatedType TypeWithReferenceResolverMany { get; set; } = null!;
    }

    public class TypeWithoutRefResolver
    {
        public string Id { get; set; } = null!;
    }

    [ReferenceResolver(EntityResolver = nameof(Get))]
    public class TypeWithReferenceResolver
    {
        public string Id { get; set; } = null!;
        public string SomeField { get; set; } = null!;

        public static TypeWithReferenceResolver Get([LocalState] ObjectValueNode data)
        {
            return new TypeWithReferenceResolver { Id = "1", SomeField = "SomeField" };
        }
    }

    [ReferenceResolver(EntityResolver = nameof(Get))]
    public sealed class AsyncEntity
    {
        [Key]
        public string Id { get; set; } = null!;

        public string SomeField { get; set; } = null!;

        public static async Task<AsyncEntity> Get(IResolverContext context, string id)
        {
            // Yielding forces the reference resolver to complete asynchronously, which is what
            // opens the window for the shared operation context to be recycled before the cloned
            // entity context is completed.
            await Task.Yield();

            // Registering an asynchronous cleanup task on the cloned entity context mirrors what
            // resolver-scoped services do (for example disposing an async dependency injection
            // scope). The cleanup runs while the cloned context is being completed, suspending the
            // parent completion long enough for the shared operation context to be recycled on
            // another thread.
            ((IMiddlewareContext)context).RegisterForCleanup(static async () => await Task.Yield());

            return new AsyncEntity { Id = id, SomeField = "SomeField" };
        }
    }

    [ReferenceResolver(EntityResolver = nameof(Get))]
    public sealed class SlowEntity
    {
        [Key]
        public string Id { get; set; } = null!;

        public static async Task<SlowEntity> Get(string id, [Service] SlowEntityState state)
        {
            await Task.Delay(250);
            state.Completed = true;
            return new SlowEntity { Id = id };
        }
    }

    public sealed class SlowEntityState
    {
        public bool Completed { get; set; }
    }

    [ReferenceResolver(EntityResolver = nameof(Get))]
    public sealed class CountedEntity
    {
        [Key]
        public string Id { get; set; } = null!;

        public static CountedEntity Get(string id, [Service] CountedEntityState state)
        {
            state.Increment();
            return new CountedEntity { Id = id };
        }
    }

    public sealed class CountedEntityState
    {
        private int _calls;

        public int Calls => _calls;

        public void Increment() => Interlocked.Increment(ref _calls);
    }

    [ReferenceResolver(EntityResolver = nameof(Get))]
    public sealed class SyncEntity
    {
        [Key]
        public string Id { get; set; } = null!;

        public static SyncEntity Get(string id)
        {
            if (id is "fail")
            {
                throw new GraphQLException($"The entity {id} cannot be resolved.");
            }

            return new SyncEntity { Id = id };
        }
    }

    [ReferenceResolver(EntityResolver = nameof(Get))]
    public sealed class YieldingEntity
    {
        [Key]
        public int Code { get; set; }

        public static async Task<YieldingEntity> Get(int code)
        {
            await Task.Yield();

            if (code < 0)
            {
                throw new GraphQLException($"The entity {code} cannot be resolved.");
            }

            return new YieldingEntity { Code = code };
        }
    }

    [ExtendServiceType]
    public class ForeignType
    {
        public ForeignType(string id, string someExternalField)
        {
            Id = id;
            SomeExternalField = someExternalField;
        }

        [Key]
        [External]
        public string Id { get; }

        [External]
        public string SomeExternalField { get; }

        public string InternalField => "InternalValue";

        [ReferenceResolver]
        public static ForeignType GetById(string id, string someExternalField)
            => new(id, someExternalField);
    }

    [ExtendServiceType]
    public class MixedFieldTypes
    {
        public MixedFieldTypes(string id, int intField)
        {
            Id = id;
            IntField = intField;
        }

        [Key]
        [External]
        public string Id { get; }

        [External]
        public int IntField { get; }

        public string InternalField { get; set; } = "InternalValue";

        [ReferenceResolver]
        public static MixedFieldTypes GetByExternal(string id, int intField) => new(id, intField);
    }

    [ExtendServiceType]
    public class FederatedType
    {
        [Key]
        [External]
        public string Id { get; set; } = null!;

        public string SomeField { get; set; } = null!;

        [ReferenceResolver]
        public static async Task<FederatedType?> GetById(
            [LocalState] ObjectValueNode data,
            [Service] FederatedTypeDataLoader loader)
        {
            var id =
                data.Fields.FirstOrDefault(_ => _.Name.Value == "Id")?.Value.Value?.ToString() ??
                string.Empty;

            return await loader.LoadAsync(id);
        }
    }

    public class FederatedTypeDataLoader : BatchDataLoader<string, FederatedType>
    {
        public int TimesCalled { get; private set; }

        public FederatedTypeDataLoader(
            IBatchScheduler batchScheduler,
            DataLoaderOptions options) : base(batchScheduler, options)
        {
        }

        protected override Task<IReadOnlyDictionary<string, FederatedType>> LoadBatchAsync(
            IReadOnlyList<string> keys,
            CancellationToken cancellationToken)
        {
            TimesCalled++;

            Dictionary<string, FederatedType> result = new()
            {
                ["1"] = new FederatedType { Id = "1", SomeField = "SomeField-1" },
                ["2"] = new FederatedType { Id = "2", SomeField = "SomeField-2" },
                ["3"] = new FederatedType { Id = "3", SomeField = "SomeField-3" }
            };

            return Task.FromResult<IReadOnlyDictionary<string, FederatedType>>(result);
        }
    }

    public class FederatedTypeWithRequiredDetail
    {
        public string Id { get; set; } = null!;

        public FederatedTypeDetail Detail { get; set; } = null!;

        [ReferenceResolver]
        public static FederatedTypeWithRequiredDetail ReferenceResolver([Map("detail.id")] string detailId)
            => new()
            {
                Id = detailId,
                Detail = new FederatedTypeDetail
                {
                    Id = detailId
                }
            };
    }

    public class FederatedTypeWithOptionalDetail
    {
        public string Id { get; set; } = null!;

        public FederatedTypeDetail? Detail { get; set; }

        [ReferenceResolver]
        public static FederatedTypeWithOptionalDetail ReferenceResolver([Map("detail.id")] string detailId)
            => new()
            {
                Id = detailId,
                Detail = new FederatedTypeDetail
                {
                    Id = detailId
                }
            };
    }

    public class FederatedTypeDetail
    {
        public string Id { get; set; } = null!;
    }
}
