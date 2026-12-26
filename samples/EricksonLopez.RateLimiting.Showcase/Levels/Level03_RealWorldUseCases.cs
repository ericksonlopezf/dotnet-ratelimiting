// Copyright © Erickson Lopez. MIT License.
using System;
using System.Net;
using System.Security.Claims;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting;
using EricksonLopez.RateLimiting.AspNetCore;
using Microsoft.AspNetCore.Http;

namespace EricksonLopez.RateLimiting.Showcase.Levels;

public sealed class Level03_RealWorldUseCases : ILevel
{
    public int LevelNumber => 3;
    public string Title => "Real-World Domain Scenarios (IP Normalization & Multi-Tenancy)";
    Task ILevel.RunAsync() => RunAsync();

    public static async Task RunAsync()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("\n════════════════════════════════════════════════════════════════════════════════");
        Console.WriteLine(" LEVEL 03: REAL-WORLD PARTITIONING & CANONICAL IP NORMALIZATION");
        Console.WriteLine("════════════════════════════════════════════════════════════════════════════════");
        Console.ResetColor();

        // 3a. ClientIpNormalizer overloads (IPAddress? and string? gRPC/HTTP peers)
        var mappedIpv6 = ClientIpNormalizer.Normalize(IPAddress.Parse("::ffff:203.0.113.5"));
        var loopbackIpv6 = ClientIpNormalizer.Normalize(IPAddress.IPv6Loopback);
        var nullIpFallback = ClientIpNormalizer.Normalize((IPAddress?)null, ClientIpNormalizer.UnknownAddress);
        var grpcPeer = ClientIpNormalizer.Normalize("ipv6:[::ffff:198.51.100.42]:50051");
        var octalRejected = ClientIpNormalizer.Normalize("010.0.0.1", "invalid-ip");

        Console.WriteLine($"    -> ClientIpNormalizer(IPAddress): mapped={mappedIpv6}, loopback={loopbackIpv6}, fallback={nullIpFallback}");
        Console.WriteLine($"    -> ClientIpNormalizer(string): gRPC={grpcPeer}, octalRejected={octalRejected}");

        // 3b. RateLimitingMiddlewareOptions.ResolveDefaultPartitionKey (V2 Authenticated Claims vs V1 Legacy IP)
        var mwOptions = new RateLimitingMiddlewareOptions
        {
            KeyCompatibilityMode = PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp
        };

        var authContext = new DefaultHttpContext();
        authContext.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
        authContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("tenant_id", "acme:prod"),
                new Claim("sub", "user%42")
            ],
            authenticationType: "Bearer"));

        var v2Key = mwOptions.ResolveDefaultPartitionKey(authContext);
        Console.WriteLine($"    -> ResolveDefaultPartitionKey (V2 Claims + Escaping): '{v2Key}'");

        mwOptions.KeyCompatibilityMode = PartitionKeyCompatibilityMode.V1LegacyRemoteIpOnly;
        var v1Key = mwOptions.ResolveDefaultPartitionKey(authContext);
        Console.WriteLine($"    -> ResolveDefaultPartitionKey (V1 Legacy IP Only): '{v1Key}'");

        // 3c. Unauthenticated context falling back to normalized IP
        mwOptions.KeyCompatibilityMode = PartitionKeyCompatibilityMode.V2AuthenticatedClaimsAndNormalizedIp;
        var anonContext = new DefaultHttpContext();
        anonContext.Connection.RemoteIpAddress = IPAddress.Parse("::1");
        var anonKey = mwOptions.ResolveDefaultPartitionKey(anonContext);
        Console.WriteLine($"    -> ResolveDefaultPartitionKey (Unauthenticated ::1): '{anonKey}'");

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n [✓] Level 03 Real-World Use Cases completed successfully.");
        Console.ResetColor();
        await Task.CompletedTask;
    }
}
