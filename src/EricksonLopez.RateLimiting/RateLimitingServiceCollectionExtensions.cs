// Copyright © Erickson Lopez. MIT License.
using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Provides extension methods for registering rate limiter services in an <see cref="IServiceCollection"/>.
/// </summary>
public static class RateLimitingServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="SlidingWindowRateLimiter"/> as a singleton <see cref="IRateLimiter"/> service.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="configure">The optional delegate used to configure <see cref="RateLimiterOptions"/>.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddSlidingWindowRateLimiter(
        this IServiceCollection services,
        Action<RateLimiterOptions>? configure = null)
    {
        RegisterOptions(services, configure);
        services.AddSingleton<IRateLimiter>(sp =>
            new SlidingWindowRateLimiter(
                sp.GetRequiredService<IOptions<RateLimiterOptions>>().Value,
                sp.GetService<TimeProvider>()));

        return services;
    }

    /// <summary>
    /// Registers the <see cref="TokenBucketRateLimiter"/> as a singleton <see cref="IRateLimiter"/> service.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="configure">The optional delegate used to configure <see cref="RateLimiterOptions"/>.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddTokenBucketRateLimiter(
        this IServiceCollection services,
        Action<RateLimiterOptions>? configure = null)
    {
        RegisterOptions(services, configure);
        services.AddSingleton<IRateLimiter>(sp =>
            new TokenBucketRateLimiter(
                sp.GetRequiredService<IOptions<RateLimiterOptions>>().Value,
                sp.GetService<TimeProvider>()));

        return services;
    }

    /// <summary>
    /// Registers the <see cref="FixedWindowRateLimiter"/> as a singleton <see cref="IRateLimiter"/> service.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="configure">The optional delegate used to configure <see cref="RateLimiterOptions"/>.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddFixedWindowRateLimiter(
        this IServiceCollection services,
        Action<RateLimiterOptions>? configure = null)
    {
        RegisterOptions(services, configure);
        services.AddSingleton<IRateLimiter>(sp =>
            new FixedWindowRateLimiter(
                sp.GetRequiredService<IOptions<RateLimiterOptions>>().Value,
                sp.GetService<TimeProvider>()));

        return services;
    }

    /// <summary>
    /// Registers the <see cref="ConcurrencyRateLimiter"/> as a singleton <see cref="IRateLimiter"/> service.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="configure">The optional delegate used to configure <see cref="ConcurrencyRateLimiterOptions"/>.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddConcurrencyRateLimiter(
        this IServiceCollection services,
        Action<ConcurrencyRateLimiterOptions>? configure = null)
    {
        RegisterOptions(services, configure);
        services.AddSingleton<IRateLimiter>(sp =>
            new ConcurrencyRateLimiter(
                sp.GetRequiredService<IOptions<ConcurrencyRateLimiterOptions>>().Value));

        return services;
    }

    /// <summary>
    /// Registers the <see cref="CompositeRateLimiter"/> as a singleton <see cref="IRateLimiter"/> service.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="limiters">The ordered sequence of child rate limiters to evaluate.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="limiters"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="limiters"/> is empty or contains a <see langword="null"/> element.</exception>
    public static IServiceCollection AddCompositeRateLimiter(
        this IServiceCollection services,
        params IRateLimiter[] limiters)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IRateLimiter>(new CompositeRateLimiter(limiters));

        return services;
    }

    /// <summary>
    /// Registers <see cref="InMemoryDefensiveLockoutStore"/> as a singleton <see cref="IDefensiveLockoutStore"/> service,
    /// unified with <see cref="IOptions{TOptions}"/> so middleware and store always share identical configuration.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="configure">The optional delegate used to configure <see cref="DefensiveLockoutOptions"/>.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddInMemoryDefensiveLockout(
        this IServiceCollection services,
        Action<DefensiveLockoutOptions>? configure = null)
    {
        RegisterOptions(services, configure);
        services.AddSingleton<IDefensiveLockoutStore>(sp =>
            new InMemoryDefensiveLockoutStore(
                sp.GetRequiredService<IOptions<DefensiveLockoutOptions>>().Value,
                sp.GetService<TimeProvider>()));

        return services;
    }

    private static void RegisterOptions<TOptions>(
        IServiceCollection services,
        Action<TOptions>? configure)
        where TOptions : class, new()
    {
        services.AddOptions<TOptions>();
        if (configure is not null)
        {
            var probe = new TOptions();
            configure(probe);
            services.Configure(configure);
        }

        services.Replace(ServiceDescriptor.Singleton(sp => sp.GetRequiredService<IOptions<TOptions>>().Value));
    }
}
