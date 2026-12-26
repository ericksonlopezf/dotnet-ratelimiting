// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using EricksonLopez.Result;

namespace EricksonLopez.RateLimiting.Showcase.Support;

public sealed class ShowcaseDefensiveLockoutStore : IDefensiveLockoutStore
{
    private readonly ConcurrentDictionary<string, long> _failures = new(StringComparer.Ordinal);
    private readonly int _threshold;
    private readonly TimeSpan _lockoutDuration;

    public ShowcaseDefensiveLockoutStore(int threshold = 3, TimeSpan? lockoutDuration = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threshold, 1);
        _threshold = threshold;
        _lockoutDuration = lockoutDuration ?? TimeSpan.FromMinutes(5);
    }

    public Task<Result<LockoutStatus>> CheckLockoutAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var count = _failures.TryGetValue(key, out var existing) ? existing : 0L;
        var status = count >= _threshold
            ? LockoutStatus.Locked(_lockoutDuration, count)
            : LockoutStatus.Allowed(count);
        return Task.FromResult(Result<LockoutStatus>.Success(status));
    }

    public Task<Result<LockoutStatus>> RecordFailureAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var count = _failures.AddOrUpdate(key, 1L, (_, current) => current + 1L);
        var status = count >= _threshold
            ? LockoutStatus.Locked(_lockoutDuration, count)
            : LockoutStatus.Allowed(count);
        return Task.FromResult(Result<LockoutStatus>.Success(status));
    }

    public Task<global::EricksonLopez.Result.Result> ResetAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        _failures.TryRemove(key, out _);
        return Task.FromResult(global::EricksonLopez.Result.Result.Success());
    }
}
