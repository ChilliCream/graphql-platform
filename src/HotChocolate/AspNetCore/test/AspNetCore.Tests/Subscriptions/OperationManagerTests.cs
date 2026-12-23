using System.Buffers;
using HotChocolate.AspNetCore.Subscriptions.Protocols;
using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.StarWars;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace HotChocolate.AspNetCore.Subscriptions;

public sealed class OperationManagerTests
{
    [Fact]
    public async Task Enqueue_On_Disposed_Manager()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddStarWars()
                .AddInMemorySubscriptions()
                .AddSocketSessionInterceptor<TestSocketSessionInterceptor>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var socketSession = new TestSocketSession();

        var mockSession = new Mock<IOperationSession>();
        mockSession.SetupGet(t => t.Id).Returns("abc");

        var operations = new OperationManager(
            socketSession,
            new ExecutorSession(executor));
        socketSession.Operations = operations;
        operations.Dispose();

        // act
        var query = Utf8GraphQLParser.Parse(
            "subscription { onReview(episode: NEW_HOPE) { stars } }");
        var request = new GraphQLRequest(query);
        void Fail() => operations.Enqueue("abc", request);

        // assert
        Assert.Throws<ObjectDisposedException>(Fail);
    }

    [Fact]
    public async Task Enqueue_Request()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddStarWars()
                .AddInMemorySubscriptions()
                .AddSocketSessionInterceptor<TestSocketSessionInterceptor>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var socketSession = new TestSocketSession();

        var mockSession = new Mock<IOperationSession>();
        mockSession.SetupGet(t => t.Id).Returns("abc");

        using var operations = new OperationManager(
            socketSession,
            new ExecutorSession(executor));
        socketSession.Operations = operations;

        var query = Utf8GraphQLParser.Parse(
            "subscription { onReview(episode: NEW_HOPE) { stars } }");
        var request = new GraphQLRequest(query);

        // act
        var success = operations.Enqueue("abc", request);
        var registered = operations.ToArray();

        // assert
        Assert.True(success);
        var session = Assert.Single(registered);
        Assert.Equal("abc", session.Id);
    }

    [Fact]
    public async Task Enqueue_Request_With_Non_Unique_Id()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddStarWars()
                .AddInMemorySubscriptions()
                .AddSocketSessionInterceptor<TestSocketSessionInterceptor>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var socketSession = new TestSocketSession();

        var mockSession = new Mock<IOperationSession>();
        mockSession.SetupGet(t => t.Id).Returns("abc");

        using var operations = new OperationManager(
            socketSession,
            new ExecutorSession(executor));
        socketSession.Operations = operations;

        var query = Utf8GraphQLParser.Parse(
            "subscription { onReview(episode: NEW_HOPE) { stars } }");
        var request = new GraphQLRequest(query);
        var success1 = operations.Enqueue("abc", request);
        var registered1 = operations.ToArray();

        // act
        var success2 = operations.Enqueue("abc", request);
        var registered2 = operations.ToArray();

        // assert
        Assert.True(success1);
        var session1 = Assert.Single(registered1);
        Assert.Equal("abc", session1.Id);
        Assert.False(success2);
        var session2 = Assert.Single(registered2);
        Assert.Equal("abc", session2.Id);
    }

    [Fact]
    public async Task Complete_Request()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddStarWars()
                .AddInMemorySubscriptions()
                .AddSocketSessionInterceptor<TestSocketSessionInterceptor>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var socketSession = new TestSocketSession();

        var mockSession = new Mock<IOperationSession>();
        mockSession.SetupGet(t => t.Id).Returns("abc");

        using var operations = new OperationManager(
            socketSession,
            new ExecutorSession(executor));
        socketSession.Operations = operations;

        var query = Utf8GraphQLParser.Parse(
            """
            subscription {
              onReview(episode: NEW_HOPE) {
                stars
              }
            }
            """);
        var request = new GraphQLRequest(query);
        var success1 = operations.Enqueue("abc", request);
        var registered1 = operations.ToArray();

        // act
        var success2 = operations.Complete("abc");
        var registered2 = operations.ToArray();

        // assert
        Assert.True(success1);
        var session = Assert.Single(registered1);
        Assert.Equal("abc", session.Id);

        Assert.True(success2);
        Assert.Empty(registered2);
    }

    [Fact]
    public async Task Complete_SessionId_Is_Null()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddStarWars()
                .AddInMemorySubscriptions()
                .AddSocketSessionInterceptor<TestSocketSessionInterceptor>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var session = new Mock<ISocketSession>();
        var subscriptions = new OperationManager(session.Object, new ExecutorSession(executor));

        // act
        void Action() => subscriptions.Complete(null!);

        // assert
        Assert.Equal(
            "sessionId",
            Assert.Throws<ArgumentNullException>(Action).ParamName);
    }

    [Fact]
    public async Task Complete_SessionId_Is_Empty()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddStarWars()
                .AddInMemorySubscriptions()
                .AddSocketSessionInterceptor<TestSocketSessionInterceptor>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var session = new Mock<ISocketSession>();
        var subscriptions = new OperationManager(session.Object, new ExecutorSession(executor));

        // act
        void Action() => subscriptions.Complete("");

        // assert
        Assert.Equal(
            "sessionId",
            Assert.Throws<ArgumentException>(Action).ParamName);
    }

    [Fact]
    public async Task Complete_On_Disposed_Manager()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddStarWars()
                .AddInMemorySubscriptions()
                .AddSocketSessionInterceptor<TestSocketSessionInterceptor>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var socketSession = new TestSocketSession();

        var mockSession = new Mock<IOperationSession>();
        mockSession.SetupGet(t => t.Id).Returns("abc");

        var operations = new OperationManager(
            socketSession,
            new ExecutorSession(executor));
        socketSession.Operations = operations;
        operations.Dispose();

        // act
        void Fail() => operations.Complete("abc");

        // assert
        Assert.Throws<ObjectDisposedException>(Fail);
    }

    [Fact]
    public async Task Complete_Should_Not_Dispose_Successor_When_Stale_Session_Completes()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddStarWars()
                .AddInMemorySubscriptions()
                .AddSocketSessionInterceptor<TestSocketSessionInterceptor>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var socketSession = new TestSocketSession();

        var sessions = new List<TestOperationSession>();
        using var operations = new OperationManager(
            socketSession,
            new ExecutorSession(executor),
            id =>
            {
                var session = new TestOperationSession(id);
                sessions.Add(session);
                return session;
            });
        socketSession.Operations = operations;

        var query = Utf8GraphQLParser.Parse(
            "subscription { onReview(episode: NEW_HOPE) { stars } }");
        var request = new GraphQLRequest(query);

        // act
        // first subscription with id "A" registers session1
        operations.Enqueue("A", request);
        var session1 = sessions[0];

        // the first operation finishes and its id is released
        operations.Complete("A");

        // the client re-uses the id "A" for a new subscription, registering session2
        operations.Enqueue("A", request);
        var session2 = sessions[1];

        // the stale Completed event of the already removed session1 fires late
        session1.RaiseCompleted();
        var registered = operations.ToArray();

        // assert
        Assert.False(session2.WasDisposed);
        var registeredSession = Assert.Single(registered);
        Assert.Same(session2, registeredSession);
    }

    [Fact]
    public async Task Dispose_OperationManager()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddStarWars()
                .AddInMemorySubscriptions()
                .AddSocketSessionInterceptor<TestSocketSessionInterceptor>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var socketSession = new TestSocketSession();

        var mockSession = new Mock<IOperationSession>();
        mockSession.SetupGet(t => t.Id).Returns("abc");

        var operations = new OperationManager(
            socketSession,
            new ExecutorSession(executor));
        socketSession.Operations = operations;

        var query = Utf8GraphQLParser.Parse(
            "subscription { onReview(episode: NEW_HOPE) { stars } }");
        var request = new GraphQLRequest(query);
        var success = operations.Enqueue("abc", request);
        Assert.True(success);

        // act
        operations.Dispose();
        var registered = operations.ToArray();

        // assert
        Assert.Empty(registered);
    }

    private sealed class TestOperationSession(string id) : IOperationSession
    {
        public event EventHandler? Completed;

        public string Id { get; } = id;

        public bool IsCompleted { get; private set; }

        public bool WasDisposed { get; private set; }

        public void RaiseCompleted()
        {
            IsCompleted = true;
            Completed?.Invoke(this, EventArgs.Empty);
        }

        public void BeginExecute(GraphQLRequest request, CancellationToken cancellationToken)
        {
        }

        public void BeginExecuteBatch(GraphQLRequest[] requests, CancellationToken cancellationToken)
        {
        }

        public void Dispose() => WasDisposed = true;
    }

    private sealed class TestSocketSession : ISocketSession
    {
        public ISocketConnection Connection => throw new NotImplementedException();

        public IProtocolHandler Protocol { get; } = new TestProtocolHandler();

        public IOperationManager Operations { get; set; } = null!;

        public void Dispose()
        {
            throw new NotImplementedException();
        }
    }

    private sealed class TestProtocolHandler : IProtocolHandler
    {
        public string Name => "Test";

        public ValueTask OnReceiveAsync(
            ISocketSession session,
            ReadOnlySequence<byte> message,
            CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public ValueTask SendCompleteMessageAsync(
            ISocketSession session,
            string operationSessionId,
            CancellationToken cancellationToken)
            => default;

        public ValueTask SendErrorMessageAsync(
            ISocketSession session,
            string operationSessionId,
            IReadOnlyList<IError> errors,
            CancellationToken cancellationToken)
            => default;

        public ValueTask SendKeepAliveMessageAsync(
            ISocketSession session,
            CancellationToken cancellationToken)
            => default;

        public ValueTask SendResultMessageAsync(
            ISocketSession session,
            string operationSessionId,
            OperationResult result,
            CancellationToken cancellationToken)
            => default;

        public ValueTask OnConnectionInitTimeoutAsync(
            ISocketSession session,
            CancellationToken cancellationToken)
            => default;
    }

    public sealed class TestSocketSessionInterceptor : DefaultSocketSessionInterceptor
    {
        public override ValueTask OnRequestAsync(
            ISocketSession session,
            string operationSessionId,
            OperationRequestBuilder requestBuilder,
            CancellationToken cancellationToken = default)
        {
            return default;
        }
    }
}
