// Copyright © Erickson Lopez. MIT License.
using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace EricksonLopez.RateLimiting.Redis;

/// <summary>
/// Provides extension methods for registering Redis-backed distributed rate limiters and defensive lockout stores in an <see cref="IServiceCollection"/>.
/// </summary>
public static class RateLimitingRedisServiceCollectionExtensions
{
    /// <summary>
    /// Adds the Redis-backed sliding window rate limiter as a singleton <see cref="IRateLimiter"/> service using an isolated, asynchronously initialized connection provider.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="configure">The delegate used to configure <see cref="RedisRateLimiterOptions"/>.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddRedisRateLimiting(
        this IServiceCollection services,
        Action<RedisRateLimiterOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var probe = new RedisRateLimiterOptions();
        configure(probe);

        var usePreRegisteredMultiplexer = HasExplicitUserMultiplexer(services);
        services.Configure(configure);

        services.AddSingleton<IRateLimiter>(sp =>
        {
            var optionsAccessor = sp.GetRequiredService<IOptions<RedisRateLimiterOptions>>();
            var logger = sp.GetRequiredService<ILogger<RedisSlidingWindowRateLimiter>>();
            var timeProvider = sp.GetService<TimeProvider>();

            if (usePreRegisteredMultiplexer)
            {
                var external = sp.GetRequiredService<IConnectionMultiplexer>();
                return new RedisSlidingWindowRateLimiter(external, optionsAccessor, logger, timeProvider);
            }

            var resolved = optionsAccessor.Value;
            var provider = new ResilientRedisConnectionProvider(resolved.Configuration);
            return new RedisSlidingWindowRateLimiter(provider, resolved, logger, timeProvider);
        });

