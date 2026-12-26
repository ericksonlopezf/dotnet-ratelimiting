// Copyright © Erickson Lopez. MIT License.
using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace EricksonLopez.RateLimiting;

/// <summary>
/// Provides canonical, allocation-conscious client IP normalization across HTTP sockets and gRPC peer strings.
/// </summary>
/// <remarks>
/// Strips transport ports and link-local IPv6 zone indices, maps IPv4-mapped IPv6 addresses (<c>::ffff:x.x.x.x</c>)
/// to canonical IPv4 dotted-quad form, rejects ambiguous leading-zero POSIX octal IPv4 forms, and unifies IPv4/IPv6
/// loopback addresses to <c>127.0.0.1</c> so dual-stack transports cannot split rate-limit or lockout partitions.
/// </remarks>
public static class ClientIpNormalizer
{
    /// <summary>
    /// Specifies the default fallback identifier returned when a client IP address is missing or unparseable.
    /// </summary>
    public const string UnknownAddress = "unknown";

    /// <summary>
    /// Normalizes a socket <see cref="IPAddress"/> into a canonical partition string.
    /// </summary>
    /// <param name="address">The remote client IP address, or <see langword="null"/> if unavailable.</param>
    /// <param name="fallback">The fallback token returned when <paramref name="address"/> is <see langword="null"/>.</param>
    /// <returns>The canonicalized IPv4 or IPv6 address string, or <paramref name="fallback"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fallback"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="fallback"/> is empty or consists only of white-space characters.</exception>
    public static string Normalize(IPAddress? address, string fallback = UnknownAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fallback);

        if (address is null)
        {
            return fallback;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return "127.0.0.1";
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
        {
            if (!address.IsIPv6LinkLocal && !address.IsIPv6SiteLocal)
            {
                return fallback;
            }

            Span<byte> bytes = stackalloc byte[16];
            if (address.TryWriteBytes(bytes, out _))
            {
                address = new IPAddress(bytes);
            }
        }

        return address.ToString();
    }

    /// <summary>
    /// Normalizes a raw HTTP endpoint or gRPC peer string (such as <c>ipv4:203.0.113.5:54321</c> or <c>ipv6:[::ffff:203.0.113.5]:50051</c>) into a canonical IP string.
    /// </summary>
    /// <param name="endpointOrPeer">The raw IP, <c>ip:port</c>, <c>[ipv6]:port</c>, or gRPC peer string.</param>
    /// <param name="fallback">The fallback token returned when <paramref name="endpointOrPeer"/> is empty or invalid.</param>
    /// <returns>The canonicalized IPv4 or IPv6 address string, or <paramref name="fallback"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fallback"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="fallback"/> is empty or consists only of white-space characters.</exception>
    public static string Normalize(string? endpointOrPeer, string fallback = UnknownAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fallback);

        if (string.IsNullOrWhiteSpace(endpointOrPeer))
        {
            return fallback;
        }

        var span = endpointOrPeer.AsSpan().Trim();

        if (span.StartsWith("ipv4:", StringComparison.OrdinalIgnoreCase) ||
            span.StartsWith("ipv6:", StringComparison.OrdinalIgnoreCase))
        {
            span = span.Slice(5).Trim();
        }

        if (span.IsEmpty)
        {
            return fallback;
        }

