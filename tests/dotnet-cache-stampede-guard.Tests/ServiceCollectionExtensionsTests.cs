using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CacheStampedeGuard.Tests;

public class ServiceCollectionExtensionsTests
{
    [Fact]
    public void AddStampedeGuard_RegistersSingletonWithOptions()
    {
        var services = new ServiceCollection();
        services.AddStampedeGuard(o => o.KeyPrefix = "svc:");
        using var provider = services.BuildServiceProvider();

        var guard = provider.GetRequiredService<StampedeGuard>();
        Assert.Same(guard, provider.GetRequiredService<StampedeGuard>());
        Assert.Equal("svc:", provider.GetRequiredService<StampedeGuardOptions>().KeyPrefix);
        Assert.NotNull(provider.GetRequiredService<StampedeGuardMetrics>());
    }

    [Fact]
    public async Task AddStampedeGuard_UsesRegisteredTimeProvider()
    {
        var time = new FakeTimeProvider();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(time);
        services.AddStampedeGuard(o => o.DefaultPolicy = new StampedeGuardPolicy
        {
            SoftTtl = TimeSpan.FromSeconds(10),
            HardTtl = TimeSpan.FromSeconds(10),
            JitterRatio = 0,
            EarlyRefresh = null,
        });
        using var provider = services.BuildServiceProvider();
        var guard = provider.GetRequiredService<StampedeGuard>();
        var store = new InMemoryEnvelopeStore(time);

        await guard.GetOrComputeAsync(store, "k", _ => ValueTask.FromResult(1));
        time.Advance(TimeSpan.FromSeconds(11));
        var entry = await guard.GetOrComputeEntryAsync(store, "k", _ => ValueTask.FromResult(2));

        Assert.Equal(EntrySource.Origin, entry.Source);
        Assert.Equal(2, entry.Value);
    }

    [Fact]
    public void AddStampedeGuard_InvalidPolicy_Throws()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            services.AddStampedeGuard(o => o.DefaultPolicy = new StampedeGuardPolicy { SoftTtl = TimeSpan.Zero }));
    }

    [Fact]
    public void AddStampedeGuard_CalledTwice_AppliesBothDelegates()
    {
        var services = new ServiceCollection();
        services.AddStampedeGuard(o => o.KeyPrefix = "a:");
        services.AddStampedeGuard(o => o.DefaultPolicy = new StampedeGuardPolicy
        {
            SoftTtl = TimeSpan.FromSeconds(10),
            HardTtl = TimeSpan.FromSeconds(20),
            JitterRatio = 0,
            EarlyRefresh = null,
        });
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<StampedeGuardOptions>();
        Assert.Equal("a:", options.KeyPrefix);
        Assert.Equal(TimeSpan.FromSeconds(10), options.DefaultPolicy.SoftTtl);
        Assert.Single(services, d => d.ServiceType == typeof(StampedeGuardOptions));
        Assert.Single(services, d => d.ServiceType == typeof(StampedeGuard));
    }

    [Fact]
    public async Task AddStampedeGuard_DefaultThenConfigured_UsesConfiguredPrefix()
    {
        var services = new ServiceCollection();
        services.AddStampedeGuard();
        services.AddStampedeGuard(o => o.KeyPrefix = "shop:");
        using var provider = services.BuildServiceProvider();
        var guard = provider.GetRequiredService<StampedeGuard>();
        var store = new InMemoryEnvelopeStore();

        await guard.GetOrComputeAsync(store, "k", _ => ValueTask.FromResult(1));

        Assert.NotNull(await store.GetAsync("shop:k", default));
    }

    [Fact]
    public void AddStampedeGuard_SecondCallInvalidPolicy_Throws()
    {
        var services = new ServiceCollection();
        services.AddStampedeGuard();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            services.AddStampedeGuard(o => o.DefaultPolicy = new StampedeGuardPolicy { SoftTtl = TimeSpan.Zero }));
    }

    [Fact]
    public void AddStampedeGuard_PreRegisteredInstance_IsConfigured()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new StampedeGuardOptions { KeyPrefix = "x:" });
        services.AddStampedeGuard(o => o.KeyPrefix += "y:");
        using var provider = services.BuildServiceProvider();

        Assert.Equal("x:y:", provider.GetRequiredService<StampedeGuardOptions>().KeyPrefix);
    }

    [Fact]
    public void AddStampedeGuard_FactoryRegisteredOptions_WithConfigure_Throws()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_ => new StampedeGuardOptions());

        Assert.Throws<InvalidOperationException>(() => services.AddStampedeGuard(o => o.KeyPrefix = "x:"));
    }

    [Fact]
    public void AddStampedeGuard_NullDefaultPolicy_ThrowsInvalidOperation()
    {
        var services = new ServiceCollection();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            services.AddStampedeGuard(o => o.DefaultPolicy = null!));
        Assert.Equal("StampedeGuardOptions.DefaultPolicy must not be null.", ex.Message);
    }
}
