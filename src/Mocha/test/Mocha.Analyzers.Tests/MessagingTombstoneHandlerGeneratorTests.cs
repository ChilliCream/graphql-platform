using Microsoft.CodeAnalysis;

namespace Mocha.Analyzers.Tests;

public class MessagingTombstoneHandlerGeneratorTests
{
    private const string Handler =
        """
        public class CustomerDeletedHandler : IEventHandler<Tombstone<Customer>>
        {
            public ValueTask HandleAsync(Tombstone<Customer> message, CancellationToken cancellationToken)
                => default;
        }
        """;

    private const string AotSource =
        $$"""
        using System.Text.Json.Serialization;
        using System.Threading;
        using System.Threading.Tasks;
        using Mocha;

        [assembly: MessagingModule("TestApp", JsonContext = typeof(TestApp.TestJsonContext))]

        namespace TestApp;

        [JsonSerializable(typeof(Customer))]
        public partial class TestJsonContext : JsonSerializerContext;

        public record Customer(string Id);

        {{Handler}}

        public sealed class Deleter
        {
            public ValueTask DeleteAsync(IMessageBus bus, CancellationToken cancellationToken)
                => bus.PublishAsync(new Tombstone<Customer>("a"), cancellationToken);
        }
        """;

    [Fact]
    public async Task Generate_Should_RegisterTheTombstoneSerializer_When_AHandlerTakesATombstone()
    {
        await MessagingTestHelper.GetGeneratedSourceSnapshot(
        [
            $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Mocha;

            namespace TestApp;

            public record Customer(string Id);

            {{Handler}}
            """
        ]).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_AskForNoTombstoneJsonContextEntry_When_PublishAot()
    {
        await MessagingTestHelper.GetGeneratedSourceSnapshot([AotSource], publishAot: true)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Generate_Should_ReportTheDeletedType_When_PublishAotAndItIsNotInTheJsonContext()
    {
        // arrange
        var source = AotSource.Replace("typeof(Customer)", "typeof(string)");

        // act
        var diagnostics = MessagingTestHelper.GetGeneratorDiagnostics([source], publishAot: true);

        // assert
        Assert.Equal(
            [
                "Type 'global::TestApp.Customer' is used as a message type but is not included in "
                + "JsonSerializerContext 'global::TestApp.TestJsonContext'. Add "
                + "[JsonSerializable(typeof(global::TestApp.Customer))] to the context."
            ],
            diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.GetMessage()).Distinct());
    }
}
