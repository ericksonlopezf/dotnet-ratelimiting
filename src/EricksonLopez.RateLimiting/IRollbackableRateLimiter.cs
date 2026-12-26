// Copyright © Erickson Lopez. MIT License.
namespace EricksonLopez.RateLimiting;

internal interface IRollbackableRateLimiter
{
    void RollbackPermits(string key, int permits);
}