        if (span[0] == '[')
        {
            var closeBracket = span.IndexOf(']');
            if (closeBracket < 1)
            {
                return fallback;
            }

            var trailing = span.Slice(closeBracket + 1);
            if (!trailing.IsEmpty)
            {
                if (trailing[0] != ':' ||
                    !ushort.TryParse(trailing.Slice(1), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                {
                    return fallback;
                }
            }

            var inner = span.Slice(1, closeBracket - 1);
            var scopeIdx = inner.IndexOf('%');
            if (scopeIdx >= 0)
            {
                if (scopeIdx == inner.Length - 1)
                {
                    return fallback;
                }

                inner = inner.Slice(0, scopeIdx);
                if (!IsValidEmbeddedIpv4IfPresent(inner) ||
                    !IPAddress.TryParse(inner, out var scopedBracketedIp) ||
                    scopedBracketedIp.AddressFamily != AddressFamily.InterNetworkV6 ||
                    (!scopedBracketedIp.IsIPv6LinkLocal && !scopedBracketedIp.IsIPv6SiteLocal))
                {
                    return fallback;
                }

                return Normalize(scopedBracketedIp, fallback);
            }

            if (!IsValidEmbeddedIpv4IfPresent(inner))
            {
                return fallback;
            }

            return IPAddress.TryParse(inner, out var bracketedIp)
                ? Normalize(bracketedIp, fallback)
                : fallback;
        }

        var unbracketedScopeIdx = span.IndexOf('%');
        if (unbracketedScopeIdx > 0)
        {
            if (unbracketedScopeIdx == span.Length - 1)
            {
                return fallback;
            }

            var withoutScope = span.Slice(0, unbracketedScopeIdx);
            if (IsValidEmbeddedIpv4IfPresent(withoutScope) &&
                IPAddress.TryParse(withoutScope, out var scopedIp) &&
                scopedIp.AddressFamily == AddressFamily.InterNetworkV6 &&
                (scopedIp.IsIPv6LinkLocal || scopedIp.IsIPv6SiteLocal))
            {
                return Normalize(scopedIp, fallback);
            }

            return fallback;
        }

        var firstColon = span.IndexOf(':');
        var lastColon = span.LastIndexOf(':');

        // Exactly one colon means IPv4:port (valid IPv6 always contains at least two colons)
        if (firstColon > 0 && firstColon == lastColon)
        {
            var hostPart = span.Slice(0, firstColon);
            var portPart = span.Slice(firstColon + 1);
            if (IsStrictCanonicalDecimalIpv4(hostPart) &&
                ushort.TryParse(portPart, NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
                IPAddress.TryParse(hostPart, out var ipv4WithPort))
            {
                return Normalize(ipv4WithPort, fallback);
            }

            return fallback;
        }

        // Direct IPv4 (no colons): enforce strict 4-octet decimal dotted-quad without leading zeros
        if (firstColon < 0)
        {
            if (!IsStrictCanonicalDecimalIpv4(span))
            {
                return fallback;
            }

            return IPAddress.TryParse(span, out var directIpv4)
                ? Normalize(directIpv4, fallback)
                : fallback;
        }

        if (IsValidEmbeddedIpv4IfPresent(span) && IPAddress.TryParse(span, out var directIpv6))
        {
            return Normalize(directIpv6, fallback);
        }

        // Handle unbracketed IPv4-mapped IPv6 with trailing port (e.g., "::ffff:192.0.2.10:50051")
        if (span.IndexOf('.') > 0)
        {
            var addrPart = span.Slice(0, lastColon);
            var portPart = span.Slice(lastColon + 1);
            if (IsValidEmbeddedIpv4IfPresent(addrPart) &&
                ushort.TryParse(portPart, NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
                IPAddress.TryParse(addrPart, out var mappedWithPort))
            {
                return Normalize(mappedWithPort, fallback);
            }
        }

        return fallback;
    }

    private static bool IsValidEmbeddedIpv4IfPresent(ReadOnlySpan<char> ipSpan)
    {
        if (ipSpan.IndexOf('.') < 0)
        {
            return true;
        }

        var lastColon = ipSpan.LastIndexOf(':');
        var ipv4Tail = ipSpan.Slice(lastColon + 1);
        return IsStrictCanonicalDecimalIpv4(ipv4Tail);
    }

    private static bool IsStrictCanonicalDecimalIpv4(ReadOnlySpan<char> candidate)
    {
        var octetCount = 0;
        var remaining = candidate;

        while (true)
        {
            var dotIdx = remaining.IndexOf('.');
            var octet = dotIdx >= 0 ? remaining.Slice(0, dotIdx) : remaining;

            // Reject leading zeros (e.g. "010", "00") which POSIX/BCL parse as octal
            if (octet.Length > 1 && octet[0] == '0')
            {
                return false;
            }

            if (!byte.TryParse(octet, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                return false;
            }

            octetCount++;
            if (dotIdx < 0)
            {
                break;
            }

            remaining = remaining.Slice(dotIdx + 1);
        }

        return octetCount == 4;
    }
}
