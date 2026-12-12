using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reactive.Linq;
using HotChocolate.Adapters.Mcp.Diagnostics;
using HotChocolate.Adapters.Mcp.Storage;
using HotChocolate.Utilities;
using HotChocolate.Validation;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using static ModelContextProtocol.Protocol.NotificationMethods;

namespace HotChocolate.Adapters.Mcp;

internal sealed class McpStorageObserver : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(initialCount: 1, maxCount: 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationToken _ct;
    private readonly ISchemaDefinition _schema;
    private readonly McpFeatureRegistry _registry;
    private readonly OperationToolFactory _toolFactory;
    private readonly ConcurrentDictionary<string, McpServer> _mcpServers;
    private readonly IMcpStorage _storage;
    private readonly IMcpDiagnosticEvents _diagnosticEvents;
    private IDisposable? _promptsSubscription;
    private IDisposable? _toolsSubscription;
#if NET10_0_OR_GREATER
    private ImmutableDictionary<string, (Prompt, ImmutableArray<PromptMessage>)> _prompts = [];
    private ImmutableDictionary<string, OperationTool> _tools = [];
#else
    private ImmutableDictionary<string, (Prompt, ImmutableArray<PromptMessage>)> _prompts
        = ImmutableDictionary<string, (Prompt, ImmutableArray<PromptMessage>)>.Empty;
    private ImmutableDictionary<string, OperationTool> _tools = ImmutableDictionary<string, OperationTool>.Empty;
#endif
    private static readonly DocumentValidator s_documentValidator
        = DocumentValidatorBuilder.New().AddDefaultRules().Build();
    private bool _disposed;

    public McpStorageObserver(
        ISchemaDefinition schema,
        McpFeatureRegistry registry,
        OperationToolFactory toolFactory,
        ConcurrentDictionary<string, McpServer> mcpServers,
        IMcpStorage storage,
        IMcpDiagnosticEvents diagnosticEvents)
    {
        _schema = schema;
        _registry = registry;
        _toolFactory = toolFactory;
        _mcpServers = mcpServers;
        _storage = storage;
        _diagnosticEvents = diagnosticEvents;
        _ct = _cts.Token;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // Re-check inside the lock so a concurrent StartAsync call can't pass the
            // outside check and then overwrite this caller's subscriptions.
            if (_promptsSubscription is not null || _toolsSubscription is not null)
            {
                return;
            }

            _promptsSubscription = _storage
                .Buffer<PromptStorageEventArgs>(TimeSpan.FromMilliseconds(500), 10)
                .Where(batch => batch.Count > 0)
                .Subscribe(_ => HandlePromptsChangedAsync().FireAndForget());

            _toolsSubscription = _storage
                .Buffer<OperationToolStorageEventArgs>(TimeSpan.FromMilliseconds(500), 10)
                .Where(batch => batch.Count > 0)
                .Subscribe(_ => HandleToolsChangedAsync().FireAndForget());

            await Task
                .WhenAll(
                    InitializePromptsAsync(cancellationToken),
                    InitializeToolsAsync(cancellationToken))
                .ConfigureAwait(false);
        }
        finally
        {
            try
            {
                _semaphore.Release();
            }
            catch (ObjectDisposedException)
            {
                // Dispose() may have raced ahead and disposed the semaphore.
            }
        }
    }

    private async Task InitializePromptsAsync(CancellationToken cancellationToken)
    {
        using var scope = _diagnosticEvents.InitializePrompts();
        await RebuildPromptsAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task InitializeToolsAsync(CancellationToken cancellationToken)
    {
        using var scope = _diagnosticEvents.InitializeTools();
        await RebuildToolsAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task HandlePromptsChangedAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await _semaphore.WaitAsync(_ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        var rebuildSucceeded = false;
        try
        {
            if (_disposed)
            {
                return;
            }

            using var scope = _diagnosticEvents.UpdatePrompts();
            await RebuildPromptsAsync(_ct).ConfigureAwait(false);
            rebuildSucceeded = true;
        }
        catch
        {
            // Ignore unexpected exceptions while processing updates.
        }
        finally
        {
            try
            {
                _semaphore.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (!rebuildSucceeded)
        {
            return;
        }

        foreach (var mcpServer in _mcpServers.Values)
        {
            mcpServer.SendNotificationAsync(PromptListChangedNotification, cancellationToken: _ct).FireAndForget();
        }
    }

    private async Task HandleToolsChangedAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await _semaphore.WaitAsync(_ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        var rebuildSucceeded = false;
        try
        {
            if (_disposed)
            {
                return;
            }

            using var scope = _diagnosticEvents.UpdateTools();
            await RebuildToolsAsync(_ct).ConfigureAwait(false);
            rebuildSucceeded = true;
        }
        catch
        {
            // Ignore unexpected exceptions while processing updates.
        }
        finally
        {
            try
            {
                _semaphore.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (!rebuildSucceeded)
        {
            return;
        }

        foreach (var mcpServer in _mcpServers.Values)
        {
            mcpServer.SendNotificationAsync(ToolListChangedNotification, cancellationToken: _ct).FireAndForget();
        }
    }

    private async Task RebuildPromptsAsync(CancellationToken cancellationToken)
    {
        var prompts = ImmutableDictionary.CreateBuilder<string, (Prompt, ImmutableArray<PromptMessage>)>();

        foreach (var promptDefinition in await _storage
            .GetPromptDefinitionsAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            // When multiple definitions share a name (e.g. across collections published to the
            // same stage), the first one wins in storage iteration order.
            if (prompts.ContainsKey(promptDefinition.Name))
            {
                continue;
            }

            var prompt = PromptFactory.CreatePrompt(promptDefinition);
            prompts.Add(promptDefinition.Name, prompt);
        }

        _prompts = prompts.ToImmutable();
        _registry.UpdatePrompts(_prompts);
    }

    private async Task RebuildToolsAsync(CancellationToken cancellationToken)
    {
        var tools = ImmutableDictionary.CreateBuilder<string, OperationTool>();
        var invalidFallbacks = new Dictionary<string, OperationToolDefinition>(StringComparer.Ordinal);

        foreach (var toolDefinition in await _storage
            .GetOperationToolDefinitionsAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            // When multiple definitions share a name (e.g. across collections published to
            // the same stage), the first valid one wins. A later valid duplicate is skipped
            // here; an earlier invalid duplicate is overridden once the valid one arrives.
            if (tools.ContainsKey(toolDefinition.Name))
            {
                continue;
            }

            var validationResult = s_documentValidator.Validate(_schema, toolDefinition.Document);

            if (validationResult.HasErrors)
            {
                _diagnosticEvents.ValidationErrors(validationResult.Errors);
                // Remember the first invalid definition per name as a fallback. It is only
                // surfaced if no valid duplicate exists.
                invalidFallbacks.TryAdd(toolDefinition.Name, toolDefinition);
                continue;
            }

            try
            {
                tools.Add(toolDefinition.Name, _toolFactory.CreateTool(toolDefinition));
            }
            catch (Exception exception)
            {
                _diagnosticEvents.ToolCreationFailed(toolDefinition.Name, exception);
                // Treat a definition the tool factory cannot build a tool for like an
                // invalid one, so a single broken definition does not take down the
                // remaining tools.
                invalidFallbacks.TryAdd(toolDefinition.Name, toolDefinition);
            }
        }

        // For names with no valid definition at all, surface the first invalid one so calls
        // to it return the "unavailable" error rather than tool-not-found.
        foreach (var (name, definition) in invalidFallbacks)
        {
            if (!tools.ContainsKey(name))
            {
                tools.Add(name, OperationToolFactory.CreateInvalidTool(definition));
            }
        }

        _tools = tools.ToImmutable();
        _registry.UpdateTools(_tools);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _promptsSubscription?.Dispose();
        _toolsSubscription?.Dispose();
        _cts.Cancel();
        _cts.Dispose();
        _semaphore.Dispose();
        _promptsSubscription = null;
        _toolsSubscription = null;
    }
}
