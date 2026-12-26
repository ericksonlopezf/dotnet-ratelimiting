// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Specifies configuration options for perimeter defensive lockout protection against brute-force and credential-stuffing sweeps.
/// </summary>
public sealed class DefensiveLockoutOptions
{
    private int _maxFailedAttempts = 10;
    private TimeSpan _failureWindow = TimeSpan.FromMinutes(5);
    private TimeSpan _lockoutDuration = TimeSpan.FromMinutes(15);
    private IList<string> _excludedPathPrefixes = ["/health"];
    private IList<string> _monitoredPathSegments = ["/auth/"];
    private string _deviceTokenHeaderName = "Device-Token";
    private int _maxDeviceTokenLength = 256;
    private int _maxTrackedKeys = 50_000;

    /// <summary>
    /// Gets or sets a value indicating whether defensive lockout evaluation is enabled.
    /// </summary>
    /// <value><see langword="true"/> to enforce defensive lockouts; otherwise, <see langword="false"/>. The default value is <see langword="true"/>.</value>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum number of failed attempts permitted within <see cref="FailureWindow"/> before triggering a lockout.
    /// </summary>
    /// <value>A positive integer failure threshold in attempts. The default value is <c>10</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than 1.</exception>
    public int MaxFailedAttempts
    {
        get => _maxFailedAttempts;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _maxFailedAttempts = value;
        }
    }

    /// <summary>
    /// Gets or sets the sliding observation window for counting failed authentication attempts.
    /// </summary>
    /// <value>A positive <see cref="TimeSpan"/> specifying the observation window. The default value is <c>TimeSpan.FromMinutes(5)</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than or equal to <see cref="TimeSpan.Zero"/>.</exception>
    public TimeSpan FailureWindow
    {
        get => _failureWindow;
        set
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "FailureWindow must be greater than zero.");
            }

            _failureWindow = value;
        }
    }

    /// <summary>
    /// Gets or sets the duration for which a key remains locked out once <see cref="MaxFailedAttempts"/> is reached.
    /// </summary>
    /// <value>A positive <see cref="TimeSpan"/> specifying the lockout duration. The default value is <c>TimeSpan.FromMinutes(15)</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than or equal to <see cref="TimeSpan.Zero"/>.</exception>
    public TimeSpan LockoutDuration
    {
        get => _lockoutDuration;
        set
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "LockoutDuration must be greater than zero.");
            }

            _lockoutDuration = value;
        }
    }

    /// <summary>
    /// Gets or sets the request path prefixes (such as Kubernetes health and readiness probes) excluded from lockout checks and tracking.
    /// </summary>
    /// <value>A non-null list of excluded path prefixes. The default value is <c>["/health"]</c>.</value>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public IList<string> ExcludedPathPrefixes
    {
        get => _excludedPathPrefixes;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _excludedPathPrefixes = value;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether requests should be rejected with HTTP 503 when the backing lockout store fails.
    /// </summary>
    /// <value><see langword="true"/> to fail closed with HTTP 503; <see langword="false"/> to fail open. The default value is <see langword="false"/>.</value>
    public bool FailClosedOnStoreError { get; set; }

    /// <summary>
    /// Gets or sets the request path segments monitored for HTTP 401 Unauthorized responses.
    /// </summary>
    /// <value>A non-null list of monitored path segments; when empty, all non-excluded paths returning HTTP 401 are tracked. The default value is <c>["/auth/"]</c>.</value>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public IList<string> MonitoredPathSegments
    {
        get => _monitoredPathSegments;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _monitoredPathSegments = value;
        }
    }

    /// <summary>
    /// Gets or sets the optional device fingerprint HTTP header name evaluated independently alongside the client IP.
    /// </summary>
    /// <value>A non-empty HTTP header name. The default value is <c>"Device-Token"</c>.</value>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty or consists only of white-space characters.</exception>
    public string DeviceTokenHeaderName
    {
        get => _deviceTokenHeaderName;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            _deviceTokenHeaderName = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum raw character length accepted for the device token header before deterministic SHA-256 hashing is applied.
    /// </summary>
    /// <value>A positive integer character limit. The default value is <c>256</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than 1.</exception>
    public int MaxDeviceTokenLength
    {
        get => _maxDeviceTokenLength;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _maxDeviceTokenLength = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum tracked key capacity per isolated lockout pool (<c>ip:*</c> and <c>dev:*</c>).
    /// Expired entries and unlocked failure-window keys are evicted first; if 100% of pool capacity is occupied by
    /// active lockouts, the soonest-expiring locked entries are evicted to prevent unbounded memory growth.
    /// Prefer <c>RedisDefensiveLockoutStore</c> when peak active lockouts can exceed <see cref="MaxTrackedKeys"/>.
    /// </summary>
    /// <value>A positive integer key capacity. The default value is <c>50,000</c>.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than 1.</exception>
    public int MaxTrackedKeys
    {
        get => _maxTrackedKeys;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _maxTrackedKeys = value;
        }
    }
}
