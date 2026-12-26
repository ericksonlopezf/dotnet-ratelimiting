// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Xunit;

namespace EricksonLopez.RateLimiting.Tests;

[UnconditionalSuppressMessage(
    "Trimming",
    "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
    Justification = "Architecture fitness unit tests inspect assembly metadata in the untrimmed xUnit test host.")]
public sealed class ArchitectureRulesTests
{
    [Fact]
    public void Core_Classes_ShouldBeSealed()
    {
        var unsealedClasses = typeof(IRateLimiter).Assembly
            .GetTypes()
            .Where(t =>
                t.IsClass &&
                !t.IsAbstract &&
                t.Namespace is not null &&
                t.Namespace.StartsWith("EricksonLopez.RateLimiting", StringComparison.Ordinal) &&
                !t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            .Where(t => !t.IsSealed)
            .Select(t => t.FullName)
            .ToArray();

        unsealedClasses.Should().BeEmpty();
    }

    [Fact]
    public void Core_ShouldNotDependOn_AspNetCore()
    {
        var coreAssembly = typeof(IRateLimiter).Assembly;
        var referencedAssemblies = coreAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                name.StartsWith("EricksonLopez.RateLimiting.AspNetCore", StringComparison.Ordinal) ||
                name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal))
            .ToArray();

        referencedAssemblies.Should().BeEmpty();
    }

    [Fact]
    public void Core_ShouldNotDependOn_Redis()
    {
        var coreAssembly = typeof(IRateLimiter).Assembly;
        var referencedAssemblies = coreAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                name.StartsWith("EricksonLopez.RateLimiting.Redis", StringComparison.Ordinal) ||
                name.StartsWith("StackExchange.Redis", StringComparison.Ordinal))
            .ToArray();

        referencedAssemblies.Should().BeEmpty();
    }

    [Fact]
    public void Core_Interfaces_ShouldStartWithI()
    {
        var invalidInterfaces = typeof(IRateLimiter).Assembly
            .GetTypes()
            .Where(t =>
                t.IsInterface &&
                !t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            .Where(t => !t.Name.StartsWith('I') || (t.Name.Length > 1 && !char.IsUpper(t.Name[1])))
            .Select(t => t.FullName)
            .ToArray();

        invalidInterfaces.Should().BeEmpty();
    }
}
