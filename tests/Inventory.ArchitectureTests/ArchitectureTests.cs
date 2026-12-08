using System.Reflection;
using FluentAssertions;
using Inventory.Domain.Common;
using NetArchTest.Rules;
using Xunit;

namespace Inventory.ArchitectureTests;

public sealed class ArchitectureTests
{
    private static readonly Assembly DomainAssembly = typeof(Entity).Assembly;
    private static readonly Assembly ApplicationAssembly = Assembly.Load("Inventory.Application");

    [Fact]
    public void Domain_Should_Not_Have_Dependency_On_Other_Layers_Or_External_Frameworks()
    {
        string[] forbiddenNamespaces =
        [
            "Inventory.Application",
            "Inventory.Infrastructure",
            "Inventory.Api",
            "Microsoft.EntityFrameworkCore",
            "Dapper",
            "Microsoft.AspNetCore",
            "StackExchange.Redis",
            "RabbitMQ.Client",
            "Npgsql",
        ];

        var result = Types.InAssembly(DomainAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbiddenNamespaces)
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            $"Inventory.Domain must remain pure with zero external or outer-layer dependencies. Violating types: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Domain_Assembly_Should_Only_Reference_Bcl_Assemblies()
    {
        var nonBclReferences = DomainAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name)
            .Where(name => name is not null
                && !name.StartsWith("System", StringComparison.Ordinal)
                && !string.Equals(name, "netstandard", StringComparison.Ordinal)
                && !string.Equals(name, "mscorlib", StringComparison.Ordinal))
            .ToList();

        nonBclReferences.Should().BeEmpty("Inventory.Domain must have zero external NuGet or project references");
    }

    [Fact]
    public void Application_Should_Not_Have_Dependency_On_Infrastructure_Or_Api()
    {
        string[] forbiddenNamespaces =
        [
            "Inventory.Infrastructure",
            "Inventory.Api",
            "Microsoft.EntityFrameworkCore",
            "Dapper",
            "Microsoft.AspNetCore",
            "StackExchange.Redis",
            "RabbitMQ.Client",
            "Npgsql",
        ];

        var result = Types.InAssembly(ApplicationAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbiddenNamespaces)
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            $"Inventory.Application must not depend on Infrastructure, Api, or infrastructure frameworks. Violating types: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Domain_Events_Should_Be_Sealed()
    {
        var result = Types.InAssembly(DomainAssembly)
            .That()
            .ImplementInterface(typeof(IDomainEvent))
            .Should()
            .BeSealed()
            .GetResult();

        result.IsSuccessful.Should().BeTrue();
    }

    [Fact]
    public void Domain_Exceptions_Should_Be_Sealed_Except_Base()
    {
        var result = Types.InAssembly(DomainAssembly)
            .That()
            .Inherit(typeof(DomainException))
            .Should()
            .BeSealed()
            .GetResult();

        result.IsSuccessful.Should().BeTrue();
    }
}
