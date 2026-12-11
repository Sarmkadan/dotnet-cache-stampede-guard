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
    /// Repeated calls apply their delegates to the same options instance in call order.
    /// Throws <see cref="InvalidOperationException"/> when <c>configure</c> is supplied but
    /// <see cref="StampedeGuardOptions"/> is registered without an instance.
    /// </summary>
    public static IServiceCollection AddStampedeGuard(this IServiceCollection services, Action<StampedeGuardOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var optionsDescriptor = services.LastOrDefault(d => d.ServiceType == typeof(StampedeGuardOptions));
        var options = optionsDescriptor?.ImplementationInstance as StampedeGuardOptions;
        if (optionsDescriptor is not null && options is null && configure is not null)
        {
            throw new InvalidOperationException(
                "StampedeGuardOptions is registered without an instance; AddStampedeGuard(configure) cannot modify it. " +
                "Register an instance or call AddStampedeGuard before it.");
        }

        options ??= new StampedeGuardOptions();
        configure?.Invoke(options);
        if (options.DefaultPolicy is null)
        {
            throw new InvalidOperationException("StampedeGuardOptions.DefaultPolicy must not be null.");
        }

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
