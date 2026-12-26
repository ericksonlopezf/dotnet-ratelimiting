// Copyright © Erickson Lopez. MIT License.
using System;
using System.Threading;

namespace EricksonLopez.RateLimiting;

internal sealed class OneShotDisposer
{
    private readonly ConcurrencyPartition _partition;
    private readonly int _permits;
    private readonly Action? _onBecameIdle;
    private int _disposed;

    public OneShotDisposer(ConcurrencyPartition partition, int permits, Action? onBecameIdle = null)
    {
        _partition = partition;
        _permits = permits;
        _onBecameIdle = onBecameIdle;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            if (_partition.ReleaseAndCheckIdle(_permits))
            {
                _onBecameIdle?.Invoke();
            }
        }
    }
}
