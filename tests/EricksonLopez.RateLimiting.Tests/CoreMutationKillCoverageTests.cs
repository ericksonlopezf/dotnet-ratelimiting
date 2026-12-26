// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using EricksonLopez.Result;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

public sealed class CoreMutationKillCoverageTests
{
    private sealed class SyncOnlyRollbackLimiter(int remainingPermits = 5, bool reject = false)
        : IRateLimiter, IRollbackableRateLimiter
    {
        public int RollbackCount { get; private set; }
        public int LastRolledBackPermits { get; private set; }

        [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "Test stub.")]
        public Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<RateLimitLease>.Success(
                reject
                    ? RateLimitLease.Rejected(TimeSpan.FromSeconds(1), null, 10, remainingPermits)
                    : RateLimitLease.Successful(remainingPermits, null, null, 10)));

        public void RollbackPermits(string key, int permits)
        {
            RollbackCount++;
            LastRolledBackPermits = permits;
        }
    }

    private sealed class ThrowingRollbackLimiter(bool throwOnRollback = true, bool failAcquire = false)
        : IAsyncRollbackableRateLimiter
    {
        public bool RollbackCalled { get; private set; }

        [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "Test stub.")]
        public Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default) =>
            Task.FromResult(failAcquire
                ? Result<RateLimitLease>.Failure(Error.Failure("Child.Failed", "Simulated failure"))
                : Result<RateLimitLease>.Success(RateLimitLease.Successful(10)));

        [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "Test stub.")]
        public ValueTask<Result<(RateLimitLease Lease, RateLimitRollbackToken RollbackToken)>> AcquireWithRollbackAsync(
            string key,
            int permits = 1,
            CancellationToken cancellationToken = default)
        {
            if (failAcquire)
            {
                return new(Result<(RateLimitLease, RateLimitRollbackToken)>.Failure(
                    Error.Failure("Child.Failed", "Simulated failure")));
            }

            return new(Result<(RateLimitLease, RateLimitRollbackToken)>.Success(
                (RateLimitLease.Successful(10), new RateLimitRollbackToken(key, permits, 1, "op-1"))));
        }

        public ValueTask RollbackAsync(RateLimitRollbackToken token, CancellationToken cancellationToken = default)
        {
            RollbackCalled = true;
            if (throwOnRollback)
            {
                throw new InvalidOperationException("Simulated rollback failure");
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingDisposeLimiter : IRateLimiter
    {
        [SuppressMessage("Performance", "RESULT001:Result<T> envelope exceeds 32-byte value-copy budget", Justification = "Test stub.")]
        public Task<Result<RateLimitLease>> AcquireAsync(string key, int permits = 1, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<RateLimitLease>.Success(
                RateLimitLease.Successful(5, null, () => throw new InvalidOperationException("Dispose failed"))));
    }

    [Fact]
    public async Task DefensiveLockoutEntry_LargeMaxFailedAttempts_UsesSegmentedWindowAndResetsAfterExpiry()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var options = new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 5000, // Triggers 64-segment fallback (> 4096)
            FailureWindow = TimeSpan.FromSeconds(64),
            LockoutDuration = TimeSpan.FromMinutes(1),
            MaxTrackedKeys = 10
        };
        var store = new InMemoryDefensiveLockoutStore(options, time);

        // First check on missing key
        var initial = await store.CheckLockoutAsync("ip:198.51.100.1");
        initial.Value.IsLockedOut.Should().BeFalse();

        // Record failures in segment 0
        for (var i = 0; i < 3; i++)
        {
            var r = await store.RecordFailureAsync("ip:198.51.100.1");
            r.Value.FailureCount.Should().Be(i + 1);
        }

        // Advance half window: partial segment prune retains active failures
        time.Advance(TimeSpan.FromSeconds(10));
        var midCheck = await store.CheckLockoutAsync("ip:198.51.100.1");
        midCheck.Value.FailureCount.Should().Be(3);

        // Advance >= full window: clears all 64 segments and retires empty entry
        time.Advance(TimeSpan.FromSeconds(65));
        var expiredCheck = await store.CheckLockoutAsync("ip:198.51.100.1");
        expiredCheck.Value.IsLockedOut.Should().BeFalse();
        expiredCheck.Value.FailureCount.Should().Be(0);

        // Direct small-threshold lockout -> expire -> record fresh failure clears old lockout state
        var smallStore = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 1,
            FailureWindow = TimeSpan.FromSeconds(30),
            LockoutDuration = TimeSpan.FromSeconds(10),
            MaxTrackedKeys = 2
        }, time);

        var locked = await smallStore.RecordFailureAsync("ip:198.51.100.2");
        locked.Value.IsLockedOut.Should().BeTrue();
        time.Advance(TimeSpan.FromSeconds(11));

        // Recording a failure after lockout expiry clears prior lockout and starts fresh
        var postExpiry = await smallStore.RecordFailureAsync("ip:198.51.100.2");
        postExpiry.Value.IsLockedOut.Should().BeTrue();
    }

    [Fact]
    public async Task InMemoryDefensiveLockoutStore_OptionsValidationAndMemoryCapPass1To3_EnforcesHardBounds()
    {
        var badWin = new DefensiveLockoutOptions { FailureWindow = TimeSpan.FromSeconds(1) };
        Assert.Throws<ArgumentOutOfRangeException>(() => badWin.FailureWindow = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => badWin.LockoutDuration = TimeSpan.Zero);
        Assert.Throws<ArgumentNullException>(() => badWin.ExcludedPathPrefixes = null!);
        Assert.Throws<ArgumentNullException>(() => badWin.MonitoredPathSegments = null!);
        Assert.Throws<ArgumentException>(() => badWin.DeviceTokenHeaderName = "   ");

        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var store = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 2,
            FailureWindow = TimeSpan.FromSeconds(30),
            LockoutDuration = TimeSpan.FromSeconds(20),
            MaxTrackedKeys = 3
        }, time);

        // Fill pool with 3 unlocked keys, advance past failure window -> Pass 1 reclaims all expired entries
        await store.RecordFailureAsync("ip:1");
        await store.RecordFailureAsync("ip:2");
        await store.RecordFailureAsync("ip:3");
        time.Advance(TimeSpan.FromSeconds(35));
        (await store.RecordFailureAsync("ip:4")).IsSuccess.Should().BeTrue();

        // Fill pool with 3 active locked entries staggered in expiry -> Pass 3 evicts soonest-expiring locked entry
        await store.RecordFailureAsync("ip:lock-a");
        await store.RecordFailureAsync("ip:lock-a");
        time.Advance(TimeSpan.FromSeconds(2));
        await store.RecordFailureAsync("ip:lock-b");
        await store.RecordFailureAsync("ip:lock-b");
        time.Advance(TimeSpan.FromSeconds(2));
        await store.RecordFailureAsync("ip:lock-c");
        await store.RecordFailureAsync("ip:lock-c");

        // Adding a 4th key forces Pass 3 hard OOM cap eviction of soonest-expiring lock (ip:lock-a)
        await store.RecordFailureAsync("ip:lock-d");
        (await store.CheckLockoutAsync("ip:lock-a")).Value.IsLockedOut.Should().BeFalse();
        (await store.CheckLockoutAsync("ip:lock-c")).Value.IsLockedOut.Should().BeTrue();
    }

    [Fact]
    public void ClientIpNormalizer_EdgeCases_HandlesZonesBracketsPortsAndInvalidOctets()
    {
        // Unbracketed and bracketed non-link-local IPv6 zone IDs rejected to fallback
        ClientIpNormalizer.Normalize("2001:db8::1%eth0", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("[2001:db8::1%eth0]", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("[fe80::1%]", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("fe80::1%", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize(IPAddress.Parse("2001:db8::1%4"), "fb").Should().Be("fb");

        // Malformed brackets and gRPC empty prefixes
        ClientIpNormalizer.Normalize("ipv4:   ", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("[]", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("[fe80::1", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("[::1]:notaport", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("[2001:db8::010.0.0.1]", "fb").Should().Be("fb");

        // Valid IPv6, IPv4-mapped IPv6 with port, and invalid octets
        ClientIpNormalizer.Normalize("2001:db8::1", "fb").Should().Be("2001:db8::1");
        ClientIpNormalizer.Normalize("::ffff:192.0.2.10:50051", "fb").Should().Be("192.0.2.10");
        ClientIpNormalizer.Normalize("192.168.1.a", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("192.168.1.256", "fb").Should().Be("fb");
    }

    [Fact]
    public async Task CompositeRateLimiter_ChildFailureAndRollbackExceptions_HandlesCompensationAndAggregatesExceptions()
    {
        var first = new ThrowingRollbackLimiter(throwOnRollback: false, failAcquire: false);
        var secondFail = new ThrowingRollbackLimiter(throwOnRollback: false, failAcquire: true);
        var compositeFail = new CompositeRateLimiter(first, secondFail);

        var resFail = await compositeFail.AcquireWithRollbackAsync("k1", 1);
        resFail.IsFailure.Should().BeTrue();
        resFail.Error.Code.Should().Be("Child.Failed");
        first.RollbackCalled.Should().BeTrue();

        // Rollback throws in RollbackAcquiredAsync (when downstream rejects)
        var throwingChild = new ThrowingRollbackLimiter(throwOnRollback: true, failAcquire: false);
        var disposingThrow = new ThrowingDisposeLimiter();
        var rejecting = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromMinutes(1) });
        await rejecting.AcquireAsync("k2", 1);

        var compositeThrowAcquire = new CompositeRateLimiter(disposingThrow, throwingChild, rejecting);
        var actAcquire = async () => await compositeThrowAcquire.AcquireAsync("k2", 1);
        await actAcquire.Should().ThrowAsync<AggregateException>();

        // Rollback throws in RollbackQuotasOnlyAsync when RollbackAsync is invoked on composite
        var okChild = new ThrowingRollbackLimiter(throwOnRollback: true, failAcquire: false);
        var compositeOuter = new CompositeRateLimiter(okChild);
        var acquiredOuter = await compositeOuter.AcquireWithRollbackAsync("k3", 1);
        acquiredOuter.IsSuccess.Should().BeTrue();

        var actRollback = async () => await compositeOuter.RollbackAsync(acquiredOuter.Value.RollbackToken);
        await actRollback.Should().ThrowAsync<AggregateException>();
    }

    [Fact]
    public async Task InMemoryLimiters_SyncTryAcquireAndInternalRollback_CoversSyncConcurrencyAndRefundGuards()
    {
        var cc = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 1 });
        ((ISynchronousRateLimiter)cc).TryAcquire("k", 1, out var lease1).Should().BeTrue();
        ((ISynchronousRateLimiter)cc).TryAcquire("k", 1, out var lease2).Should().BeFalse();
        lease2.IsAcquired.Should().BeFalse();
        lease1.Dispose();
        ((ISynchronousRateLimiter)cc).TryAcquire("k", 1, out var lease3).Should().BeTrue();
        lease3.Dispose();

        var fw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1) });
        await fw.AcquireAsync("k", 2);
        ((IRollbackableRateLimiter)fw).RollbackPermits("k", 1);
        ((IRollbackableRateLimiter)fw).RollbackPermits("missing", 1);
        (await fw.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeTrue();

        var sw = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 2 });
        await sw.AcquireAsync("k", 2);
        ((IRollbackableRateLimiter)sw).RollbackPermits("k", 1);
        ((IRollbackableRateLimiter)sw).RollbackPermits("missing", 1);
        (await sw.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeTrue();

        var tb = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1) });
        await tb.AcquireAsync("k", 2);
        ((IRollbackableRateLimiter)tb).RollbackPermits("k", 1);
        ((IRollbackableRateLimiter)tb).RollbackPermits("missing", 1);
        (await tb.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeTrue();
    }

    [Fact]
    public void DefensiveLockoutEntry_ExactAndSegmentedBoundariesAndRetiredState_MaintainsStrictInvariants()
    {
        var baseTime = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var windowTicks = TimeSpan.FromSeconds(64).Ticks;
        var lockoutTicks = TimeSpan.FromSeconds(30).Ticks;

        // Boundary 4096 uses exact timestamp ring buffer
        var exactEntry = new DefensiveLockoutEntry(4096);
        for (var i = 0; i < 4096; i++)
        {
            exactEntry.EvaluateRecordFailure(baseTime.AddMilliseconds(i), windowTicks, lockoutTicks, out var st, out var retired);
            retired.Should().BeFalse();
            st.IsLockedOut.Should().Be(i == 4095);
        }

        // At exact lockout expiry tick: EvaluateCheck allows and retires; TryMarkRetiredIfUnlocked succeeds
        var exactSmall = new DefensiveLockoutEntry(2);
        exactSmall.EvaluateRecordFailure(baseTime, windowTicks, lockoutTicks, out _, out _);
        exactSmall.EvaluateRecordFailure(baseTime.AddSeconds(1), windowTicks, lockoutTicks, out var lockedStatus, out _);
        lockedStatus.IsLockedOut.Should().BeTrue();
        lockedStatus.FailureCount.Should().Be(2);

        // Recording another failure while locked increments FailureCount
        exactSmall.EvaluateRecordFailure(baseTime.AddSeconds(2), windowTicks, lockoutTicks, out var stillLocked, out _);
        stillLocked.IsLockedOut.Should().BeTrue();
        stillLocked.FailureCount.Should().Be(3);

        // One tick before unlock: still locked across EvaluateCheck, TryMarkRetiredIfExpired, TryMarkRetiredIfUnlocked
        var lockedUntil = baseTime.AddSeconds(1).AddTicks(lockoutTicks);
        exactSmall.EvaluateCheck(lockedUntil.AddTicks(-1), windowTicks, out var checkBefore, out var rmBefore);
        checkBefore.IsLockedOut.Should().BeTrue();
        rmBefore.Should().BeFalse();
        exactSmall.TryMarkRetiredIfExpired(lockedUntil.AddTicks(-1), windowTicks, out var activelyLocked, out var untilTicks).Should().BeFalse();
        activelyLocked.Should().BeTrue();
        untilTicks.Should().Be(lockedUntil.UtcTicks);
        exactSmall.TryMarkRetiredIfUnlocked(lockedUntil.AddTicks(-1)).Should().BeFalse();

        // At exact unlock tick (not > now): EvaluateCheck unlocks & retires
        exactSmall.EvaluateCheck(lockedUntil, windowTicks, out var checkAtExact, out var rmAtExact);
        checkAtExact.IsLockedOut.Should().BeFalse();
        checkAtExact.FailureCount.Should().Be(0);
        rmAtExact.Should().BeTrue();

        // ActiveFailures == 0 expiry retires entry cleanly (observable via EvaluateRecordFailure)
        var idleRetire = new DefensiveLockoutEntry(2);
        idleRetire.EvaluateRecordFailure(baseTime, windowTicks, lockoutTicks, out _, out _);
        idleRetire.EvaluateCheck(baseTime.AddTicks(windowTicks), windowTicks, out var idleCheck, out var idleRm);
        idleCheck.FailureCount.Should().Be(0);
        idleRm.Should().BeTrue();
        idleRetire.EvaluateRecordFailure(baseTime.AddTicks(windowTicks), windowTicks, lockoutTicks, out _, out var idleRecRetired);
        idleRecRetired.Should().BeTrue();

        // Already-retired entry behaves deterministically across all methods
        exactSmall.EvaluateCheck(lockedUntil, windowTicks, out var checkRetired, out var rmRetired);
        checkRetired.IsLockedOut.Should().BeFalse();
        rmRetired.Should().BeFalse();
        exactSmall.EvaluateRecordFailure(lockedUntil, windowTicks, lockoutTicks, out var recRetired, out var isRet);
        isRet.Should().BeTrue();
        recRetired.Should().Be(default(LockoutStatus));
        exactSmall.TryMarkRetiredIfExpired(lockedUntil, windowTicks, out var actRet, out var ticksRet).Should().BeTrue();
        actRet.Should().BeFalse();
        ticksRet.Should().Be(0L);
        exactSmall.TryMarkRetiredIfUnlocked(lockedUntil).Should().BeTrue();
        exactSmall.TryForceRetireForMemoryCap().Should().BeFalse();

        // Expired lockout reclaimed by TryMarkRetiredIfExpired (and confirmed retired)
        var expirePrune = new DefensiveLockoutEntry(1);
        expirePrune.EvaluateRecordFailure(baseTime, windowTicks, lockoutTicks, out _, out _);
        expirePrune.TryMarkRetiredIfExpired(baseTime.AddTicks(lockoutTicks), windowTicks, out var expAct, out _).Should().BeTrue();
        expAct.Should().BeFalse();
        expirePrune.EvaluateRecordFailure(baseTime.AddTicks(lockoutTicks), windowTicks, lockoutTicks, out _, out var expRetired);
        expRetired.Should().BeTrue();

        // Expired sliding failures reclaimed by TryMarkRetiredIfExpired (and confirmed retired)
        var expireSlidePrune = new DefensiveLockoutEntry(2);
        expireSlidePrune.EvaluateRecordFailure(baseTime, windowTicks, lockoutTicks, out _, out _);
        expireSlidePrune.TryMarkRetiredIfExpired(baseTime.AddTicks(windowTicks), windowTicks, out _, out _).Should().BeTrue();
        expireSlidePrune.EvaluateRecordFailure(baseTime.AddTicks(windowTicks), windowTicks, lockoutTicks, out _, out var slideRetired);
        slideRetired.Should().BeTrue();

        // Unlocked at exact unlock tick reclaimed by TryMarkRetiredIfUnlocked (and confirmed retired)
        var unlockCap = new DefensiveLockoutEntry(1);
        unlockCap.EvaluateRecordFailure(baseTime, windowTicks, lockoutTicks, out _, out _);
        unlockCap.TryMarkRetiredIfUnlocked(baseTime.AddTicks(lockoutTicks)).Should().BeTrue();
        unlockCap.EvaluateRecordFailure(baseTime.AddTicks(lockoutTicks), windowTicks, lockoutTicks, out _, out var capRetired);
        capRetired.Should().BeTrue();

        // Post-lockout EvaluateRecordFailure clears _lockedUntil so subsequent EvaluateCheck and TryMarkRetiredIfExpired preserve new failure
        var postUnlockCheck = new DefensiveLockoutEntry(2);
        postUnlockCheck.EvaluateRecordFailure(baseTime, windowTicks, lockoutTicks, out _, out _);
        postUnlockCheck.EvaluateRecordFailure(baseTime.AddSeconds(1), windowTicks, lockoutTicks, out _, out _);
        postUnlockCheck.EvaluateRecordFailure(baseTime.AddSeconds(1).AddTicks(lockoutTicks), windowTicks, lockoutTicks, out var postUnlRec, out _);
        postUnlRec.IsLockedOut.Should().BeFalse();
        postUnlRec.FailureCount.Should().Be(1);
        postUnlockCheck.EvaluateCheck(baseTime.AddSeconds(1).AddTicks(lockoutTicks), windowTicks, out var postUnlEval, out var postUnlRm);
        postUnlEval.FailureCount.Should().Be(1);
        postUnlRm.Should().BeFalse();
        postUnlockCheck.TryMarkRetiredIfExpired(baseTime.AddSeconds(1).AddTicks(lockoutTicks), windowTicks, out var postUnlLocked, out _).Should().BeFalse();
        postUnlLocked.Should().BeFalse();

        // PruneAndCountSlidingFailures Array.Clear(segments) when elapsedSegments >= 64 prevents negative stale subtraction
        var segArrayClear = new DefensiveLockoutEntry(4097);
        segArrayClear.EvaluateRecordFailure(baseTime, windowTicks, lockoutTicks, out _, out _);
        segArrayClear.EvaluateRecordFailure(baseTime, windowTicks, lockoutTicks, out _, out _); // slot0 = 2
        segArrayClear.EvaluateRecordFailure(baseTime.AddSeconds(65), windowTicks, lockoutTicks, out var afterClear65, out _); // elapsed=65 >= 64 -> Array.Clear, slot1=1
        afterClear65.FailureCount.Should().Be(1);
        segArrayClear.EvaluateCheck(baseTime.AddSeconds(128), windowTicks, out var afterWrap0, out _); // elapsed=63 clears slot0 (=0, or 2 if Array.Clear deleted)
        afterWrap0.FailureCount.Should().Be(1);

        // MarkRetired directly sets retired state & TryForceRetireForMemoryCap transitions once
        var capEntry = new DefensiveLockoutEntry(2);
        capEntry.TryForceRetireForMemoryCap().Should().BeTrue();
        capEntry.TryForceRetireForMemoryCap().Should().BeFalse();
        var manualRet = new DefensiveLockoutEntry(2);
        manualRet.MarkRetired();
        manualRet.TryForceRetireForMemoryCap().Should().BeFalse();

        // Boundary 4097 segmented fallback: partial advance, backward skew, exact 64-segment clear, and lockout buffer reset
        var seg = new DefensiveLockoutEntry(4097);
        seg.EvaluateCheck(baseTime, windowTicks, out var segEmpty, out var segEmptyRm);
        segEmpty.FailureCount.Should().Be(0);
        segEmptyRm.Should().BeTrue();

        var seg2 = new DefensiveLockoutEntry(4097);
        seg2.EvaluateRecordFailure(baseTime, windowTicks, lockoutTicks, out _, out _);
        seg2.EvaluateRecordFailure(baseTime.AddSeconds(5), windowTicks, lockoutTicks, out var s2Count, out _);
        s2Count.FailureCount.Should().Be(2);

        // Backward clock skew in segmented mode keeps existing counts
        seg2.EvaluateCheck(baseTime.AddSeconds(1), windowTicks, out var skewCheck, out _);
        skewCheck.FailureCount.Should().Be(2);
        seg2.EvaluateRecordFailure(baseTime.AddSeconds(1), windowTicks, lockoutTicks, out var skewAppend, out _);
        skewAppend.FailureCount.Should().Be(3);

        // Partial segment advancement (elapsed 60s clears wrapped slot 0 while keeping slot 5 count = 2)
        seg2.EvaluateCheck(baseTime.AddSeconds(65), windowTicks, out var partialCheck, out _);
        partialCheck.FailureCount.Should().Be(2);

        // Exact 64 segments elapsed (69 - 5 = 64) clears entire buffer
        seg2.EvaluateCheck(baseTime.AddSeconds(69), windowTicks, out var clearedCheck, out var clearedRm);
        clearedCheck.FailureCount.Should().Be(0);
        clearedRm.Should().BeTrue();

        // Segmented lockout triggers ResetWindowBuffer including Array.Clear(_segmentCounts)
        var segLock = new DefensiveLockoutEntry(4097);
        for (var i = 0; i < 4097; i++)
        {
            segLock.EvaluateRecordFailure(baseTime.AddSeconds(10), windowTicks, lockoutTicks, out var st, out _);
            st.IsLockedOut.Should().Be(i == 4096);
        }
        segLock.EvaluateRecordFailure(baseTime.AddSeconds(45), windowTicks, lockoutTicks, out var afterSegReset, out _);
        afterSegReset.IsLockedOut.Should().BeFalse();
        afterSegReset.FailureCount.Should().Be(1);
    }

    [Fact]
    public async Task InMemoryDefensiveLockoutStore_Pass2Pass3ResetAndGuards_EnforcesExactPoolBounds()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var store = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 2,
            FailureWindow = TimeSpan.FromSeconds(30),
            LockoutDuration = TimeSpan.FromSeconds(20),
            MaxTrackedKeys = 20
        }, time);

        // Null/whitespace and cancellation guards
        await Assert.ThrowsAsync<ArgumentException>(() => store.CheckLockoutAsync("   "));
        await Assert.ThrowsAsync<ArgumentException>(() => store.RecordFailureAsync("   "));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ResetAsync("   "));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.CheckLockoutAsync("ip:1", cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.RecordFailureAsync("ip:1", cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.ResetAsync("ip:1", cts.Token));

        // dev: pool isolation + ResetAsync retirement
        await store.RecordFailureAsync("dev:token-1");
        (await store.CheckLockoutAsync("dev:token-1")).Value.FailureCount.Should().Be(1);
        await store.ResetAsync("dev:token-1");
        (await store.CheckLockoutAsync("dev:token-1")).Value.FailureCount.Should().Be(0);

        // Lockout expiry observed on CheckLockoutAsync removes entry cleanly
        await store.RecordFailureAsync("ip:expire-check");
        await store.RecordFailureAsync("ip:expire-check");
        time.Advance(TimeSpan.FromSeconds(25));
        (await store.CheckLockoutAsync("ip:expire-check")).Value.IsLockedOut.Should().BeFalse();
        time.Advance(TimeSpan.FromSeconds(10));

        // Pass 2: 20 active unlocked keys -> adding 21st evicts targetEvictions (20 / 10 = 2) unlocked keys
        for (var i = 0; i < 20; i++)
        {
            await store.RecordFailureAsync($"ip:unlocked-{i}");
        }
        await store.RecordFailureAsync("ip:unlocked-20");

        var remainingUnlocked = 0;
        for (var i = 0; i < 20; i++)
        {
            if ((await store.CheckLockoutAsync($"ip:unlocked-{i}")).Value.FailureCount > 0)
            {
                remainingUnlocked++;
            }
        }
        remainingUnlocked.Should().Be(18);
        await store.ResetAsync("ip:unlocked-20");

        // Clear unlocked keys and trigger Pass 3: 20 actively locked keys staggered -> adding 21st & 22nd evicts only 2 soonest
        time.Advance(TimeSpan.FromSeconds(60));
        for (var i = 0; i < 20; i++)
        {
            await store.RecordFailureAsync($"ip:stagger-{i}");
            await store.RecordFailureAsync($"ip:stagger-{i}");
            time.Advance(TimeSpan.FromMilliseconds(200));
        }
        await store.RecordFailureAsync("ip:stagger-new");
        await store.RecordFailureAsync("ip:stagger-new-2");

        (await store.CheckLockoutAsync("ip:stagger-0")).Value.IsLockedOut.Should().BeFalse();
        (await store.CheckLockoutAsync("ip:stagger-1")).Value.IsLockedOut.Should().BeFalse();
        (await store.CheckLockoutAsync("ip:stagger-2")).Value.IsLockedOut.Should().BeTrue();
        (await store.CheckLockoutAsync("ip:stagger-19")).Value.IsLockedOut.Should().BeTrue();
    }

    [Fact]
    public void OptionsDateTimeMathMetricsAndServiceExtensions_BoundaryAndNullGuards_KillBoundaryMutants()
    {
        // DefensiveLockoutOptions boundaries & messages
        var opts = new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 1,
            MaxDeviceTokenLength = 1,
            MaxTrackedKeys = 1
        };
        opts.MaxFailedAttempts.Should().Be(1);
        opts.MaxDeviceTokenLength.Should().Be(1);
        opts.MaxTrackedKeys.Should().Be(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxFailedAttempts = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxDeviceTokenLength = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxTrackedKeys = 0);
        var fwEx = Assert.Throws<ArgumentOutOfRangeException>(() => opts.FailureWindow = TimeSpan.Zero);
        fwEx.Message.Should().Contain("greater than zero");
        var ldEx = Assert.Throws<ArgumentOutOfRangeException>(() => opts.LockoutDuration = TimeSpan.Zero);
        ldEx.Message.Should().Contain("greater than zero");

        // LockoutStatus clamping at zero and negative boundaries
        LockoutStatus.Allowed(-1).FailureCount.Should().Be(0);
        LockoutStatus.Allowed(0).FailureCount.Should().Be(0);
        LockoutStatus.Allowed(3).FailureCount.Should().Be(3);
        LockoutStatus.Locked(TimeSpan.FromTicks(-1), -2).Should().Be(new LockoutStatus(true, TimeSpan.Zero, 0));
        LockoutStatus.Locked(TimeSpan.Zero, 0).Should().Be(new LockoutStatus(true, TimeSpan.Zero, 0));
        LockoutStatus.Locked(TimeSpan.FromSeconds(5), 4).Should().Be(new LockoutStatus(true, TimeSpan.FromSeconds(5), 4));

        // DateTimeMath.AddSecondsSaturating edge cases
        var anchor = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeMath.AddSecondsSaturating(anchor, 0.0).Should().Be(anchor);
        DateTimeMath.AddSecondsSaturating(anchor, -5.0).Should().Be(anchor);
        DateTimeMath.AddSecondsSaturating(anchor, double.NaN).Should().Be(anchor);
        DateTimeMath.AddSecondsSaturating(anchor, double.PositiveInfinity).Should().Be(DateTimeOffset.MaxValue);
        DateTimeMath.AddSecondsSaturating(anchor, 315_537_897_600.0).Should().Be(DateTimeOffset.MaxValue);
        DateTimeMath.AddSecondsSaturating(anchor, 10.5).Should().Be(anchor.AddSeconds(10.5));

        // DI extension null guards + eager validation probe
        IServiceCollection? nullServices = null;
        Assert.Throws<ArgumentNullException>(() => nullServices!.AddSlidingWindowRateLimiter());
        Assert.Throws<ArgumentNullException>(() => nullServices!.AddTokenBucketRateLimiter());
        Assert.Throws<ArgumentNullException>(() => nullServices!.AddFixedWindowRateLimiter());
        Assert.Throws<ArgumentNullException>(() => nullServices!.AddConcurrencyRateLimiter());
        Assert.Throws<ArgumentNullException>(() => nullServices!.AddCompositeRateLimiter());
        Assert.Throws<ArgumentNullException>(() => nullServices!.AddInMemoryDefensiveLockout());

        var services = new ServiceCollection();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            services.AddSlidingWindowRateLimiter(o => o.PermitLimit = 0));

        // RateLimitingMetrics selective listener gating (counter-only and histogram-only)
        long counterMeasurements = 0;
        long histogramMeasurements = 0;
        using (var counterOnly = new MeterListener())
        {
            counterOnly.InstrumentPublished = (inst, l) =>
            {
                if (inst.Meter.Name == RateLimitingMetrics.MeterName && inst.Name == "rate_limit.requests.total")
                {
                    l.EnableMeasurementEvents(inst);
                }
            };
            counterOnly.SetMeasurementEventCallback<long>((_, _, _, _) => counterMeasurements++);
            counterOnly.Start();
            RateLimitingMetrics.RecordRequest("test", "acquired", 1.5);
        }
        counterMeasurements.Should().BeGreaterThan(0);

        using (var histogramOnly = new MeterListener())
        {
            histogramOnly.InstrumentPublished = (inst, l) =>
            {
                if (inst.Meter.Name == RateLimitingMetrics.MeterName && inst.Name == "rate_limit.lease.duration")
                {
                    l.EnableMeasurementEvents(inst);
                }
            };
            histogramOnly.SetMeasurementEventCallback<double>((_, _, _, _) => histogramMeasurements++);
            histogramOnly.Start();
            RateLimitingMetrics.RecordRequest("test", "acquired", 2.5);
        }
        histogramMeasurements.Should().BeGreaterThan(0);

        // ClientIpNormalizer missing edge assertions
        Assert.Throws<ArgumentException>(() => ClientIpNormalizer.Normalize("1.2.3.4", "   "));
        ClientIpNormalizer.Normalize("[]:80", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("[%eth0]", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("%eth0", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("fe80::1%eth0", "fb").Should().Be("fe80::1");
        ClientIpNormalizer.Normalize("[fe80::1%1]", "fb").Should().Be("fe80::1");
        ClientIpNormalizer.Normalize("::1%eth0", "fb").Should().Be("fb");
    }

    [Fact]
    public async Task PartitionsLimitersAndComposite_RollbackRetirementAndAggregation_KillsPartitionMutants()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));

        // Fixed/Sliding/TokenBucket rejected AcquireWithRollbackAsync returns default token & permits<=0 RollbackAsync is no-op
        var fw = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromSeconds(10) }, time);
        (await fw.AcquireWithRollbackAsync("k", 1)).Value.Lease.IsAcquired.Should().BeTrue();
        var fwRej = (await fw.AcquireWithRollbackAsync("k", 1)).Value;
        fwRej.Lease.IsAcquired.Should().BeFalse();
        fwRej.RollbackToken.Should().Be(default(RateLimitRollbackToken));
        await fw.RollbackAsync(new RateLimitRollbackToken("k", 0, 0));
        (await fw.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeFalse();

        var sw = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromSeconds(10), SegmentsPerWindow = 2 }, time);
        var swAcq = (await sw.AcquireWithRollbackAsync("k", 2)).Value;
        var swRej = (await sw.AcquireWithRollbackAsync("k", 1)).Value;
        swRej.Lease.IsAcquired.Should().BeFalse();
        swRej.RollbackToken.Should().Be(default(RateLimitRollbackToken));
        await sw.RollbackAsync(new RateLimitRollbackToken("k", 0, swAcq.RollbackToken.EpochIndex));
        (await sw.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeFalse();

        // Advance past segment expiry: rollback of expired epoch is ignored; rollback of active epoch clamps and clears cleanly
        time.Advance(TimeSpan.FromSeconds(10));
        await sw.RollbackAsync(swAcq.RollbackToken);
        var swCur = (await sw.AcquireWithRollbackAsync("k", 2)).Value;
        await sw.RollbackAsync(new RateLimitRollbackToken("k", 5, swCur.RollbackToken.EpochIndex));
        var swPost = (await sw.AcquireAsync("k", 2)).Value;
        swPost.IsAcquired.Should().BeTrue();

        var tb = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromSeconds(10) }, time);
        (await tb.AcquireWithRollbackAsync("k", 1)).Value.Lease.IsAcquired.Should().BeTrue();
        var tbRej = (await tb.AcquireWithRollbackAsync("k", 1)).Value;
        tbRej.Lease.IsAcquired.Should().BeFalse();
        tbRej.RollbackToken.Should().Be(default(RateLimitRollbackToken));
        await tb.RollbackAsync(new RateLimitRollbackToken("k", 0, 0));
        (await tb.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeFalse();

        // Partition internals: SlidingWindowPartition exact Segments.Length wrap, retired Refund, and segment cleanup
        var swPart = new SlidingWindowPartition(3, TimeSpan.FromSeconds(3), 3, time.GetUtcNow());
        var (l1, seg0) = swPart.TryAcquireWithEpoch(2, time.GetUtcNow());
        l1.RemainingPermits.Should().Be(1);
        swPart.Refund(1);
        swPart.TryAcquire(2, time.GetUtcNow()).IsAcquired.Should().BeTrue(); // usage=3 after 2-1+2
        // Advance exactly segments.Length (=3s) so Array.Clear clears segments cleanly before advancing further
        swPart.TryAcquire(1, time.GetUtcNow().AddSeconds(3)).RemainingPermits.Should().Be(2);
        swPart.TryAcquire(1, time.GetUtcNow().AddSeconds(4)).RemainingPermits.Should().Be(1);
        swPart.TryRetireIfIdle(time.GetUtcNow().AddSeconds(20)).Should().BeTrue();
        swPart.Refund(1, seg0);

        // FixedWindowPartition epoch guard & Math.Max clamping
        var fwPart = new FixedWindowPartition(2, TimeSpan.FromSeconds(10), time.GetUtcNow());
        var (_, win0) = fwPart.TryAcquireWithEpoch(2, time.GetUtcNow());
        fwPart.TryAcquire(2, time.GetUtcNow().AddSeconds(10)).IsAcquired.Should().BeTrue();
        fwPart.Refund(2, win0);
        fwPart.TryAcquire(1, time.GetUtcNow().AddSeconds(10)).IsAcquired.Should().BeFalse();
        fwPart.Refund(5, win0 + 1);
        var fwPostRefund = fwPart.TryAcquire(2, time.GetUtcNow().AddSeconds(10));
        fwPostRefund.IsAcquired.Should().BeTrue();
        fwPostRefund.RemainingPermits.Should().Be(0);

        // TokenBucketPartition exact windowTicks boundary, partial refill IsIdle, and over-refund clamping
        var tbPart = new TokenBucketPartition(2, TimeSpan.FromSeconds(10), time.GetUtcNow());
        tbPart.TryAcquire(2, time.GetUtcNow()).IsAcquired.Should().BeTrue();
        tbPart.TryAcquire(1, time.GetUtcNow()).IsAcquired.Should().BeFalse();
        tbPart.IsIdle(time.GetUtcNow().AddSeconds(5)).Should().BeFalse();
        tbPart.IsIdle(time.GetUtcNow().AddSeconds(10)).Should().BeTrue();
        tbPart.Refund(10); // over-refund clamped to capacity
        tbPart.TryAcquire(2, time.GetUtcNow()).RemainingPermits.Should().Be(0);
        tbPart.IsIdle(time.GetUtcNow().AddSeconds(5)).Should().BeFalse();

        // ConcurrencyPartition retired release returns false
        var cp = new ConcurrencyPartition(1);
        cp.TryAcquire(1, out _).Should().BeTrue();
        cp.TryRetire().Should().BeFalse();
        cp.ReleaseAndCheckIdle(1).Should().BeTrue();
        cp.TryRetire().Should().BeTrue();
        cp.ReleaseAndCheckIdle(1).Should().BeFalse();

        // CompositeRateLimiter: default rollback token, sync-only rollback, rejection remainingPermits Min, dual exceptions
        var syncChild = new SyncOnlyRollbackLimiter(remainingPermits: 5, reject: false);
        var rejectChild = new SyncOnlyRollbackLimiter(remainingPermits: 2, reject: true);
        var compSyncReject = new CompositeRateLimiter(syncChild, rejectChild);
        await compSyncReject.RollbackAsync(default);
        var rejRes = await compSyncReject.AcquireAsync("k", 1);
        rejRes.Value.IsAcquired.Should().BeFalse();
        rejRes.Value.RemainingPermits.Should().Be(2);
        syncChild.RollbackCount.Should().Be(1);

        var syncSmall = new SyncOnlyRollbackLimiter(remainingPermits: 1, reject: false);
        var rejectLarger = new SyncOnlyRollbackLimiter(remainingPermits: 5, reject: true);
        var compKeepSmaller = new CompositeRateLimiter(syncSmall, rejectLarger);
        (await compKeepSmaller.AcquireAsync("k", 1)).Value.RemainingPermits.Should().Be(1);

        // Outer Composite rollback invokes sync-only child RollbackPermits & IRollbackableRateLimiter.RollbackPermits forwards
        var syncOuterChild = new SyncOnlyRollbackLimiter(remainingPermits: 5, reject: false);
        var compSyncOuter = new CompositeRateLimiter(syncOuterChild);
        var outerOk = await compSyncOuter.AcquireWithRollbackAsync("k", 1);
        await compSyncOuter.RollbackAsync(outerOk.Value.RollbackToken);
        syncOuterChild.RollbackCount.Should().Be(1);
        ((IRollbackableRateLimiter)compSyncOuter).RollbackPermits("k", 1);
        syncOuterChild.RollbackCount.Should().Be(2);

        // Dual throwing Dispose children inside RollbackAcquiredAsync (triggered by downstream reject)
        var rd1 = new ThrowingDisposeLimiter();
        var rd2 = new ThrowingDisposeLimiter();
        var compDualRollbackDispose = new CompositeRateLimiter(rd1, rd2, rejectChild);
        var dispRbEx = await Assert.ThrowsAsync<AggregateException>(() => compDualRollbackDispose.AcquireAsync("k", 1));
        dispRbEx.InnerExceptions.Count.Should().Be(2);

        // Dual throwing children on Dispose, RollbackAcquiredAsync, and RollbackQuotasOnlyAsync
        var d1 = new ThrowingDisposeLimiter();
        var d2 = new ThrowingDisposeLimiter();
        var compDualDispose = new CompositeRateLimiter(d1, d2);
        var okDual = (await compDualDispose.AcquireAsync("k", 1)).Value;
        var dispEx = Assert.Throws<AggregateException>(() => okDual.Dispose());
        dispEx.InnerExceptions.Count.Should().Be(2);

        var rb1 = new ThrowingRollbackLimiter(throwOnRollback: true, failAcquire: false);
        var rb2 = new ThrowingRollbackLimiter(throwOnRollback: true, failAcquire: false);
        var compDualRbFail = new CompositeRateLimiter(rb1, rb2, rejectChild);
        var rbFailEx = await Assert.ThrowsAsync<AggregateException>(() => compDualRbFail.AcquireAsync("k", 1));
        rbFailEx.InnerExceptions.Count.Should().Be(2);

        var rb3 = new ThrowingRollbackLimiter(throwOnRollback: true, failAcquire: false);
        var rb4 = new ThrowingRollbackLimiter(throwOnRollback: true, failAcquire: false);
        var compDualOuter = new CompositeRateLimiter(rb3, rb4);
        var okDualOuter = (await compDualOuter.AcquireWithRollbackAsync("k", 1)).Value;
        var outerRbEx = await Assert.ThrowsAsync<AggregateException>(() => compDualOuter.RollbackAsync(okDualOuter.RollbackToken).AsTask());
        outerRbEx.InnerExceptions.Count.Should().Be(2);
    }

    [Fact]
    public async Task CoreRemainingMutants_ExactBoundariesAndConcurrency_KillsRemainingSurvivingMutants()
    {
        var baseTime = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var windowTicks = TimeSpan.FromSeconds(64).Ticks;
        var lockoutTicks = TimeSpan.FromSeconds(30).Ticks;

        // 1. ClientIpNormalizer null input + invalid fallback, ::ffff:octal:port, invalid port, and oversized octet
        Assert.Throws<ArgumentException>(() => ClientIpNormalizer.Normalize((string?)null, "   "));
        ClientIpNormalizer.Normalize("::ffff:010.0.0.1:50051", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("::ffff:192.0.2.10:notaport", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("::ffff:192.0.2.10:99999", "fb").Should().Be("fb");
        ClientIpNormalizer.Normalize("1.2.1234", "fb").Should().Be("fb");

        // 2. DateTimeMath large double overflow beyond long.MaxValue
        DateTimeMath.AddSecondsSaturating(baseTime, 1e20).Should().Be(DateTimeOffset.MaxValue);

        // 3. DefensiveLockoutEntry exact 4096 vs segmented 4097 precision & MinValue segIdx==0 & Array.Clear checks
        var exact4096 = new DefensiveLockoutEntry(4096);
        exact4096.EvaluateRecordFailure(baseTime.AddMilliseconds(500), windowTicks, lockoutTicks, out _, out _);
        exact4096.EvaluateCheck(baseTime.AddSeconds(64), windowTicks, out var exactStillActive, out _);
        exactStillActive.FailureCount.Should().Be(1);

        var minEntry = new DefensiveLockoutEntry(4097);
        minEntry.EvaluateRecordFailure(DateTimeOffset.MinValue, windowTicks, lockoutTicks, out _, out _);
        minEntry.EvaluateCheck(DateTimeOffset.MinValue, windowTicks, out var minCheck, out _);
        minCheck.FailureCount.Should().Be(1);
        minEntry.EvaluateCheck(DateTimeOffset.MinValue.AddTicks(windowTicks), windowTicks, out var minExp, out _);
        minExp.FailureCount.Should().Be(0);

        // ResetWindowBuffer sets _lastSegmentIndex = -1 (tested at MinValue segIdx==0 across 64-segment clear)
        var minLock = new DefensiveLockoutEntry(4097);
        for (var i = 0; i < 4097; i++)
        {
            minLock.EvaluateRecordFailure(DateTimeOffset.MinValue, windowTicks, 1L, out _, out _);
        }
        minLock.EvaluateRecordFailure(DateTimeOffset.MinValue.AddTicks(1L), windowTicks, 1L, out _, out _);
        minLock.EvaluateCheck(DateTimeOffset.MinValue.AddTicks(windowTicks), windowTicks, out var minLockExp, out _);
        minLockExp.FailureCount.Should().Be(0);

        var segClear = new DefensiveLockoutEntry(4097);
        segClear.EvaluateRecordFailure(baseTime, windowTicks, lockoutTicks, out _, out _);
        segClear.EvaluateRecordFailure(baseTime.AddSeconds(64), windowTicks, lockoutTicks, out var segAfter64, out _);
        segAfter64.FailureCount.Should().Be(1);
        segClear.EvaluateCheck(baseTime.AddSeconds(65), windowTicks, out var segAfter65, out _);
        segAfter65.FailureCount.Should().Be(1);

        // ResetWindowBuffer Array.Clear(_segmentCounts) observable across subsequent 64-segment expiration
        var segLock = new DefensiveLockoutEntry(4097);
        for (var i = 0; i < 4097; i++)
        {
            segLock.EvaluateRecordFailure(baseTime.AddSeconds(10), windowTicks, lockoutTicks, out _, out _);
        }
        segLock.EvaluateRecordFailure(baseTime.AddSeconds(45), windowTicks, lockoutTicks, out _, out _);
        segLock.EvaluateRecordFailure(baseTime.AddSeconds(74), windowTicks, lockoutTicks, out var postClear, out _);
        postClear.FailureCount.Should().Be(2);

        // 4. InMemoryDefensiveLockoutStore missing ResetAsync, Pass 1 short-circuit, CheckLockoutAsync cleanup, concurrent race
        var time = new FakeTimeProvider(baseTime);
        var store = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 2,
            FailureWindow = TimeSpan.FromSeconds(30),
            LockoutDuration = TimeSpan.FromSeconds(20),
            MaxTrackedKeys = 5
        }, time);
        await store.ResetAsync("ip:never-existed");

        // 1 expired + 4 active unlocked keys: Pass 1 removes 1 expired -> Count=4 < 5, must NOT trigger Pass 2
        await store.RecordFailureAsync("ip:exp");
        time.Advance(TimeSpan.FromSeconds(20));
        for (var i = 0; i < 4; i++)
        {
            await store.RecordFailureAsync($"ip:act-{i}");
        }
        time.Advance(TimeSpan.FromSeconds(15)); // ip:exp is now 35s old (>30s), ip:act-0..3 are 15s old (<30s)
        await store.RecordFailureAsync("ip:act-4");
        for (var i = 0; i < 4; i++)
        {
            (await store.CheckLockoutAsync($"ip:act-{i}")).Value.FailureCount.Should().Be(1);
        }

        // CheckLockoutAsync removes expired entry so pool capacity isn't falsely saturated
        var smallCap = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 2,
            FailureWindow = TimeSpan.FromSeconds(10),
            LockoutDuration = TimeSpan.FromSeconds(10),
            MaxTrackedKeys = 2
        }, time);
        await smallCap.RecordFailureAsync("ip:c1");
        time.Advance(TimeSpan.FromSeconds(15));
        (await smallCap.CheckLockoutAsync("ip:c1")).Value.FailureCount.Should().Be(0);
        await smallCap.RecordFailureAsync("ip:c2");
        await smallCap.RecordFailureAsync("ip:c3");
        (await smallCap.CheckLockoutAsync("ip:c2")).Value.FailureCount.Should().Be(1);

        // Concurrent RecordFailureAsync + ResetAsync race exercises retired-entry retry branch
        var raceStore = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions { MaxFailedAttempts = 1000 }, time);
        var raceTasks = new Task[Environment.ProcessorCount * 4];
        for (var t = 0; t < raceTasks.Length; t++)
        {
            var idx = t;
            raceTasks[t] = Task.Run(async () =>
            {
                for (var iter = 0; iter < 50; iter++)
                {
                    if ((idx + iter) % 3 == 0)
                    {
                        await raceStore.ResetAsync("ip:hot-race");
                    }
                    else
                    {
                        await raceStore.RecordFailureAsync("ip:hot-race");
                    }
                }
            });
        }
        await Task.WhenAll(raceTasks);

        // 5. SlidingWindowPartition Array.Clear wrap & Refund -= vs += & age >= Segments.Length
        var swPart = new SlidingWindowPartition(3, TimeSpan.FromSeconds(3), 3, baseTime);
        swPart.TryAcquire(2, baseTime).IsAcquired.Should().BeTrue();
        swPart.TryAcquire(1, baseTime.AddSeconds(3)).IsAcquired.Should().BeTrue(); // exact wrap == 3
        swPart.TryAcquire(1, baseTime.AddSeconds(4)).IsAcquired.Should().BeTrue();
        swPart.TryAcquire(1, baseTime.AddSeconds(5)).IsAcquired.Should().BeTrue();
        var wrapCheck = swPart.TryAcquire(3, baseTime.AddSeconds(6)); // clears slot 0; usage=2, cannot grant 3
        wrapCheck.IsAcquired.Should().BeFalse();
        wrapCheck.RemainingPermits.Should().Be(1);

        var swRefund = new SlidingWindowPartition(3, TimeSpan.FromSeconds(3), 3, baseTime);
        var (_, s0) = swRefund.TryAcquireWithEpoch(2, baseTime);
        swRefund.Refund(1); // slot0 = 1, usage = 1
        swRefund.TryAcquire(1, baseTime.AddSeconds(1)).RemainingPermits.Should().Be(1); // seg1 = 1, usage = 2
        swRefund.TryAcquire(1, baseTime.AddSeconds(2)).RemainingPermits.Should().Be(0); // seg2 = 1, usage = 3
        swRefund.TryAcquire(1, baseTime.AddSeconds(3)).RemainingPermits.Should().Be(0); // expires slot0 (1): usage = 2 -> grant 1 -> remaining = 0!

        var swLimiter = new SlidingWindowRateLimiter(new RateLimiterOptions
        {
            PermitLimit = 2,
            Window = TimeSpan.FromSeconds(10),
            SegmentsPerWindow = 2
        }, time);
        var swFirst = (await swLimiter.AcquireWithRollbackAsync("k-age", 2)).Value;
        time.Advance(TimeSpan.FromSeconds(10));
        var swAdv = (await swLimiter.AcquireAsync("k-age", 1)).Value; // advances _lastSegmentIndex by 2
        swAdv.RemainingPermits.Should().Be(1);
        await swLimiter.RollbackAsync(swFirst.RollbackToken); // age == 2 == SegmentsPerWindow -> ignored!
        (await swLimiter.AcquireAsync("k-age", 1)).Value.RemainingPermits.Should().Be(0);

        // Refund(permits > segmentCount, epoch) clamping & -= vs += verification via 1-segment expiry
        var swCur = (await swLimiter.AcquireWithRollbackAsync("k-clamp", 2)).Value;
        await swLimiter.RollbackAsync(new RateLimitRollbackToken("k-clamp", 5, swCur.RollbackToken.EpochIndex));
        var swAfterClamp = (await swLimiter.AcquireAsync("k-clamp", 2)).Value;
        swAfterClamp.IsAcquired.Should().BeTrue();
        swAfterClamp.RemainingPermits.Should().Be(0);
        time.Advance(TimeSpan.FromSeconds(10));
        (await swLimiter.AcquireAsync("k-clamp", 1)).Value.RemainingPermits.Should().Be(1);

        var swSub = (await swLimiter.AcquireWithRollbackAsync("k-sub", 2)).Value;
        await swLimiter.RollbackAsync(new RateLimitRollbackToken("k-sub", 1, swSub.RollbackToken.EpochIndex));
        time.Advance(TimeSpan.FromSeconds(5));
        var swSubAfter = (await swLimiter.AcquireAsync("k-sub", 1)).Value;
        swSubAfter.IsAcquired.Should().BeTrue();
        swSubAfter.RemainingPermits.Should().Be(0);
        time.Advance(TimeSpan.FromSeconds(5));
        var swSubNext = (await swLimiter.AcquireAsync("k-sub", 1)).Value;
        swSubNext.IsAcquired.Should().BeTrue();
        swSubNext.RemainingPermits.Should().Be(0);

        // Positive RollbackAsync restores permits across FixedWindow, SlidingWindow, and TokenBucket
        var fwRbPos = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromSeconds(10) }, time);
        var fwTok = (await fwRbPos.AcquireWithRollbackAsync("k", 1)).Value;
        await fwRbPos.RollbackAsync(fwTok.RollbackToken);
        (await fwRbPos.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeTrue();

        var tbRbPos = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromSeconds(10) }, time);
        var tbTok = (await tbRbPos.AcquireWithRollbackAsync("k", 1)).Value;
        await tbRbPos.RollbackAsync(tbTok.RollbackToken);
        (await tbRbPos.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeTrue();

        // Empty-key rollback tokens do not refund
        var fwEmpty = new FixedWindowRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromSeconds(10) }, time);
        (await fwEmpty.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeTrue();
        await fwEmpty.RollbackAsync(new RateLimitRollbackToken(string.Empty, 1, 0));
        (await fwEmpty.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeFalse();

        var tbEmpty = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromSeconds(10) }, time);
        (await tbEmpty.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeTrue();
        await tbEmpty.RollbackAsync(new RateLimitRollbackToken(string.Empty, 1, 0));
        (await tbEmpty.AcquireAsync("k", 1)).Value.IsAcquired.Should().BeFalse();

        // Null-key rollback tokens fail RollbackAsync safely without calling TryGetValue(null!)
        await fwEmpty.RollbackAsync(new RateLimitRollbackToken(null!, 1, 0));
        await swLimiter.RollbackAsync(new RateLimitRollbackToken(null!, 1, 0));
        await tbEmpty.RollbackAsync(new RateLimitRollbackToken(null!, 1, 0));

        // ConcurrencyRateLimiter: acquire+release increments idle epoch before saturation so next key prunes idle partition
        var ccEpoch = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 1, MaxPartitions = 1 });
        (await ccEpoch.AcquireAsync("k1", 1)).Value.Dispose(); // _idleTransitionEpoch becomes 1
        var ccK2 = (await ccEpoch.AcquireAsync("k2", 1)).Value;
        ccK2.IsAcquired.Should().BeTrue();
        ccK2.Dispose();

        // 6. TokenBucketPartition partial Refund clamp, refill cap <= capacity, and partial IsIdle
        var tbPart = new TokenBucketPartition(4, TimeSpan.FromSeconds(10), baseTime);
        tbPart.TryAcquire(3, baseTime).RemainingPermits.Should().Be(1);
        tbPart.Refund(1);
        tbPart.TryAcquire(2, baseTime).RemainingPermits.Should().Be(0);
        tbPart.Refund(10);
        tbPart.TryAcquire(1, baseTime).RemainingPermits.Should().Be(3);
        tbPart.TryAcquire(1, baseTime.AddSeconds(100)).RemainingPermits.Should().Be(3);
        tbPart.IsIdle(baseTime.AddSeconds(102)).Should().BeFalse();
        tbPart.IsIdle(baseTime.AddSeconds(103)).Should().BeTrue();

        // 7. TokenBucketPartition partial refill & partial refund clamp against (_maxSubTokens - _subTokens) vs (_maxSubTokens + _subTokens)
        var tbCap = new TokenBucketPartition(4, TimeSpan.FromSeconds(4), baseTime);
        tbCap.TryAcquire(2, baseTime).RemainingPermits.Should().Be(2); // 2 remaining out of 4
        tbCap.TryAcquire(1, baseTime.AddSeconds(3)).RemainingPermits.Should().Be(3); // +3s generates 3 -> clamped to 4, consume 1 -> 3 (not 4)
        var tbCapRefund = new TokenBucketPartition(4, TimeSpan.FromSeconds(4), baseTime);
        tbCapRefund.TryAcquire(2, baseTime).RemainingPermits.Should().Be(2);
        tbCapRefund.Refund(3); // 3 >= (4 - 2) -> clamp to 4 (not 2 + 3 = 5)
        tbCapRefund.TryAcquire(1, baseTime).RemainingPermits.Should().Be(3);

        // 8. TokenBucketRateLimiter sub-millisecond window clamps RetryAfter >= 1ms when permits > PermitLimit
        var tbSubMs = new TokenBucketRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromTicks(100) }, time);
        var tbOver = (await tbSubMs.AcquireAsync("unseen", 2)).Value;
        tbOver.IsAcquired.Should().BeFalse();
        tbOver.RetryAfter.Should().Be(TimeSpan.FromMilliseconds(1));

        // 9. ConcurrencyRateLimiter & SlidingWindowRateLimiter permits > _permitLimit on saturated partition pool return RemainingPermits == _permitLimit
        var ccSat = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 1, MaxPartitions = 1 });
        using var ccHold = (await ccSat.AcquireAsync("active", 1)).Value;
        var ccOver = (await ccSat.AcquireAsync("unseen-over", 2)).Value;
        ccOver.IsAcquired.Should().BeFalse();
        ccOver.RemainingPermits.Should().Be(1);

        // ConcurrencyRateLimiter initial _lastSaturatedIdleEpoch=-1 vs +1 when idle epoch == 1 on first saturation check
        var ccEpochOne = new ConcurrencyRateLimiter(new ConcurrencyRateLimiterOptions { PermitLimit = 1, MaxPartitions = 2 });
        (await ccEpochOne.AcquireAsync("idle-first", 1)).Value.Dispose(); // _idleTransitionEpoch == 1
        using var ccHoldSecond = (await ccEpochOne.AcquireAsync("active-second", 1)).Value;
        using var ccTriggerPrune = (await ccEpochOne.AcquireAsync("third-prunes-idle", 1)).Value;
        ccTriggerPrune.IsAcquired.Should().BeTrue();

        var swSat = new SlidingWindowRateLimiter(new RateLimiterOptions { PermitLimit = 1, Window = TimeSpan.FromSeconds(10), MaxPartitions = 1 }, time);
        (await swSat.AcquireAsync("active", 1)).Value.IsAcquired.Should().BeTrue();
        var swOver = (await swSat.AcquireAsync("unseen-over", 2)).Value;
        swOver.IsAcquired.Should().BeFalse();
        swOver.RemainingPermits.Should().Be(1);

        // 10. InMemoryDefensiveLockoutStore Pass 2 returns early (< MaxTrackedKeys), evicts unlocked when >= MaxTrackedKeys, isolates dev: pool, and retains active entry on repeated CheckLockoutAsync
        var protectStore = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 2,
            FailureWindow = TimeSpan.FromSeconds(30),
            LockoutDuration = TimeSpan.FromSeconds(30),
            MaxTrackedKeys = 20
        }, time);
        await protectStore.RecordFailureAsync("ip:locked-vip");
        await protectStore.RecordFailureAsync("ip:locked-vip");
        for (var i = 0; i < 19; i++)
        {
            await protectStore.RecordFailureAsync($"ip:unlocked-prot-{i}");
        }
        await protectStore.RecordFailureAsync("ip:trigger-pass2");
        (await protectStore.CheckLockoutAsync("ip:locked-vip")).Value.IsLockedOut.Should().BeTrue();
        var protUnlockedAlive = 0;
        for (var i = 0; i < 19; i++)
        {
            if ((await protectStore.CheckLockoutAsync($"ip:unlocked-prot-{i}")).Value.FailureCount > 0)
            {
                protUnlockedAlive++;
            }
        }
        protUnlockedAlive.Should().Be(17);

        var activeKeep = (await protectStore.CheckLockoutAsync("ip:locked-vip")).Value;
        activeKeep.IsLockedOut.Should().BeTrue();
        (await protectStore.CheckLockoutAsync("ip:locked-vip")).Value.IsLockedOut.Should().BeTrue();

        // dev:* pool is strictly isolated from ip:* pool under saturation
        var isoStore = new InMemoryDefensiveLockoutStore(new DefensiveLockoutOptions
        {
            MaxFailedAttempts = 1,
            FailureWindow = TimeSpan.FromSeconds(30),
            LockoutDuration = TimeSpan.FromSeconds(30),
            MaxTrackedKeys = 2
        }, time);
        await isoStore.RecordFailureAsync("ip:iso-a");
        await isoStore.RecordFailureAsync("ip:iso-b");
        for (var i = 0; i < 6; i++)
        {
            await isoStore.RecordFailureAsync($"dev:flood-{i}");
        }
        (await isoStore.CheckLockoutAsync("ip:iso-a")).Value.IsLockedOut.Should().BeTrue();
        (await isoStore.CheckLockoutAsync("ip:iso-b")).Value.IsLockedOut.Should().BeTrue();

        // 11. TokenBucketRateLimiter saturation cooldown: blocks rescan within 50ms and reclaims rolled-back idle partition after cooldown
        var tbCooldown = new TokenBucketRateLimiter(new RateLimiterOptions
        {
            PermitLimit = 1,
            Window = TimeSpan.FromSeconds(10),
            MaxPartitions = 1
        }, time);
        var tbHeld = (await tbCooldown.AcquireWithRollbackAsync("k1", 1)).Value;
        tbCooldown.TryAcquire("k2", 1, out var satReject).Should().BeFalse();
        satReject.IsAcquired.Should().BeFalse();
        await tbCooldown.RollbackAsync(tbHeld.RollbackToken);
        tbCooldown.TryAcquire("k3", 1, out var duringCooldown).Should().BeFalse();
        duringCooldown.IsAcquired.Should().BeFalse();
        await Task.Delay(80);
        tbCooldown.TryAcquire("k4", 1, out var afterCooldown).Should().BeTrue();
        afterCooldown.IsAcquired.Should().BeTrue();
    }
}
