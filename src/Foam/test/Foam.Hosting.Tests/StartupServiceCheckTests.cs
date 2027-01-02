using Foam.HostingFixtures;
using Foam.HostingFixtures.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Foam.Hosting.Tests;

public sealed class StartupServiceCheckTests
{
    private const string Namespace = "Foam.Hosting.Tests.";
    private const string Fixtures = "Foam.HostingFixtures.";

    [Fact]
    public async Task AddFoam_Should_CheckNothing_When_ValidateOnStartIsNotCalled()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        var hostedServices = CountHostedServices(builder.Services);

        // act
        builder.Services.AddFoam();
        var added = CountHostedServices(builder.Services) - hostedServices;
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        await using var scope = host.Services.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await executor.ExecuteAsync(new ReadCatalog(), TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal(0, added);
        Assert.Equal("FOAM904", error.Data["foam.code"]);
        await host.StopAsync(TestContext.Current.CancellationToken);

        static int CountHostedServices(IServiceCollection services)
            => services.Count(static descriptor => descriptor.ServiceType == typeof(IHostedService));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task ValidateOnStart_Should_FailTheStartBeforeOtherHostedServices_When_AServiceIsMissing(
        string environment)
    {
        // arrange
        var other = new RecordingService();
        var builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { EnvironmentName = environment });
        builder.Services.AddSingleton<IHostedService>(other);
        builder.Services.AddFoam().ValidateOnStart(RequireCatalog);
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal(
            "[FOAM928] Services needed by the application's steps are not registered. "
                + $"No service of type '{Namespace}Catalog' is registered for '{Namespace}FirstStep' at Steps.cs(1,2). "
                + "Register the services before the host is built, or remove 'ValidateOnStart()' if this host does not "
                + "run all of these steps. See https://chillicream.com/docs/foam/diagnostics/foam928 or "
                + "docs/diagnostics/foam928.md in the Foam package.",
            error.Message);
        Assert.Equal("FOAM928", error.Data["foam.code"]);
        Assert.Equal("docs/diagnostics/foam928.md", error.Data["foam.docs"]);
        Assert.Equal("https://chillicream.com/docs/foam/diagnostics/foam928", error.HelpLink);
        Assert.False(other.Started);
    }

