// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading.RateLimiting;
using BenchmarkDotNet.Attributes;

namespace EricksonLopez.RateLimiting.Benchmarks;

[MemoryDiagnoser]
public class RateLimiterHotPathBenchmarks : IDisposable
{
    private TokenBucketRateLimiter _ericksonLopezTokenBucket = null!;
    private SlidingWindowRateLimiter _ericksonLopezSlidingWindow = null!;
    private FixedWindowRateLimiter _ericksonLopezFixedWindow = null!;
    private ConcurrencyRateLimiter _ericksonLopezConcurrency = null!;
    private CompositeRateLimiter _ericksonLopezComposite = null!;
    private TokenBucketRateLimiter _ericksonLopezTokenBucketExhausted = null!;
    private FixedWindowRateLimiter _ericksonLopezFixedWindowExhausted = null!;

    private System.Threading.RateLimiting.TokenBucketRateLimiter _bclTokenBucket = null!;
    private System.Threading.RateLimiting.SlidingWindowRateLimiter _bclSlidingWindow = null!;
    private System.Threading.RateLimiting.FixedWindowRateLimiter _bclFixedWindow = null!;
    private System.Threading.RateLimiting.ConcurrencyLimiter _bclConcurrency = null!;
    private bool _disposed;

    [GlobalSetup]
    public void Setup()
    {
        var options = new RateLimiterOptions
        {
            PermitLimit = 100_000_000,
            Window = TimeSpan.FromHours(1),
            SegmentsPerWindow = 6
        };

        _ericksonLopezTokenBucket = new TokenBucketRateLimiter(options);
        _ericksonLopezSlidingWindow = new SlidingWindowRateLimiter(options);
        _ericksonLopezFixedWindow = new FixedWindowRateLimiter(options);
        _ericksonLopezConcurrency = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions
        {
            PermitLimit = 100_000_000
        });
        _ericksonLopezComposite = new CompositeRateLimiter(new IRateLimiter[]
        {
            new FixedWindowRateLimiter(options),
            new TokenBucketRateLimiter(options)
        });

        var exhaustedOptions = new RateLimiterOptions
        {
            PermitLimit = 1,
            Window = TimeSpan.FromHours(24),
            SegmentsPerWindow = 6
        };
        _ericksonLopezTokenBucketExhausted = new TokenBucketRateLimiter(exhaustedOptions);
        _ericksonLopezFixedWindowExhausted = new FixedWindowRateLimiter(exhaustedOptions);

