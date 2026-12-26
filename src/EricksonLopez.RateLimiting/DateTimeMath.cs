// Copyright © Erickson Lopez. MIT License.
using System;

namespace EricksonLopez.RateLimiting;

internal static class DateTimeMath
{
    private const double _maxTicksAsSeconds = 315_537_897_600.0;

    public static long MultiplyTicksSaturating(long index, long intervalTicks) =>
        (long)Int128.Clamp((Int128)index * intervalTicks, 0, DateTimeOffset.MaxValue.UtcTicks);

    public static DateTimeOffset AddTicksSaturating(DateTimeOffset baseUtc, long deltaTicks) =>
        new((long)Int128.Clamp((Int128)baseUtc.UtcTicks + deltaTicks, DateTimeOffset.MinValue.UtcTicks, DateTimeOffset.MaxValue.UtcTicks), TimeSpan.Zero);

    public static DateTimeOffset AddSecondsSaturating(DateTimeOffset baseUtc, double seconds)
    {
        if (double.IsNaN(seconds) || seconds <= 0.0)
        {
            return baseUtc;
        }

        if (seconds >= _maxTicksAsSeconds)
        {
            return DateTimeOffset.MaxValue;
        }

        return AddTicksSaturating(baseUtc, (long)(seconds * TimeSpan.TicksPerSecond));
    }
}
