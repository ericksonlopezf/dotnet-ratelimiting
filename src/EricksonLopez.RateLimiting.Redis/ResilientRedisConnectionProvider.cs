// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace EricksonLopez.RateLimiting.Redis;

/// <summary>
/// Manages either an externally supplied <see cref="IConnectionMultiplexer"/> or an isolated, asynchronously initialized
/// lazy connection multiplexer so DI service activation never blocks synchronously or collides across Redis subsystems.
/// </summary>
internal sealed class ResilientRedisConnectionProvider : IAsyncDisposable
{
    private readonly Func<string, Task<IConnectionMultiplexer>>? _connectAsync;
    private readonly string? _configuration;
    private readonly SemaphoreSlim? _connectGate;
    private readonly CancellationTokenSource? _disposeCts;
    private readonly bool _ownsConnection;

    private IConnectionMultiplexer? _connection;
    private int _disposed;

    public ResilientRedisConnectionProvider(IConnectionMultiplexer connection, bool ownsConnection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
        _ownsConnection = ownsConnection;
    }

    public ResilientRedisConnectionProvider(
        string configuration,
        Func<string, Task<IConnectionMultiplexer>>? connectAsync = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration);
        _configuration = configuration;
        _connectAsync = connectAsync ?? DefaultConnectAsync;
        _connectGate = new SemaphoreSlim(1, 1);
        _disposeCts = new CancellationTokenSource();
        _ownsConnection = true;
    }

    private static async Task<IConnectionMultiplexer> DefaultConnectAsync(string configuration) =>
        await ConnectionMultiplexer.ConnectAsync(configuration).ConfigureAwait(false);

    public ValueTask<IDatabase> GetDatabaseAsync(int database, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        var active = Volatile.Read(ref _connection);
        if (active is not null)
        {
            return new ValueTask<IDatabase>(active.GetDatabase(database));
        }

        return ConnectAndGetDatabaseAsync(database, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_disposeCts is not null)
        {
            await _disposeCts.CancelAsync().ConfigureAwait(false);
        }

        if (_ownsConnection)
        {
            var connection = Interlocked.Exchange(ref _connection, null);
            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async ValueTask<IDatabase> ConnectAndGetDatabaseAsync(int database, CancellationToken cancellationToken)
    {
        var gate = _connectGate!;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts!.Token);
        try
        {
            await gate.WaitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(ResilientRedisConnectionProvider));
        }

        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            var existing = Volatile.Read(ref _connection);
            if (existing is not null)
            {
                return existing.GetDatabase(database);
            }

            var connected = await _connectAsync!(_configuration!).ConfigureAwait(false);
            if (Volatile.Read(ref _disposed) != 0)
            {
                await connected.DisposeAsync().ConfigureAwait(false);
                throw new ObjectDisposedException(nameof(ResilientRedisConnectionProvider));
            }

            Volatile.Write(ref _connection, connected);
            return connected.GetDatabase(database);
        }
        finally
        {
            gate.Release();
        }
    }
}
