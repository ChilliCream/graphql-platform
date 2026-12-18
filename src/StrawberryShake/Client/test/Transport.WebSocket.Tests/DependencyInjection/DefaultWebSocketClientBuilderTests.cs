using Microsoft.Extensions.DependencyInjection;

namespace StrawberryShake.Transport.WebSockets;

public sealed class DefaultWebSocketClientBuilderTests
{
    [Fact]
    public void Constructor_AllArgsProvided_NotThrow()
    {
        // arrange
        var services = new ServiceCollection();
        const string name = "Foo";

        // act
        var builder = new DefaultWebSocketClientBuilder(services, name);

        // assert
        Assert.IsType<DefaultWebSocketClientBuilder>(builder);
    }

    [Fact]
    public void Constructor_ServicesNull_ThrowError()
    {
        // arrange
        const string name = "Foo";

        // act
        var ex = Record.Exception(() => new DefaultWebSocketClientBuilder(null!, name));

        // assert
        Assert.IsType<ArgumentNullException>(ex);
    }

    [Fact]
    public void Constructor_NameNull_ThrowError()
    {
        // arrange
        var services = new ServiceCollection();

        // act
        var ex =
            Record.Exception(() => new DefaultWebSocketClientBuilder(services, null!));

        // assert
        Assert.IsType<ArgumentNullException>(ex);
    }
}
