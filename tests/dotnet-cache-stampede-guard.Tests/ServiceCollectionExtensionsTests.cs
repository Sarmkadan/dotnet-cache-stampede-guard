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
}
