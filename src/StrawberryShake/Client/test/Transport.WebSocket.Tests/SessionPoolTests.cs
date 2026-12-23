using Moq;

namespace StrawberryShake.Transport.WebSockets;

public sealed class SessionPoolTests
{
    [Fact]
    public void Constructor_AllArgs_CreateObject()
    {
        // arrange
        var optionsMonitor = new Mock<ISocketClientFactory>().Object;

        // act
        var exception = Record.Exception(() =>
            new SessionPool(optionsMonitor));

        // assert
        Assert.Null(exception);
    }

    [Fact]
    public void Constructor_MonitorNull_CreateObject()
    {
        // arrange
        ISocketClientFactory optionsMonitor = null!;

        // act
        var exception = Record.Exception(() =>
            new SessionPool(optionsMonitor));

        // assert
        Assert.IsType<ArgumentNullException>(exception);
    }

    [Fact]
    public async Task RentAsync_NoRentals_ReturnClient()
    {
        // arrange
        Mock<ISocketClientFactory> optionsMonitorMock = new(MockBehavior.Strict);
        Mock<ISocketProtocol> protocol = new();
        var optionsMonitor = optionsMonitorMock.Object;
        optionsMonitorMock
            .Setup(x => x.CreateClient("Foo"))
            .Returns(() => new SocketClientStub { Protocol = protocol.Object, Name = "Foo" });
        var pool = new SessionPool(optionsMonitor);

        // act
        var rented = await pool.CreateAsync("Foo", TestContext.Current.CancellationToken);

        // assert
        optionsMonitorMock.VerifyAll();
        Assert.NotNull(rented);
    }

    [Fact]
    public async Task RentAsync_OneRentals_ReturnSameClient()
    {
        // arrange
        Mock<ISocketClientFactory> optionsMonitorMock = new(MockBehavior.Strict);
        Mock<ISocketProtocol> protocol = new();
        var optionsMonitor = optionsMonitorMock.Object;
        optionsMonitorMock
            .Setup(x => x.CreateClient("Foo"))
            .Returns(() => new SocketClientStub { Protocol = protocol.Object, Name = "Foo" });
        var pool = new SessionPool(optionsMonitor);
        var first = await pool.CreateAsync("Foo", TestContext.Current.CancellationToken);

        // act
        var second = await pool.CreateAsync("Foo", TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task RentAsync_NoRentals_OpenSocketConnection()
    {
        // arrange
        Mock<ISocketClientFactory> optionsMonitorMock = new(MockBehavior.Strict);
        Mock<ISocketProtocol> protocol = new();
        var optionsMonitor = optionsMonitorMock.Object;
        var socket = new SocketClientStub { Protocol = protocol.Object, Name = "Foo" };
        optionsMonitorMock
            .Setup(x => x.CreateClient("Foo"))
            .Returns(() => socket);
        var pool = new SessionPool(optionsMonitor);

        // act
        await pool.CreateAsync("Foo", TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, socket.GetCallCount(x => x.OpenAsync(CancellationToken.None)));
    }

    [Fact]
    public async Task ReturnAsync_RentedFromPool_NotDisposeWhenNotAllReturned()
    {
        // arrange
        Mock<ISocketClientFactory> optionsMonitorMock = new(MockBehavior.Strict);
        Mock<ISocketProtocol> protocol = new();
        var optionsMonitor = optionsMonitorMock.Object;
        var socket = new SocketClientStub { Protocol = protocol.Object, Name = "Foo" };
        optionsMonitorMock
            .Setup(x => x.CreateClient("Foo"))
            .Returns(() => socket);
        var pool = new SessionPool(optionsMonitor);
        var first = await pool.CreateAsync("Foo", TestContext.Current.CancellationToken);
        await pool.CreateAsync("Foo", TestContext.Current.CancellationToken);

        // act
        await first.DisposeAsync();

        // assert
        Assert.False(socket.IsDisposed);
    }

    [Fact]
    public async Task ReturnAsync_RentedFromPool_DisposeWhenAllReturned()
    {
        // arrange
        Mock<ISocketClientFactory> optionsMonitorMock = new(MockBehavior.Strict);
        Mock<ISocketProtocol> protocol = new();
        var optionsMonitor = optionsMonitorMock.Object;
        var socket = new SocketClientStub { Protocol = protocol.Object, Name = "Foo" };
        optionsMonitorMock
            .Setup(x => x.CreateClient("Foo"))
            .Returns(() => socket);
        var pool = new SessionPool(optionsMonitor);
        var first = await pool.CreateAsync("Foo", TestContext.Current.CancellationToken);
        var second = await pool.CreateAsync("Foo", TestContext.Current.CancellationToken);

        // act
        await first.DisposeAsync();
        await second.DisposeAsync();

        // assert
        Assert.True(socket.IsDisposed);
    }

    [Fact]
    public async Task ReturnAsync_Rentals_CloseSocketConnection()
    {
        // arrange
        Mock<ISocketClientFactory> optionsMonitorMock = new(MockBehavior.Strict);
        Mock<ISocketProtocol> protocol = new();
        var optionsMonitor = optionsMonitorMock.Object;
        var socket = new SocketClientStub { Protocol = protocol.Object, Name = "Foo" };
        optionsMonitorMock
            .Setup(x => x.CreateClient("Foo"))
            .Returns(() => socket);
        var pool = new SessionPool(optionsMonitor);
        var rented = await pool.CreateAsync("Foo", TestContext.Current.CancellationToken);

        // act
        await rented.DisposeAsync();

        // assert
        Assert.Equal(
            1,
            socket.GetCallCount(x => x.CloseAsync(null!, default!, CancellationToken.None)));
    }

    [Fact]
    public async Task ReturnAsync_Rentals_DisposeSocket()
    {
        // arrange
        Mock<ISocketClientFactory> optionsMonitorMock = new(MockBehavior.Strict);
        Mock<ISocketProtocol> protocol = new();
        var optionsMonitor = optionsMonitorMock.Object;
        var socket = new SocketClientStub { Protocol = protocol.Object, Name = "Foo" };
        optionsMonitorMock
            .Setup(x => x.CreateClient("Foo"))
            .Returns(() => socket);
        var pool = new SessionPool(optionsMonitor);
        var rented = await pool.CreateAsync("Foo", TestContext.Current.CancellationToken);

        // act
        await rented.DisposeAsync();

        // assert
        Assert.True(socket.IsDisposed);
    }

    [Fact]
    public async Task Dispose_RentedClients_DisposeClients()
    {
        // arrange
        Mock<ISocketClientFactory> optionsMonitorMock = new(MockBehavior.Strict);
        Mock<ISocketProtocol> protocol = new();
        var optionsMonitor = optionsMonitorMock.Object;
        var socket = new SocketClientStub { Protocol = protocol.Object, Name = "Foo" };
        optionsMonitorMock
            .Setup(x => x.CreateClient("Foo"))
            .Returns(() => socket);
        var pool = new SessionPool(optionsMonitor);

        // act
        await pool.CreateAsync("Foo", TestContext.Current.CancellationToken);
        await pool.DisposeAsync();

        // assert
        Assert.True(socket.IsDisposed);
    }
}