        _bclTokenBucket = new System.Threading.RateLimiting.TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = 100_000_000,
            ReplenishmentPeriod = TimeSpan.FromHours(1),
            TokensPerPeriod = 100_000_000,
            AutoReplenishment = false
        });
        _bclSlidingWindow = new System.Threading.RateLimiting.SlidingWindowRateLimiter(new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 100_000_000,
            Window = TimeSpan.FromHours(1),
            SegmentsPerWindow = 6,
            AutoReplenishment = false
        });
        _bclFixedWindow = new System.Threading.RateLimiting.FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = 100_000_000,
            Window = TimeSpan.FromHours(1),
            AutoReplenishment = false
        });
        _bclConcurrency = new System.Threading.RateLimiting.ConcurrencyLimiter(new System.Threading.RateLimiting.ConcurrencyLimiterOptions
        {
            PermitLimit = 100_000_000,
            QueueLimit = 0
        });

        // Warmup partitions
        _ = _ericksonLopezTokenBucket.AcquireAsync("benchmark-key", 1);
        _ = _ericksonLopezSlidingWindow.AcquireAsync("benchmark-key", 1);
        _ = _ericksonLopezFixedWindow.AcquireAsync("benchmark-key", 1);
        using (var concLease = _ericksonLopezConcurrency.AcquireAsync("benchmark-key", 1).Result.Value)
        {
        }
        _ = _ericksonLopezComposite.AcquireAsync("benchmark-key", 1);

        // Exhaust rejection benchmarks
        _ = _ericksonLopezTokenBucketExhausted.AcquireAsync("exhausted-key", 1);
        _ = _ericksonLopezFixedWindowExhausted.AcquireAsync("exhausted-key", 1);

        using (_bclTokenBucket.AttemptAcquire(1)) { }
        using (_bclSlidingWindow.AttemptAcquire(1)) { }
        using (_bclFixedWindow.AttemptAcquire(1)) { }
        using (_bclConcurrency.AttemptAcquire(1)) { }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _bclTokenBucket?.Dispose();
        _bclSlidingWindow?.Dispose();
        _bclFixedWindow?.Dispose();
        _bclConcurrency?.Dispose();
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    [Benchmark(Baseline = true)]
    public bool BCL_TokenBucket_AttemptAcquire()
    {
        using var lease = _bclTokenBucket.AttemptAcquire(1);
        return lease.IsAcquired;
    }

    [Benchmark]
    public bool BCL_SlidingWindow_AttemptAcquire()
    {
        using var lease = _bclSlidingWindow.AttemptAcquire(1);
        return lease.IsAcquired;
    }

    [Benchmark]
    public bool BCL_FixedWindow_AttemptAcquire()
    {
        using var lease = _bclFixedWindow.AttemptAcquire(1);
        return lease.IsAcquired;
    }

    [Benchmark]
    public bool BCL_Concurrency_AttemptAcquire()
    {
        using var lease = _bclConcurrency.AttemptAcquire(1);
        return lease.IsAcquired;
    }

    [Benchmark]
    public bool EricksonLopez_TokenBucket_AcquireAsync()
    {
        var task = _ericksonLopezTokenBucket.AcquireAsync("benchmark-key", 1);
        var result = task.Result;
        return result.Value.IsAcquired;
    }

    [Benchmark]
    public bool EricksonLopez_SlidingWindow_AcquireAsync()
    {
        var task = _ericksonLopezSlidingWindow.AcquireAsync("benchmark-key", 1);
        var result = task.Result;
        return result.Value.IsAcquired;
    }

    [Benchmark]
    public bool EricksonLopez_FixedWindow_AcquireAsync()
    {
        var task = _ericksonLopezFixedWindow.AcquireAsync("benchmark-key", 1);
        var result = task.Result;
        return result.Value.IsAcquired;
    }

    [Benchmark]
    public bool EricksonLopez_Concurrency_AcquireAndDispose()
    {
        var task = _ericksonLopezConcurrency.AcquireAsync("benchmark-key", 1);
        using var lease = task.Result.Value;
        return lease.IsAcquired;
    }

    [Benchmark]
    public bool EricksonLopez_Composite_AcquireAsync()
    {
        var task = _ericksonLopezComposite.AcquireAsync("benchmark-key", 1);
        var result = task.Result;
        return result.Value.IsAcquired;
    }

    [Benchmark]
    public bool EricksonLopez_TokenBucket_Rejected_AcquireAsync()
    {
        var task = _ericksonLopezTokenBucketExhausted.AcquireAsync("exhausted-key", 1);
        var result = task.Result;
        return result.Value.IsAcquired;
    }

    [Benchmark]
    public bool EricksonLopez_FixedWindow_Rejected_AcquireAsync()
    {
        var task = _ericksonLopezFixedWindowExhausted.AcquireAsync("exhausted-key", 1);
        var result = task.Result;
        return result.Value.IsAcquired;
    }

    [Benchmark]
    public bool EricksonLopez_TokenBucket_TryAcquire()
    {
        return _ericksonLopezTokenBucket.TryAcquire("benchmark-key", 1, out _);
    }

    [Benchmark]
    public bool EricksonLopez_SlidingWindow_TryAcquire()
    {
        return _ericksonLopezSlidingWindow.TryAcquire("benchmark-key", 1, out _);
    }

    [Benchmark]
    public bool EricksonLopez_FixedWindow_TryAcquire()
    {
        return _ericksonLopezFixedWindow.TryAcquire("benchmark-key", 1, out _);
    }

    [Benchmark]
    public bool EricksonLopez_RateLimitLease_Struct_ZeroAllocation()
    {
        var lease = RateLimitLease.Successful(100);
        return lease.IsAcquired;
    }
}