    [Fact]
    public async Task ValidateOnStart_Should_CheckTheFinalRegistrations_When_ServicesAreRegisteredAfterTheCall()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder
            .Services.AddFoam()
            .ValidateOnStart(static check =>
                check.Add(
                    typeof(FirstStep),
                    [typeof(IStore<string>), typeof(Clock), typeof(Catalog)],
                    new SourceLocation("Steps.cs", 1, 2))
            );
        builder.Services.AddSingleton(typeof(IStore<>), typeof(Store<>));
        builder.Services.AddScoped<Clock>();
        builder.Services.AddKeyedSingleton<Catalog>("archive");
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Contains($"No service of type '{Namespace}Catalog'", error.Message);
        Assert.DoesNotContain("IStore", error.Message);
        Assert.DoesNotContain("Clock", error.Message);
    }

    [Fact]
    public async Task ValidateOnStart_Should_ListEveryMissingServiceOnce_When_ManyStepsNeedThem()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder
            .Services.AddFoam()
            .ValidateOnStart(static check =>
            {
                check.Add(typeof(FirstStep), [typeof(Catalog), typeof(Clock), typeof(Catalog)], location: null);
                check.Add(typeof(FirstStep), [typeof(Catalog)], new SourceLocation("Steps.cs", 9, 9));
                check.Add(typeof(SecondStep), [typeof(Catalog)], new SourceLocation("Steps.cs", 2, 2));
                check.Add(typeof(ThirdStep), [typeof(Catalog)], new SourceLocation("Steps.cs", 3, 2));
                check.Add(typeof(FourthStep), [typeof(Catalog)], new SourceLocation("Steps.cs", 4, 2));
                check.Add(typeof(FifthStep), [typeof(Catalog)], new SourceLocation("Steps.cs", 5, 2));
                check.Add(typeof(SixthStep), [typeof(Catalog)], new SourceLocation("Steps.cs", 6, 2));
                check.Add(typeof(SeventhStep), [typeof(Catalog)], new SourceLocation("Steps.cs", 7, 2));
            });
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Contains(
            $"No service of type '{Namespace}Catalog' is registered for "
                + $"'{Namespace}FirstStep' at an unknown location, "
                + $"'{Namespace}SecondStep' at Steps.cs(2,2), "
                + $"'{Namespace}ThirdStep' at Steps.cs(3,2), "
                + $"'{Namespace}FourthStep' at Steps.cs(4,2), "
                + $"'{Namespace}FifthStep' at Steps.cs(5,2) and 2 more steps. "
                + $"No service of type '{Namespace}Clock' is registered for "
                + $"'{Namespace}FirstStep' at an unknown location. Register the services",
            error.Message);
    }

    [Theory]
    [InlineData(5, "")]
    [InlineData(6, " and 1 more step")]
    public async Task ValidateOnStart_Should_CountTheStepsItDoesNotName_When_ManyStepsNeedOneService(
        int count,
        string tail)
    {
        // arrange
        Type[] steps =
        [
            typeof(FirstStep),
            typeof(SecondStep),
            typeof(ThirdStep),
            typeof(FourthStep),
            typeof(FifthStep),
            typeof(SixthStep)
        ];
        var builder = Host.CreateApplicationBuilder();
        builder
            .Services.AddFoam()
            .ValidateOnStart(check =>
            {
                foreach (var step in steps.Take(count))
                {
                    check.Add(step, [typeof(Catalog)], location: null);
                }
            });
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Contains($"'{Namespace}FifthStep' at an unknown location{tail}. Register the services", error.Message);
    }

    [Theory]
    [InlineData(typeof(GroupedCatalog), "ReadCatalog")]
    [InlineData(typeof(GroupedArchive), "LoadArchive")]
    public async Task ValidateOnStart_Should_NameTheMissingService_When_OnlyAGroupedStepNeedsIt(
        Type missing,
        string step)
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFoam().ValidateOnStart();
        AddStepServices(builder.Services, missing);
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal("FOAM928", error.Data["foam.code"]);
        Assert.Contains(
            $"No service of type '{missing.FullName}' is registered for '{Namespace}GroupedStartupSteps.{step}' at "
                + "GroupedStartupSteps.cs(",
            error.Message);
    }

    [Fact]
    public async Task ValidateOnStart_Should_NameTheStepAndItsDeclaration_When_AListedStepNeedsAMissingService()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFoam().ValidateOnStart();
        AddStepServices(builder.Services, typeof(AuditLog));
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Contains(
            $"No service of type '{Namespace}AuditLog' is registered for '{Namespace}WriteAudit' at "
                + "StartupSteps.cs(17,17). Register the services",
            error.Message);
        Assert.Equal("FOAM928", error.Data["foam.code"]);
    }

    [Fact]
    public async Task ValidateOnStart_Should_FailTheStart_When_OnlyAClosedGenericStepNeedsAMissingService()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFoam().ValidateOnStart();
        builder.Services.AddSingleton<Catalog>();
        builder.Services.AddSingleton<AuditLog>();
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Contains(
            $"No service of type '{Namespace}IStore<{Namespace}Archive>' is registered for "
                + $"'{Namespace}ReadStore<{Namespace}Archive>' at ",
            error.Message);
        Assert.Contains("StartupSteps.cs(", error.Message);
        Assert.DoesNotContain("AuditLog", error.Message);
    }

    [Fact]
    public async Task ValidateOnStart_Should_FailTheStart_When_OnlyAParallelForEachBodyNeedsAMissingService()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFoam().ValidateOnStart();
        AddStepServices(builder.Services, typeof(IStore<Ledger>));
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Contains(
            $"No service of type '{Namespace}IStore<{Namespace}Ledger>' is registered for "
                + $"'{Namespace}ReadStore<{Namespace}Ledger>' at ",
            error.Message);
    }

    [Fact]
    public async Task ValidateOnStart_Should_FailTheStart_When_OnlyAValidateBranchNeedsAMissingService()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFoam().ValidateOnStart();
        AddStepServices(builder.Services, typeof(IStore<Vault>));
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Contains(
            $"No service of type '{Namespace}IStore<{Namespace}Vault>' is registered for "
                + $"'{Namespace}ReadStore<{Namespace}Vault>' at ",
            error.Message);
    }

    [Fact]
    public async Task ValidateOnStart_Should_NameTheCall_When_TheHostClosesAGenericStepOfAReferencedProject()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFoam().ValidateOnStart();
        AddStepServices(builder.Services, typeof(IStock<Archive>));
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Contains(
            $"not registered. No service of type '{Fixtures}Domain.IStock<{Namespace}Archive>' is registered for "
                + $"'{Fixtures}Domain.CountStock<{Namespace}Archive>' at StartupSteps.cs(56,37). Register the services",
            error.Message);
        Assert.Equal("FOAM928", error.Data["foam.code"]);
    }

    [Fact]
    public async Task ValidateOnStart_Should_NameTheCall_When_AHostCompositionCallsALeafThatIsOnNoList()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        // The steps of a package are on no list that the host checks, so only the plan of the caller leads to them.
        builder.Services.AddFoam().ValidateOnStart(static check => check.Add(ReadPrice.Plan.Root));
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Contains(
            $"not registered. No service of type '{Fixtures}Domain.IPriceList' is registered for "
                + $"'{Fixtures}Domain.GetPrice' at StartupSteps.cs(62,37). Register the services",
            error.Message);
        Assert.Equal("FOAM928", error.Data["foam.code"]);
    }

    [Fact]
    public async Task ValidateOnStart_Should_StartAndRunTheSteps_When_TheServicesOfImportedLeavesAreRegistered()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFoam().ValidateOnStart();
        AddStepServices(builder.Services);
        builder.Services.AddSingleton<IStock<Archive>, Inventory>().AddSingleton<IPriceList, Inventory>();
        using var host = builder.Build();

        // act
        await host.StartAsync(TestContext.Current.CancellationToken);
        await using var scope = host.Services.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
        var stock = await executor.ExecuteAsync(new CountArchiveStock(), TestContext.Current.CancellationToken);
        var price = await executor.ExecuteAsync(new ReadPrice(), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal((1, 1), (stock.Value, price.Value));
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ValidateOnStart_Should_ReportTheStepsOfReferencedProjects_When_TheirServicesAreMissing()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFoam().ValidateOnStart();
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Contains($"registered for '{Fixtures}PlaceOrder' at ", error.Message);
        Assert.Contains($"registered for '{Fixtures}Domain.GetPrice' at ", error.Message);
        Assert.Contains($"registered for '{Fixtures}Domain.ReserveStock' at ", error.Message);
        Assert.Contains($"'{Namespace}ReadCatalog' at ", error.Message);
    }

    [Fact]
    public async Task AddFixtures_Should_ReportTheStepsOfTheLibraryAndItsReferences_When_TheHostDoesNotValidate()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFixtures();
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Contains($"registered for '{Fixtures}PlaceOrder' at ", error.Message);
        Assert.Contains($"registered for '{Fixtures}Domain.GetPrice' at ", error.Message);
        Assert.Contains($"registered for '{Fixtures}Domain.ReserveStock' at ", error.Message);
        Assert.DoesNotContain(Namespace, error.Message);
    }

    [Fact]
    public async Task ValidateOnStart_Should_ReportEachStepOnce_When_TheHostAndALibraryBothCallIt()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFixtures();
        builder.Services.AddFoam().ValidateOnStart();
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal(1, CountOccurrences(error.Message, $"'{Fixtures}PlaceOrder'"));
        Assert.Equal(1, CountOccurrences(error.Message, $"'{Fixtures}Domain.GetPrice'"));
        Assert.Equal(1, CountOccurrences(error.Message, $"'{Fixtures}Domain.ReserveStock'"));
        Assert.Equal(1, CountOccurrences(error.Message, $"'{Namespace}WriteAudit'"));
    }

    [Fact]
    public async Task ValidateOnStart_Should_NameTheOperationAndStep_When_AReusedPlanRunsInsideAPrivateMethod()
    {
        // arrange
        var ordinary = Host.CreateApplicationBuilder();
        ordinary.Services.AddFoam().ValidateOnStart(static check => check.Add(CountCatalog.Plan.Root));
        using var ordinaryHost = ordinary.Build();
        var local = Host.CreateApplicationBuilder();
        local
            .Services.AddFoam()
            .ValidateOnStart(static check =>
            {
                check.Add(CountCatalog.Plan.Root);
                check.Add(CountCatalogThroughPrivateMethods.Plan.Root);
            });
        using var localHost = local.Build();
        var token = TestContext.Current.CancellationToken;

        // act
        var control = await Assert.ThrowsAsync<InvalidOperationException>(() => ordinaryHost.StartAsync(token));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => localHost.StartAsync(token));

        // assert
        Assert.Equal("FOAM928", error.Data["foam.code"]);
        var advice = control.Message.IndexOf(". Register the services", StringComparison.Ordinal);
        const string owner = $"{Namespace}CountCatalogThroughPrivateMethods";
        Assert.Equal(control.Message.Insert(advice, $" via '{owner}.Load' > '{owner}.Count'"), error.Message);
    }

    [Fact]
    public async Task ValidateOnStart_Should_Start_When_EveryServiceOfTheAssemblyIsRegistered()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFoam().ValidateOnStart();
        AddStepServices(builder.Services);
        using var host = builder.Build();

        // act
        await host.StartAsync(TestContext.Current.CancellationToken);

        // assert
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ValidateOnStart_Should_CheckEachListOnce_When_ItIsCalledRepeatedly()
    {
        // arrange
        var first = 0;
        var second = 0;
        Action<ServiceCheck> firstSteps = _ => first++;
        Action<ServiceCheck> secondSteps = _ => second++;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFoam().ValidateOnStart(firstSteps).ValidateOnStart(firstSteps);
        builder.Services.AddFoam().ValidateOnStart(secondSteps).ValidateOnStart(firstSteps);
        using var host = builder.Build();

        // act
        await host.StartAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, first);
        Assert.Equal(1, second);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ValidateOnStart_Should_ReportAMissingServiceOfACallee_When_APlanIsAdded()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddFoam().ValidateOnStart(static check => check.Add(CountCatalog.Plan.Root));
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal("FOAM928", error.Data["foam.code"]);
        Assert.Contains(
            $"No service of type '{Namespace}Catalog' is registered for '{Namespace}ReadCatalog' at ",
            error.Message);
        Assert.Contains("StartupServiceCheckTests.cs(", error.Message);
    }

    [Fact]
    public async Task ValidateOnStart_Should_Start_When_APlanHasACallThatCannotBeInspected()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder
            .Services.AddFoam()
            .ValidateOnStart(static check =>
                check.Add(PlanNode.CallAsync<ReadCatalog, ReadCatalog, int>(static (ref root, _) => root))
            );
        using var host = builder.Build();

        // act
        await host.StartAsync(TestContext.Current.CancellationToken);

        // assert
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ValidateOnStart_Should_FailTheStart_When_TheProviderSuppliesNoProbe()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        builder.ConfigureContainer(new NoProbeFactory());
        builder.Services.AddSingleton<Catalog>();
        builder.Services.AddFoam().ValidateOnStart(RequireCatalog);
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal(
            "[FOAM929] Cannot check the application's steps at startup. "
                + "The provider supplies no 'IServiceProviderIsService' probe. "
                + "Use a provider that supports checking registrations without resolving services, or remove "
                + "'ValidateOnStart()'. See https://chillicream.com/docs/foam/diagnostics/foam929 or "
                + "docs/diagnostics/foam929.md in the Foam package.",
            error.Message);
        Assert.Equal("FOAM929", error.Data["foam.code"]);
    }

    [Fact]
    public async Task ValidateOnStart_Should_FailTheStart_When_NoAssemblySuppliedItsSteps()
    {
        // arrange
        var builder = Host.CreateApplicationBuilder();
        // Called by name so that this never binds a generated 'ValidateOnStart()' that supplies steps.
        FoamServiceCheckExtensions.ValidateOnStart(builder.Services.AddFoam());
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal(
            "[FOAM929] Cannot check the application's steps at startup. "
                + "No assembly that calls 'ValidateOnStart' supplied its steps. "
                + "Build the project that calls 'ValidateOnStart' with the Foam source generator, or remove "
                + "'ValidateOnStart()'. See https://chillicream.com/docs/foam/diagnostics/foam929 or "
                + "docs/diagnostics/foam929.md in the Foam package.",
            error.Message);
    }

    [Fact]
    public async Task ValidateOnStart_Should_LeaveTheContainerUsable_When_ThereIsNoHost()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddFoam().ValidateOnStart(RequireCatalog);

        // act
        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();

        // assert
        Assert.NotNull(executor);
    }

    [Fact]
    public async Task ValidateOnStart_Should_RunNextToOptionsValidation_When_BothAreRegistered()
    {
        // arrange
        var optionsChecked = false;
        var stepsChecked = false;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddOptions<RetentionOptions>().Validate(_ => optionsChecked = true).ValidateOnStart();
        builder.Services.AddFoam().ValidateOnStart(_ => stepsChecked = true);
        using var host = builder.Build();

        // act
        await host.StartAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.True(optionsChecked);
        Assert.True(stepsChecked);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static void RequireCatalog(ServiceCheck check)
        => check.Add(typeof(FirstStep), [typeof(Catalog)], new SourceLocation("Steps.cs", 1, 2));

    private static void AddStepServices(IServiceCollection services, Type? missing = null)
    {
        Type[] stepServices =
        [
            typeof(Catalog),
            typeof(AuditLog),
            typeof(GroupedCatalog),
            typeof(GroupedArchive),
            typeof(IStore<Archive>),
            typeof(IStore<Ledger>),
            typeof(IStore<Vault>),
            typeof(IOrderBook),
            typeof(IPriceList),
            typeof(IStock<Archive>),
            typeof(IWarehouse)
        ];
        foreach (var service in stepServices.Where(service => service != missing))
        {
            services.AddSingleton(service, static _ => throw new InvalidOperationException("Resolved a service."));
        }
    }

    private static int CountOccurrences(string message, string value) => message.Split(value).Length - 1;

    private sealed class RecordingService : IHostedService
    {
        public bool Started { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    // Stands in for a third-party container without a probe: hosted services receive that container.
    private sealed class NoProbeFactory : IServiceProviderFactory<IServiceCollection>
    {
        public IServiceCollection CreateBuilder(IServiceCollection services) => services;

        public IServiceProvider CreateServiceProvider(IServiceCollection services)
        {
            var provider = new NoProbeProvider();
            for (var i = 0; i < services.Count; i++)
            {
                if (services[i].ServiceType == typeof(IHostedService)
                    && services[i].ImplementationType is { } implementation)
                {
                    services[i] = ServiceDescriptor.Singleton(
                        typeof(IHostedService),
                        _ => ActivatorUtilities.CreateInstance(provider, implementation));
                }
            }

            provider.Inner = services.BuildServiceProvider();
            return provider;
        }
    }

    private sealed class NoProbeProvider : IServiceProvider, IAsyncDisposable
    {
        public ServiceProvider Inner { get; set; } = null!;

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IServiceProvider))
            {
                return this;
            }

            return serviceType == typeof(IServiceProviderIsService) ? null : Inner.GetService(serviceType);
        }

        public ValueTask DisposeAsync() => Inner.DisposeAsync();
    }
}

internal sealed class Catalog
{
    public int Count => 3;
}

internal sealed class Clock;

internal interface IStore<T>;

internal sealed class Store<T> : IStore<T>;

internal sealed class Inventory : IStock<Archive>, IPriceList;

internal sealed class RetentionOptions;

internal sealed class FirstStep;

internal sealed class SecondStep;

internal sealed class ThirdStep;

internal sealed class FourthStep;

internal sealed class FifthStep;

internal sealed class SixthStep;

internal sealed class SeventhStep;

[Step]
internal sealed partial record ReadCatalog
{
    private int Execute(Catalog catalog) => catalog.Count;
}

[Step]
internal sealed partial record CountCatalog
{
    private IStep<int> Execute() => new ReadCatalog().Map(static count => count);
}

[Step]
internal sealed partial record CountCatalogThroughPrivateMethods
{
    private IStep<int> Execute() => Load();

    private IStep<int> Load() => Count();

    private IStep<int> Count() => new CountCatalog();
}