        return services;
    }

    /// <summary>
    /// Adds the Redis-backed sliding window rate limiter as a singleton <see cref="IRateLimiter"/> using an existing <see cref="IConnectionMultiplexer"/>.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="connectionMultiplexer">The existing Redis connection multiplexer instance.</param>
    /// <param name="configure">The optional delegate used to configure <see cref="RedisRateLimiterOptions"/>.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="connectionMultiplexer"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddRedisRateLimiting(
        this IServiceCollection services,
        IConnectionMultiplexer connectionMultiplexer,
        Action<RedisRateLimiterOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connectionMultiplexer);

        if (configure is not null)
        {
            var probe = new RedisRateLimiterOptions();
            configure(probe);
            services.Configure(configure);
        }
        else
        {
            services.AddOptions<RedisRateLimiterOptions>();
        }

        services.TryAddSingleton(connectionMultiplexer);
        services.AddSingleton<IRateLimiter>(sp =>
            new RedisSlidingWindowRateLimiter(
                connectionMultiplexer,
                sp.GetRequiredService<IOptions<RedisRateLimiterOptions>>(),
                sp.GetRequiredService<ILogger<RedisSlidingWindowRateLimiter>>(),
                sp.GetService<TimeProvider>()));

        return services;
    }

    /// <summary>
    /// Adds the Redis-backed token bucket rate limiter as a singleton <see cref="IRateLimiter"/> service using an isolated, asynchronously initialized connection provider.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="configure">The delegate used to configure <see cref="RedisTokenBucketRateLimiterOptions"/>.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddRedisTokenBucketRateLimiting(
        this IServiceCollection services,
        Action<RedisTokenBucketRateLimiterOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var probe = new RedisTokenBucketRateLimiterOptions();
        configure(probe);

        var usePreRegisteredMultiplexer = HasExplicitUserMultiplexer(services);
        services.Configure(configure);

        services.AddSingleton<IRateLimiter>(sp =>
        {
            var optionsAccessor = sp.GetRequiredService<IOptions<RedisTokenBucketRateLimiterOptions>>();
            var logger = sp.GetRequiredService<ILogger<RedisTokenBucketRateLimiter>>();
            var timeProvider = sp.GetService<TimeProvider>();

            if (usePreRegisteredMultiplexer)
            {
                var external = sp.GetRequiredService<IConnectionMultiplexer>();
                return new RedisTokenBucketRateLimiter(external, optionsAccessor, logger, timeProvider);
            }

            var resolved = optionsAccessor.Value;
            var provider = new ResilientRedisConnectionProvider(resolved.Configuration);
            return new RedisTokenBucketRateLimiter(provider, resolved, logger, timeProvider);
        });

        return services;
    }

    /// <summary>
    /// Adds the Redis-backed token bucket rate limiter as a singleton <see cref="IRateLimiter"/> using an existing <see cref="IConnectionMultiplexer"/>.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="connectionMultiplexer">The existing Redis connection multiplexer instance.</param>
    /// <param name="configure">The optional delegate used to configure <see cref="RedisTokenBucketRateLimiterOptions"/>.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="connectionMultiplexer"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddRedisTokenBucketRateLimiting(
        this IServiceCollection services,
        IConnectionMultiplexer connectionMultiplexer,
        Action<RedisTokenBucketRateLimiterOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connectionMultiplexer);

        if (configure is not null)
        {
            var probe = new RedisTokenBucketRateLimiterOptions();
            configure(probe);
            services.Configure(configure);
        }
        else
        {
            services.AddOptions<RedisTokenBucketRateLimiterOptions>();
        }

        services.TryAddSingleton(connectionMultiplexer);
        services.AddSingleton<IRateLimiter>(sp =>
            new RedisTokenBucketRateLimiter(
                connectionMultiplexer,
                sp.GetRequiredService<IOptions<RedisTokenBucketRateLimiterOptions>>(),
                sp.GetRequiredService<ILogger<RedisTokenBucketRateLimiter>>(),
                sp.GetService<TimeProvider>()));

        return services;
    }

    /// <summary>
    /// Adds the Redis-backed distributed defensive lockout store as a singleton <see cref="IDefensiveLockoutStore"/> service using an isolated, asynchronously initialized connection provider.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="configureRedis">The delegate used to configure <see cref="RedisDefensiveLockoutOptions"/>.</param>
    /// <param name="configureLockout">The optional delegate used to configure <see cref="DefensiveLockoutOptions"/>.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configureRedis"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddRedisDefensiveLockout(
        this IServiceCollection services,
        Action<RedisDefensiveLockoutOptions> configureRedis,
        Action<DefensiveLockoutOptions>? configureLockout = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureRedis);

        var redisProbe = new RedisDefensiveLockoutOptions();
        configureRedis(redisProbe);

        var usePreRegisteredMultiplexer = HasExplicitUserMultiplexer(services);
        services.Configure(configureRedis);

        if (configureLockout is not null)
        {
            var lockoutProbe = new DefensiveLockoutOptions();
            configureLockout(lockoutProbe);
            services.Configure(configureLockout);
        }
        else
        {
            services.AddOptions<DefensiveLockoutOptions>();
        }

        services.TryAddSingleton(sp => sp.GetRequiredService<IOptions<DefensiveLockoutOptions>>().Value);

        services.AddSingleton<IDefensiveLockoutStore>(sp =>
        {
            var lockoutAccessor = sp.GetRequiredService<IOptions<DefensiveLockoutOptions>>();
            var redisAccessor = sp.GetRequiredService<IOptions<RedisDefensiveLockoutOptions>>();
            var logger = sp.GetRequiredService<ILogger<RedisDefensiveLockoutStore>>();
            var timeProvider = sp.GetService<TimeProvider>();

            if (usePreRegisteredMultiplexer)
            {
                var external = sp.GetRequiredService<IConnectionMultiplexer>();
                return new RedisDefensiveLockoutStore(external, lockoutAccessor, redisAccessor, logger, timeProvider);
            }

            var resolvedRedis = redisAccessor.Value;
            var provider = new ResilientRedisConnectionProvider(resolvedRedis.Configuration);
            return new RedisDefensiveLockoutStore(provider, lockoutAccessor.Value, resolvedRedis, logger, timeProvider);
        });

        return services;
    }

    /// <summary>
    /// Adds the Redis-backed distributed defensive lockout store as a singleton <see cref="IDefensiveLockoutStore"/> using an existing <see cref="IConnectionMultiplexer"/>.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="connectionMultiplexer">The existing Redis connection multiplexer instance.</param>
    /// <param name="configureLockout">The optional delegate used to configure <see cref="DefensiveLockoutOptions"/>.</param>
    /// <param name="configureRedis">The optional delegate used to configure <see cref="RedisDefensiveLockoutOptions"/>.</param>
    /// <returns>The same service collection instance so that multiple calls can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="connectionMultiplexer"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddRedisDefensiveLockout(
        this IServiceCollection services,
        IConnectionMultiplexer connectionMultiplexer,
        Action<DefensiveLockoutOptions>? configureLockout = null,
        Action<RedisDefensiveLockoutOptions>? configureRedis = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connectionMultiplexer);

        if (configureLockout is not null)
        {
            var lockoutProbe = new DefensiveLockoutOptions();
            configureLockout(lockoutProbe);
            services.Configure(configureLockout);
        }
        else
        {
            services.AddOptions<DefensiveLockoutOptions>();
        }

        if (configureRedis is not null)
        {
            var redisProbe = new RedisDefensiveLockoutOptions();
            configureRedis(redisProbe);
            services.Configure(configureRedis);
        }
        else
        {
            services.AddOptions<RedisDefensiveLockoutOptions>();
        }

        services.TryAddSingleton(sp => sp.GetRequiredService<IOptions<DefensiveLockoutOptions>>().Value);
        services.TryAddSingleton(connectionMultiplexer);
        services.AddSingleton<IDefensiveLockoutStore>(sp =>
            new RedisDefensiveLockoutStore(
                connectionMultiplexer,
                sp.GetRequiredService<IOptions<DefensiveLockoutOptions>>(),
                sp.GetRequiredService<IOptions<RedisDefensiveLockoutOptions>>(),
                sp.GetRequiredService<ILogger<RedisDefensiveLockoutStore>>(),
                sp.GetService<TimeProvider>()));

        return services;
    }

    private static bool HasExplicitUserMultiplexer(IServiceCollection services)
    {
        for (var i = 0; i < services.Count; i++)
        {
            if (services[i].ServiceType == typeof(IConnectionMultiplexer))
            {
                return true;
            }
        }

        return false;
    }
}
