using System.Data;
using HotChocolate.Subscriptions.Diagnostics;
using Npgsql;
using static HotChocolate.Subscriptions.Postgres.Properties.PostgresResources;

namespace HotChocolate.Subscriptions.Postgres;

internal sealed class ResilientNpgsqlConnection : IAsyncDisposable
{
    private const int WaitOnFailureInMs = 500;

    private readonly ISubscriptionDiagnosticEvents _diagnosticEvents;
    private readonly Func<CancellationToken, ValueTask<NpgsqlConnection>> _connectionFactory;
    private readonly Func<CancellationToken, ValueTask> _onConnect;
    private readonly Func<CancellationToken, ValueTask> _onDisconnect;
    private readonly AsyncTaskDispatcher _asyncTaskDispatcher;
    private readonly SemaphoreSlim _sync = new(1, 1);

    public ResilientNpgsqlConnection(
        ISubscriptionDiagnosticEvents diagnosticEvents,
        Func<CancellationToken, ValueTask<NpgsqlConnection>> connectionFactory,
        Func<CancellationToken, ValueTask> onConnect,
        Func<CancellationToken, ValueTask> onDisconnect)
    {
        _diagnosticEvents = diagnosticEvents;
        _connectionFactory = connectionFactory;
        _onConnect = onConnect;
        _onDisconnect = onDisconnect;
        _asyncTaskDispatcher = new AsyncTaskDispatcher(OnReconnectAsync);
    }

    public NpgsqlConnection? Connection { get; private set; }

    public async Task Initialize(CancellationToken cancellationToken)
    {
        await _asyncTaskDispatcher.Initialize(cancellationToken).ConfigureAwait(false);
    }

    private async Task OnReconnectAsync(CancellationToken cancellationToken)
    {
        await _sync.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Disconnect(cancellationToken).ConfigureAwait(false);
            await Connect(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // when we fail to reconnect, it's probably because we could establish a connection to
            // the database. We need to trigger the reconnection again, so that it tries to connect
            // again.
            // To avoid uncontrolled requests to the database, we wait waitTimeInMs before we
            // trigger

            var message = string
                .Format(ResilientConnection_FailedToConnect, WaitOnFailureInMs, ex.Message);
            _diagnosticEvents.ProviderInfo(message);

            try
            {
                await Task.Delay(WaitOnFailureInMs, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // make sure that in case of a cancellation or other issues, we do not deadlock the
                // reconnection
            }

            RequestReconnect();
        }
        finally
        {
            _sync.Release();
        }
    }

    private async Task Connect(CancellationToken cancellationToken)
    {
        var connection = await _connectionFactory(cancellationToken).ConfigureAwait(false);
        if (connection.State == ConnectionState.Closed)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        connection.StateChange += OnConnectionStateChanged;
        Connection = connection;

        await _onConnect(cancellationToken).ConfigureAwait(false);
    }

    private async Task Disconnect(CancellationToken cancellationToken)
    {
        try
        {
            if (Connection is not null)
            {
                Connection.StateChange -= OnConnectionStateChanged;

                try
                {
                    await _onDisconnect(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // on disconnect we ignore all exceptions
                }

                await Connection.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // on disconnect we ignore all exceptions
        }

        Connection = null;
    }

    private void OnConnectionStateChanged(object sender, StateChangeEventArgs e)
    {
        if (e.CurrentState is ConnectionState.Broken or ConnectionState.Closed)
        {
            _diagnosticEvents.ProviderInfo(ResilientConnection_LostConnection);
            RequestReconnect();
        }
    }

    private void RequestReconnect()
    {
        try
        {
            _asyncTaskDispatcher.Dispatch();
        }
        catch (ObjectDisposedException)
        {
            // a disposed connection does not reconnect
        }
    }

    /// <summary>
    /// Stops reconnecting and closes the connection.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _asyncTaskDispatcher.DisposeAsync().ConfigureAwait(false);

        await _sync.WaitAsync().ConfigureAwait(false);
        try
        {
            await Disconnect(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _sync.Release();
        }
    }
}
