using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Inventory.Api.Contracts;
using Inventory.Application.Contracts;
using Inventory.IntegrationTests.Infrastructure;
using Xunit;

namespace Inventory.IntegrationTests;

[Collection(InventoryApiFixture.CollectionName)]
public sealed class ItemsIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly InventoryApiFixture _fixture;

    public ItemsIntegrationTests(InventoryApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task HealthAndMetricsEndpoints_ShouldReturn200WithExpectedFormats()
    {
        using var client = _fixture.CreateClient();

        using var liveResponse = await client.GetAsync("/health/live");
        liveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var liveBody = await liveResponse.Content.ReadAsStringAsync();
        liveBody.Should().Contain("live");

        using var readyResponse = await client.GetAsync("/health/ready");
        readyResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var readyBody = await readyResponse.Content.ReadAsStringAsync();
        readyBody.Should().Contain("postgres").And.Contain("redis").And.Contain("rabbitmq");

        using var metricsResponse = await client.GetAsync("/metrics");
        metricsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        metricsResponse.Content.Headers.ContentType?.MediaType.Should().Be("text/plain");
        var metricsBody = await metricsResponse.Content.ReadAsStringAsync();
        metricsBody.Should().Contain("# HELP");
    }

    [Fact]
    public async Task Responses_ShouldIncludeOwaspSecurityHeadersAndCorrelationId()
    {
        using var client = _fixture.CreateClient();

        // Generated correlation ID when omitted.
        using var generatedResponse = await client.GetAsync("/health/live");
        generatedResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        AssertOwaspHeaders(generatedResponse);
        generatedResponse.Headers.TryGetValues("X-Correlation-Id", out var generatedValues).Should().BeTrue();
        Guid.TryParse(generatedValues!.Single(), out _).Should().BeTrue();

        // Echoed correlation ID when valid UUID is sent.
        var expectedCorrelationId = Guid.NewGuid().ToString("D");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("X-Correlation-Id", expectedCorrelationId);

        using var echoedResponse = await client.SendAsync(request);
        echoedResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        AssertOwaspHeaders(echoedResponse);
        echoedResponse.Headers.GetValues("X-Correlation-Id").Single().Should().Be(expectedCorrelationId);
    }

    [Fact]
    public async Task AuthenticationAndRbac_ShouldEnforceUnauthorizedAndForbiddenWithProblemDetails()
    {
        var userId = Guid.NewGuid();
        var payload = new CreateItemRequest
        {
            Sku = UniqueSku("AUTH"),
            Name = "Auth Test Item",
            InitialQuantity = 10,
            ReorderThreshold = 2,
        };

        // Unauthenticated -> 401 UNAUTHORIZED
        using (var anonymousClient = _fixture.CreateClient())
        {
            using var response = await anonymousClient.PostAsJsonAsync("/api/v1/items", payload);
            await AssertProblemDetailsAsync(response, HttpStatusCode.Unauthorized, "UNAUTHORIZED");
        }

        // Invalid JWT variants -> 401 UNAUTHORIZED
        var badTokens = new[]
        {
            _fixture.Tokens.CreateExpiredToken(userId, "ADMIN"),
            _fixture.Tokens.CreateWrongIssuerToken(userId, "ADMIN"),
            _fixture.Tokens.CreateWrongAudienceToken(userId, "ADMIN"),
            _fixture.Tokens.CreateInvalidSignatureToken(userId, "ADMIN"),
        };

        foreach (var badToken in badTokens)
        {
            using var badClient = _fixture.CreateClientWithToken(badToken);
            using var response = await badClient.PostAsJsonAsync("/api/v1/items", payload);
            await AssertProblemDetailsAsync(response, HttpStatusCode.Unauthorized, "UNAUTHORIZED");
        }

        // USER role -> 403 FORBIDDEN on admin endpoint
        using (var userClient = _fixture.CreateAuthenticatedClient(userId, "USER"))
        {
            using var response = await userClient.PostAsJsonAsync("/api/v1/items", payload);
            await AssertProblemDetailsAsync(response, HttpStatusCode.Forbidden, "FORBIDDEN");
        }
    }

    [Fact]
    public async Task CreateItem_ShouldNormalizeSkuAndRejectDuplicatesAndInvalidPayloads()
    {
        using var adminClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "ADMIN");
        var normalizedSku = UniqueSku("CREATE");

        var createRequest = new CreateItemRequest
        {
            Sku = $"  {normalizedSku.ToLowerInvariant()}  ",
            Name = "Mechanical Keyboard",
            InitialQuantity = 25,
            ReorderThreshold = 5,
        };

        using var createResponse = await adminClient.PostAsJsonAsync("/api/v1/items", createRequest);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        AssertOwaspHeaders(createResponse);

        var created = await createResponse.Content.ReadFromJsonAsync<InventoryItemDto>(JsonOptions);
        created.Should().NotBeNull();
        created!.Sku.Should().Be(normalizedSku);
        created.Name.Should().Be("Mechanical Keyboard");
        created.AvailableQuantity.Should().Be(25);
        created.ReservedQuantity.Should().Be(0);
        created.TotalQuantity.Should().Be(25);
        created.ReorderThreshold.Should().Be(5);

        // Duplicate SKU -> 409 SKU_ALREADY_EXISTS
        using var duplicateResponse = await adminClient.PostAsJsonAsync("/api/v1/items", createRequest);
        await AssertProblemDetailsAsync(duplicateResponse, HttpStatusCode.Conflict, "SKU_ALREADY_EXISTS");

        // Invalid payload -> 400 VALIDATION_ERROR
        var invalidRequest = new CreateItemRequest
        {
            Sku = "invalid sku!",
            Name = "Bad Item",
            InitialQuantity = -5,
            ReorderThreshold = 0,
        };

        using var invalidResponse = await adminClient.PostAsJsonAsync("/api/v1/items", invalidRequest);
        var problem = await AssertProblemDetailsAsync(invalidResponse, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        problem.Errors.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task ItemsLifecycle_GetListRestockAdjustAndMovements_ShouldWorkEndToEnd()
    {
        using var adminClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "ADMIN");
        using var userClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "USER");

        var sku = UniqueSku("LIFE");

        using var createResponse = await adminClient.PostAsJsonAsync("/api/v1/items", new CreateItemRequest
        {
            Sku = sku,
            Name = "Ergonomic Mouse",
            InitialQuantity = 10,
            ReorderThreshold = 3,
        });
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        // GET /api/v1/items/{sku} as USER
        using var getResponse = await userClient.GetAsync($"/api/v1/items/{sku}");
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var fetched = await getResponse.Content.ReadFromJsonAsync<InventoryItemDto>(JsonOptions);
        fetched.Should().NotBeNull();
        fetched!.Sku.Should().Be(sku);
        fetched.AvailableQuantity.Should().Be(10);

        // GET non-existent SKU -> 404 ITEM_NOT_FOUND
        using var notFoundResponse = await userClient.GetAsync($"/api/v1/items/{UniqueSku("MISSING")}");
        await AssertProblemDetailsAsync(notFoundResponse, HttpStatusCode.NotFound, "ITEM_NOT_FOUND");

        // GET /api/v1/items?page=0&size=10&sku=...
        using var listResponse = await userClient.GetAsync($"/api/v1/items?page=0&size=10&sku={sku}");
        listResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var paged = await listResponse.Content.ReadFromJsonAsync<PagedResult<InventoryItemDto>>(JsonOptions);
        paged.Should().NotBeNull();
        paged!.Content.Should().ContainSingle(i => i.Sku == sku);
        paged.TotalElements.Should().Be(1);

        // POST /api/v1/items/{sku}/restock as USER -> 403 FORBIDDEN
        using (var forbiddenRestock = CreateJsonPost(
            $"/api/v1/items/{sku}/restock",
            new RestockItemRequest { Quantity = 5, Reason = "Should fail" },
            Guid.NewGuid().ToString("D")))
        {
            using var forbiddenResponse = await userClient.SendAsync(forbiddenRestock);
            await AssertProblemDetailsAsync(forbiddenResponse, HttpStatusCode.Forbidden, "FORBIDDEN");
        }

        // POST /api/v1/items/{sku}/restock as ADMIN -> 200 OK (+5 -> 15)
        using (var restockReq = CreateJsonPost(
            $"/api/v1/items/{sku}/restock",
            new RestockItemRequest { Quantity = 5, Reason = "Supplier shipment" },
            Guid.NewGuid().ToString("D")))
        {
            using var restockResponse = await adminClient.SendAsync(restockReq);
            restockResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var restocked = await restockResponse.Content.ReadFromJsonAsync<InventoryItemDto>(JsonOptions);
            restocked!.AvailableQuantity.Should().Be(15);
            restocked.TotalQuantity.Should().Be(15);
        }

        // POST /api/v1/items/{sku}/adjust as ADMIN -> 200 OK (-4 -> 11)
        using (var adjustReq = CreateJsonPost(
            $"/api/v1/items/{sku}/adjust",
            new AdjustStockRequest { Delta = -4, Reason = "Cycle count shrinkage" },
            Guid.NewGuid().ToString("D")))
        {
            using var adjustResponse = await adminClient.SendAsync(adjustReq);
            adjustResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            var adjusted = await adjustResponse.Content.ReadFromJsonAsync<InventoryItemDto>(JsonOptions);
            adjusted!.AvailableQuantity.Should().Be(11);
        }

        // POST /api/v1/items/{sku}/adjust with delta 0 -> 400 VALIDATION_ERROR
        using (var zeroDeltaReq = CreateJsonPost(
            $"/api/v1/items/{sku}/adjust",
            new AdjustStockRequest { Delta = 0, Reason = "Invalid delta" },
            Guid.NewGuid().ToString("D")))
        {
            using var zeroDeltaResponse = await adminClient.SendAsync(zeroDeltaReq);
            await AssertProblemDetailsAsync(zeroDeltaResponse, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        }

        // POST /api/v1/items/{sku}/adjust driving stock below 0 -> 422 INSUFFICIENT_STOCK
        using (var overNegativeReq = CreateJsonPost(
            $"/api/v1/items/{sku}/adjust",
            new AdjustStockRequest { Delta = -100, Reason = "Too much shrinkage" },
            Guid.NewGuid().ToString("D")))
        {
            using var overNegativeResponse = await adminClient.SendAsync(overNegativeReq);
            await AssertProblemDetailsAsync(overNegativeResponse, HttpStatusCode.UnprocessableEntity, "INSUFFICIENT_STOCK");
        }

        // GET /api/v1/items/{sku}/movements -> INITIAL_STOCK, RESTOCK, ADJUSTMENT
        using var movementsResponse = await userClient.GetAsync($"/api/v1/items/{sku}/movements?page=0&size=20");
        movementsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var movements = await movementsResponse.Content.ReadFromJsonAsync<PagedResult<StockMovementDto>>(JsonOptions);
        movements.Should().NotBeNull();
        movements!.TotalElements.Should().Be(3);
        movements.Content.Select(m => m.Type).Should().BeEquivalentTo(["INITIAL_STOCK", "RESTOCK", "ADJUSTMENT"]);
    }

    private static string UniqueSku(string prefix) =>
        $"{prefix}-{Guid.NewGuid():N}"[..20].ToUpperInvariant();

    private static HttpRequestMessage CreateJsonPost<T>(string url, T body, string idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return request;
    }

    private static void AssertOwaspHeaders(HttpResponseMessage response)
    {
        response.Headers.GetValues("X-Content-Type-Options").Single().Should().Be("nosniff");
        response.Headers.GetValues("X-Frame-Options").Single().Should().Be("DENY");
        response.Headers.GetValues("Referrer-Policy").Single().Should().Be("no-referrer");
        response.Headers.GetValues("Content-Security-Policy").Single().Should().Be("default-src 'none'");
    }

    private static async Task<ApiProblemDetails> AssertProblemDetailsAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        response.StatusCode.Should().Be(expectedStatus);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<ApiProblemDetails>(JsonOptions);
        problem.Should().NotBeNull();
        problem!.Status.Should().Be((int)expectedStatus);
        problem.Code.Should().Be(expectedCode);
        return problem;
    }
}
