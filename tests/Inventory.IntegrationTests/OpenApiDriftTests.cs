using System.Net;
using FluentAssertions;
using Inventory.IntegrationTests.Infrastructure;
using Xunit;

namespace Inventory.IntegrationTests;

[Collection(InventoryApiFixture.CollectionName)]
public sealed class OpenApiDriftTests
{
    private readonly InventoryApiFixture _fixture;

    public OpenApiDriftTests(InventoryApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task LiveSwaggerYaml_ShouldMatchCommittedOpenApiSpec()
    {
        using var client = _fixture.CreateClient();
        using var response = await client.GetAsync("/swagger/v1/swagger.yaml");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var liveYaml = NormalizeLineEndings(await response.Content.ReadAsStringAsync());

        var repoRoot = FindRepositoryRoot();
        var committedSpecPath = Path.Combine(repoRoot, "openapi", "openapi.yaml");
        File.Exists(committedSpecPath).Should().BeTrue($"Committed OpenAPI spec must exist at {committedSpecPath}");

        var committedYaml = NormalizeLineEndings(await File.ReadAllTextAsync(committedSpecPath));

        liveYaml.Should().Be(committedYaml, "committed openapi/openapi.yaml has drifted from the live API OpenAPI document");
    }

    private static string NormalizeLineEndings(string content) =>
        content.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "InventoryService.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate InventoryService.sln from test execution directory.");
    }
}
