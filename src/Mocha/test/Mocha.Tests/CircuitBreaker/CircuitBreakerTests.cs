using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Mocha.Transport.InMemory;

namespace Mocha.Tests;

public sealed class CircuitBreakerMiddlewareTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_breakDuration = TimeSpan.FromMinutes(5);
    private static readonly DateTimeOffset s_start = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ClosedCircuit_Should_AllowMessageToFlow_When_HandlerSucceeds()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddEventHandler<AlwaysSucceedHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new TestEvent { Data = "ok-1" }, CancellationToken.None);

        // assert
        Assert.True(await recorder.WaitAsync(s_timeout));
        Assert.Single(recorder.Messages);
    }

    [Fact]
    public async Task ClosedCircuit_Should_AllowMultipleMessagesToFlow_When_AllHandlersSucceed()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddEventHandler<AlwaysSucceedHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new TestEvent { Data = "ok-1" }, CancellationToken.None);
        await bus.PublishAsync(new TestEvent { Data = "ok-2" }, CancellationToken.None);
        await bus.PublishAsync(new TestEvent { Data = "ok-3" }, CancellationToken.None);

        // assert
        Assert.True(await recorder.WaitAsync(s_timeout, expectedCount: 3));
        Assert.Equal(3, recorder.Messages.Count);
    }

    [Fact]
    public async Task MessagingRuntime_Should_Survive_When_HandlerRepeatedlyFails()
    {
        // arrange
        var counter = new InvocationCounter();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(counter);
            b.AddEventHandler<AlwaysThrowingHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act - send many failing messages
        for (var i = 0; i < 10; i++)
        {
            await bus.PublishAsync(new TestEvent { Data = $"fail-{i}" }, CancellationToken.None);
        }

        await Task.Delay(2000, TestContext.Current.CancellationToken); // Wait for async processing

        // assert - runtime still alive
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        Assert.True(runtime.IsStarted);
    }

    [Fact]
    public async Task CircuitBreaker_Should_AllowMessagesToFlow_When_CustomConfiguredAndHandlerSucceeds()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddCircuitBreaker(o =>
            {
                o.FailureRatio = 0.5;
                o.MinimumThroughput = 5;
                o.BreakDuration = TimeSpan.FromSeconds(2);
                o.SamplingDuration = TimeSpan.FromSeconds(5);
            });
            b.AddEventHandler<AlwaysSucceedHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new TestEvent { Data = "custom-1" }, CancellationToken.None);

        // assert - messages still flow when circuit is closed
        Assert.True(await recorder.WaitAsync(s_timeout));
        Assert.Single(recorder.Messages);
    }

    [Fact]
    public async Task CircuitBreaker_Should_AllowMessagesToFlow_When_ExplicitlyDisabled()
    {
        // arrange - explicitly disable the circuit breaker
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddCircuitBreaker(o => o.Enabled = false);
            b.AddEventHandler<AlwaysSucceedHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new TestEvent { Data = "disabled-cb" }, CancellationToken.None);

        // assert
        Assert.True(await recorder.WaitAsync(s_timeout));
        Assert.Single(recorder.Messages);
    }

    [Fact]
    public async Task CircuitBreaker_Should_Survive_When_SensitivelyConfiguredAndHandlerFails()
    {
        // arrange - configure a very sensitive circuit breaker
        var counter = new InvocationCounter();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(counter);
            b.AddCircuitBreaker(o =>
            {
                o.FailureRatio = 0.1;
                o.MinimumThroughput = 2;
                o.BreakDuration = TimeSpan.FromSeconds(5);
                o.SamplingDuration = TimeSpan.FromSeconds(10);
            });
            b.AddEventHandler<AlwaysThrowingHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act - send failing messages
        for (var i = 0; i < 5; i++)
        {
            await bus.PublishAsync(new TestEvent { Data = $"fail-{i}" }, CancellationToken.None);
        }

        // Wait for at least MinimumThroughput (2) handler invocations instead of
        // relying on a fixed delay which is flaky on slow CI runners.
        Assert.True(
            await counter.WaitForCountAsync(2, s_timeout),
            $"Expected at least 2 invocations (MinimumThroughput), but got {counter.Count}");
    }

    [Theory]
    [InlineData(CircuitKind.Consumer)]
    [InlineData(CircuitKind.Transport)]
    public async Task CircuitBreaker_Should_AllowMessagesToFlowAgain_When_RecoveredFromOpenState(
        CircuitKind circuit)
    {
        // arrange
        await using var bus = await OpenCircuitBus.StartAsync(circuit);
        bus.Time.Advance(s_breakDuration + TimeSpan.FromSeconds(1));

        // act
        await bus.PublishAsync("third");

        // assert
        Assert.True(await bus.Recorder.WaitAsync(s_timeout));
        Assert.Equal(0, bus.Observer.UnreadWaits);
    }

    [Theory]
    [InlineData(CircuitKind.Consumer)]
    [InlineData(CircuitKind.Transport)]
    public async Task CircuitBreaker_Should_ReportOneWait_When_AMessageMeetsAnOpenCircuit(
        CircuitKind circuit)
    {
        // arrange
        await using var bus = await OpenCircuitBus.StartAsync(circuit);
        // Moving the clock inside the report ends the wait only if its timer is already armed.
        bus.Observer.OnWait = delivery => bus.Time.Advance(delivery.Delay!.Value);

        // act
        await bus.PublishAsync("third");

        // assert
        Assert.True(await bus.Recorder.WaitAsync(s_timeout));
        var wait = await bus.Observer.NextWaitAsync();
        Assert.Equal(
            (ParkedDeliveryKind.CircuitBreaker, s_start + s_breakDuration, s_breakDuration),
            (wait.Parked, wait.DueTime, wait.Delay));
        Assert.Equal(0, bus.Observer.UnreadWaits);
    }

    [Fact]
    public async Task CircuitBreaker_Should_KeepTheCircuitOpen_When_TheClockStandsShortOfTheBreak()
    {
        // arrange
        await using var bus = await OpenCircuitBus.StartAsync(CircuitKind.Consumer);
        var step = TimeSpan.FromMilliseconds(1);
        await bus.PublishAsync("third");
        var first = await bus.Observer.NextWaitAsync();
        bus.Time.Advance(s_breakDuration - step);

        // act
        await bus.PublishAsync("fourth");
        var second = await bus.Observer.NextWaitAsync();

        // assert
        Assert.Equal((step, first.DueTime), (second.Delay!.Value, second.DueTime));
        Assert.Equal(2, bus.Counter.Count);
    }

    [Fact]
    public async Task CircuitBreaker_Should_WaitOnce_When_TheBreakEndsAtAFractionOfAMillisecond()
    {
        // arrange
        await using var bus = await OpenCircuitBus.StartAsync(CircuitKind.Consumer);
        var fraction = TimeSpan.FromTicks(4_567);
        bus.Time.Advance(fraction);
        var left = s_breakDuration - fraction;
        var whole = TimeSpan.FromMilliseconds(Math.Floor(left.TotalMilliseconds));
        // Inside the report, so that a timer cut to whole milliseconds fires before the message
        // can go on.
        bus.Observer.OnWait = _ =>
        {
            bus.Observer.OnWait = null;
            bus.Time.Advance(whole);
        };
        await bus.PublishAsync("third");
        var wait = await bus.Observer.NextWaitAsync();

        // act
        bus.Time.Advance(left - whole);

        // assert
        Assert.True(await bus.Recorder.WaitAsync(s_timeout));
        Assert.Equal(left, wait.Delay);
        Assert.Equal(0, bus.Observer.UnreadWaits);
    }

    [Fact]
    public async Task CircuitBreaker_Should_WaitForTheClock_When_AnotherMessageProbesTheCircuit()
    {
        // arrange
        await using var bus = await OpenCircuitBus.StartAsync(CircuitKind.Consumer);
        var probe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bus.Handler.Gate = probe.Task;
        bus.Time.Advance(s_breakDuration);
        await bus.PublishAsync("probe");
        Assert.True(await bus.Counter.WaitForCountAsync(3, s_timeout));
        // The probe still runs at the instant at which its own break ends.
        bus.Time.Advance(s_breakDuration);
        var step = TimeSpan.FromMilliseconds(1);
        var now = bus.Time.GetUtcNow();

        // act
        await bus.PublishAsync("third");
        var first = await bus.Observer.NextWaitAsync();
        bus.Time.Advance(step);
        var second = await bus.Observer.NextWaitAsync();
        probe.SetResult();

        // assert
        Assert.Equal((step, now + step), (first.Delay!.Value, first.DueTime!.Value));
        Assert.Equal(s_breakDuration, second.Delay);
    }

    private static async Task<ServiceProvider> CreateBusAsync(Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        var builder = services.AddMessageBus();
        configure(builder);
        builder.AddInMemory();

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(CancellationToken.None);
        return provider;
    }

    public sealed class MessageRecorder
    {
        private readonly SemaphoreSlim _semaphore = new(0);
        public ConcurrentBag<object> Messages { get; } = [];

        public void Record(object message)
        {
            Messages.Add(message);
            _semaphore.Release();
        }

        public async Task<bool> WaitAsync(TimeSpan timeout, int expectedCount = 1)
        {
            for (var i = 0; i < expectedCount; i++)
            {
                if (!await _semaphore.WaitAsync(timeout))
                {
                    return false;
                }
            }

            return true;
        }
    }

    // ============================================================
    // Test Types
    // ============================================================

    public enum CircuitKind
    {
        Consumer,
        Transport
    }

    public sealed class InvocationCounter
    {
        private int _count;
        private readonly SemaphoreSlim _semaphore = new(0);
        public int Count => _count;

        public void Increment()
        {
            Interlocked.Increment(ref _count);
            _semaphore.Release();
        }

        public async Task<bool> WaitForCountAsync(int targetCount, TimeSpan timeout)
        {
            for (var i = 0; i < targetCount; i++)
            {
                if (!await _semaphore.WaitAsync(timeout))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Handler that throws for the first N invocations, then succeeds once its gate is open.
    /// </summary>
    public sealed class ConditionallyThrowingHandler(InvocationCounter counter, MessageRecorder recorder)
        : IEventHandler<TestEvent>
    {
        public int ThrowCount { get; set; } = int.MaxValue;

        public Task Gate { get; set; } = Task.CompletedTask;

        public async ValueTask HandleAsync(TestEvent message, CancellationToken ct)
        {
            var invocation = counter.Count;
            counter.Increment();

            if (invocation < ThrowCount)
            {
                throw new InvalidOperationException($"Failure #{invocation}");
            }

            await Gate.WaitAsync(ct);
            recorder.Record(message);
        }
    }

    public sealed class AlwaysThrowingHandler(InvocationCounter counter) : IEventHandler<TestEvent>
    {
        public ValueTask HandleAsync(TestEvent message, CancellationToken ct)
        {
            counter.Increment();
            throw new InvalidOperationException("Always fails");
        }
    }

    public sealed class AlwaysSucceedHandler(MessageRecorder recorder) : IEventHandler<TestEvent>
    {
        public ValueTask HandleAsync(TestEvent message, CancellationToken ct)
        {
            recorder.Record(message);
            return default;
        }
    }

    public sealed class TestEvent
    {
        public required string Data { get; init; }
    }

    /// <summary>
    /// A bus on a test clock whose circuit was opened by two failed messages.
    /// </summary>
    private sealed class OpenCircuitBus : IAsyncDisposable
    {
        private readonly FakeLoggerProvider _logs = new();
        private ServiceProvider _provider = null!;

        public FakeTimeProvider Time { get; } = new(s_start);

        public InvocationCounter Counter { get; } = new();

        public MessageRecorder Recorder { get; } = new();

        public CircuitObserver Observer { get; } = new();

        public ConditionallyThrowingHandler Handler
            => _provider.GetRequiredService<ConditionallyThrowingHandler>();

        public static async Task<OpenCircuitBus> StartAsync(CircuitKind circuit)
        {
            var bus = new OpenCircuitBus();
            var services = new ServiceCollection();
            services.AddLogging(logging => logging.AddProvider(bus._logs));
            services.AddSingleton<TimeProvider>(bus.Time);
            services.AddSingleton(bus.Counter);
            services.AddSingleton(bus.Recorder);
            services.AddSingleton<ConditionallyThrowingHandler>();
            var builder = services.AddMessageBus();
            builder.AddDiagnosticEventListener(bus.Observer);
            builder.AddEventHandler<ConditionallyThrowingHandler>();

            if (circuit == CircuitKind.Consumer)
            {
                builder.AddCircuitBreaker(o =>
                {
                    o.FailureRatio = 1.0;
                    o.MinimumThroughput = 2;
                    o.BreakDuration = s_breakDuration;
                    o.SamplingDuration = TimeSpan.FromSeconds(30);
                });
                builder.AddInMemory();
            }
            else
            {
                // The failure is raised inside the transport circuit breaker only.
                builder.ConfigureMessageBus(
                    b => b.UseReceive(FailingMiddleware(failures: 2), after: "TransportCircuitBreaker"));
                builder.AddInMemory(
                    transport => transport.ModifyOptions(
                        options => options.CircuitBreaker = new TransportCircuitBreakerOptions
                        {
                            FailureRatio = 1.0,
                            MinimumThroughput = 2,
                            BreakDuration = s_breakDuration,
                            SamplingDuration = TimeSpan.FromSeconds(30)
                        }));
            }

            bus._provider = services.BuildServiceProvider();
            bus.Handler.ThrowCount = circuit == CircuitKind.Consumer ? 2 : 0;
            var runtime = (MessagingRuntime)bus._provider.GetRequiredService<IMessagingRuntime>();
            await runtime.StartAsync(TestContext.Current.CancellationToken);

            await bus.PublishAsync("first");
            await bus.PublishAsync("second");
            await bus._logs.Collector.WaitForLogAsync(
                record => record.Id.Name == "CircuitOpen",
                s_timeout,
                TestContext.Current.CancellationToken);

            return bus;
        }

        public async Task PublishAsync(string data)
        {
            using var scope = _provider.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await bus.PublishAsync(
                new TestEvent { Data = data },
                TestContext.Current.CancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            await _provider.DisposeAsync();
            _logs.Dispose();
        }

        private static ReceiveMiddlewareConfiguration FailingMiddleware(int failures)
            => new(
                (_, next) => context => Interlocked.Decrement(ref failures) >= 0
                    ? throw new InvalidOperationException("The transport failed.")
                    : next(context),
                "Failing");
    }

    private sealed class CircuitObserver : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly Channel<MessageDeliveryEvent> _waits =
            Channel.CreateUnbounded<MessageDeliveryEvent>();

        public Action<MessageDeliveryEvent>? OnWait { get; set; }

        public int UnreadWaits => _waits.Reader.Count;

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.CircuitOpen)
            {
                OnWait?.Invoke(delivery);
                _waits.Writer.TryWrite(delivery);
            }
        }

        public Task<MessageDeliveryEvent> NextWaitAsync()
            => _waits.Reader
                .ReadAsync(TestContext.Current.CancellationToken)
                .AsTask()
                .WaitAsync(s_timeout, TestContext.Current.CancellationToken);
    }
}
