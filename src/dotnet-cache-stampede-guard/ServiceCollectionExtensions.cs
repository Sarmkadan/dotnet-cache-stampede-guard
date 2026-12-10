using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CacheStampedeGuard;

/// <summary>
/// DI registration for <see cref="StampedeGuard"/>.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers a singleton <see cref="StampedeGuard"/>, its <see cref="StampedeGuardMetrics"/>
    /// and <see cref="TimeProvider.System"/> unless a <see cref="TimeProvider"/> is already registered.
    /// </summary>
    public static IServiceCollection AddStampedeGuard(this IServiceCollection services, Action<StampedeGuardOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new StampedeGuardOptions();
        configure?.Invoke(options);
        options.DefaultPolicy.Validate();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(options);
        services.TryAddSingleton(sp => new StampedeGuardMetrics(sp.GetService<IMeterFactory>()));
        services.TryAddSingleton(sp => new StampedeGuard(
            sp.GetRequiredService<StampedeGuardOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<StampedeGuardMetrics>()));
        return services;
    }
}
