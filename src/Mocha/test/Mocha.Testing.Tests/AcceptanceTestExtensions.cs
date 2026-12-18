namespace Mocha.Testing.Tests;

internal static class AcceptanceTestExtensions
{
    public static IAsyncDisposable DisposeIgnoringUnobservedWork(this InMemoryTestHost host)
        => new LenientDisposal(host);

    public static async Task WaitForSettledAsync<T>(
        this MessageTrackingSession session,
        CancellationToken cancellationToken)
    {
        var dispatched = await session.WaitForAsync(
            m => m.Stage == MessageStage.Dispatched && m.Message is T,
            $"{typeof(T).Name} dispatched",
            cancellationToken);
        await session.WaitForAsync(
            m => m.Delivery == MessageDeliveryKind.Acknowledged
                && m.MessageId == dispatched.MessageId,
            $"{typeof(T).Name} acknowledged",
            cancellationToken);
    }

    private sealed class LenientDisposal(InMemoryTestHost host) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await host.DisposeAsync();
            }
            catch (MessageTrackingException)
            {
            }
        }
    }
}
