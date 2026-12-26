// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.RateLimiting.Showcase.Support;

public sealed class ShowcaseRollbackableLimiter : IAsyncRollbackableRateLimiter
{
    private readonly int _limit;
    private readonly ConcurrentDictionary<string, int> _counts = new(StringComparer.Ordinal);
    private long _epoch = 1L;

    public ShowcaseRollbackableLimiter(int limit = 5)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        _limit = limit;
    }

    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease is an intentional zero-allocation readonly record struct contract.")]
    public async Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default)
    {
        var result = await AcquireWithRollbackAsync(key, permits, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Result<RateLimitLease>.Success(result.Value.Lease)
            : Result<RateLimitLease>.Failure(result.Error);
    }

    [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "RateLimitLease and RateLimitRollbackToken are intentional stack-allocated value types.")]
    public ValueTask<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>> AcquireWithRollbackAsync(
        string key,
        int permits = 1,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(permits, 1);

        var next = _counts.AddOrUpdate(key, permits, (_, current) => current + permits);
        if (next <= _limit)
        {
            var epoch = Interlocked.Read(ref _epoch);
            var lease = RateLimitLease.Successful(_limit - next, DateTimeOffset.UtcNow.AddMinutes(1), _limit);
            var token = new RateLimitRollbackToken(key, permits, epoch, Guid.NewGuid().ToString("N"));
            return ValueTask.FromResult(Result<(RateLimitLease, RateLimitRollbackToken)>.Success((lease, token)));
        }

        _counts.AddOrUpdate(key, 0, (_, current) => Math.Max(0, current - permits));
        var rejected = RateLimitLease.Rejected(TimeSpan.FromSeconds(1), DateTimeOffset.UtcNow.AddMinutes(1), _limit, Math.Max(0, _limit - (next - permits)));
        return ValueTask.FromResult(Result<(RateLimitLease, RateLimitRollbackToken)>.Success((rejected, default)));
    }

    public ValueTask RollbackAsync(RateLimitRollbackToken token, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.IsNullOrEmpty(token.Key) && token.Permits > 0 && token.EpochIndex == Interlocked.Read(ref _epoch))
        {
            _counts.AddOrUpdate(token.Key, 0, (_, current) => Math.Max(0, current - token.Permits));
        }

        return ValueTask.CompletedTask;
    }
}
