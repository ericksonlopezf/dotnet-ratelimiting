// Copyright © Erickson Lopez. MIT License.
using System.Text.Json.Serialization;

namespace EricksonLopez.RateLimiting.Showcase.Support;

[JsonSourceGenerationOptions(WriteIndented = false, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ShowcaseConfigSnapshot))]
public sealed partial class ShowcaseJsonContext : JsonSerializerContext
{
}
