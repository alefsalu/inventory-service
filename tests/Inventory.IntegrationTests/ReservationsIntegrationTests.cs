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
public sealed class ReservationsIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly InventoryApiFixture _fixture;

    public ReservationsIntegrationTests(InventoryApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ReserveConfirmAndInvalidTransition_ShouldUpdateStockAndRejectDoubleTransition()
    {
        using var adminClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "ADMIN");
        var userId = Guid.NewGuid();
        using var userClient = _fixture.CreateAuthenticatedClient(userId, "USER");

        var sku = await CreateItemAsync(adminClient, initialQuantity: 10);

        // Reserve 4 units
        var orderId = Guid.NewGuid();
        using var reserveReq = CreateJsonPost(
            "/api/v1/reservations",
            new CreateReservationRequest { Sku = sku, OrderId = orderId, Quantity = 4, TtlSeconds = 300 },
            Guid.NewGuid().ToString("D"));

        using var reserveResponse = await userClient.SendAsync(reserveReq);
        reserveResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var reservation = await reserveResponse.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions);
        reservation.Should().NotBeNull();
        reservation!.Status.Should().Be("PENDING");
        reservation.Quantity.Should().Be(4);
        reservation.UserId.Should().Be(userId);

        var itemAfterReserve = await GetItemAsync(userClient, sku);
        itemAfterReserve.AvailableQuantity.Should().Be(6);
        itemAfterReserve.ReservedQuantity.Should().Be(4);
        itemAfterReserve.TotalQuantity.Should().Be(10);

        // Confirm reservation
        using var confirmReq = CreateEmptyPost(
            $"/api/v1/reservations/{reservation.Id}/confirm",
            Guid.NewGuid().ToString("D"));

        using var confirmResponse = await userClient.SendAsync(confirmReq);
        confirmResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var confirmed = await confirmResponse.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions);
        confirmed!.Status.Should().Be("CONFIRMED");

        var itemAfterConfirm = await GetItemAsync(userClient, sku);
        itemAfterConfirm.AvailableQuantity.Should().Be(6);
        itemAfterConfirm.ReservedQuantity.Should().Be(0);
        itemAfterConfirm.TotalQuantity.Should().Be(6);

        // Attempt to release an already confirmed reservation -> 422 INVALID_RESERVATION_STATE
        using var releaseAfterConfirmReq = CreateJsonPost(
            $"/api/v1/reservations/{reservation.Id}/release",
            new ReleaseReservationRequest { Reason = "Too late" },
            Guid.NewGuid().ToString("D"));

        using var invalidTransitionResponse = await userClient.SendAsync(releaseAfterConfirmReq);
        await AssertProblemDetailsAsync(
            invalidTransitionResponse,
            HttpStatusCode.UnprocessableEntity,
            "INVALID_RESERVATION_STATE");
    }

    [Fact]
    public async Task ReserveReleaseAndInsufficientStock_ShouldRestoreStockAndRejectOverReserve()
    {
        using var adminClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "ADMIN");
        using var userClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "USER");

        var sku = await CreateItemAsync(adminClient, initialQuantity: 5);

        // Over-reserve -> 422 INSUFFICIENT_STOCK
        using (var overReq = CreateJsonPost(
            "/api/v1/reservations",
            new CreateReservationRequest { Sku = sku, OrderId = Guid.NewGuid(), Quantity = 6, TtlSeconds = 300 },
            Guid.NewGuid().ToString("D")))
        {
            using var overResponse = await userClient.SendAsync(overReq);
            await AssertProblemDetailsAsync(overResponse, HttpStatusCode.UnprocessableEntity, "INSUFFICIENT_STOCK");
        }

        // Reserve 3 units
        using var reserveReq = CreateJsonPost(
            "/api/v1/reservations",
            new CreateReservationRequest { Sku = sku, OrderId = Guid.NewGuid(), Quantity = 3, TtlSeconds = 300 },
            Guid.NewGuid().ToString("D"));

        using var reserveResponse = await userClient.SendAsync(reserveReq);
        reserveResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var reservation = (await reserveResponse.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions))!;

        // Release reservation
        using var releaseReq = CreateJsonPost(
            $"/api/v1/reservations/{reservation.Id}/release",
            new ReleaseReservationRequest { Reason = "Customer cancelled" },
            Guid.NewGuid().ToString("D"));

        using var releaseResponse = await userClient.SendAsync(releaseReq);
        releaseResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var released = (await releaseResponse.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions))!;
        released.Status.Should().Be("RELEASED");

        var itemAfterRelease = await GetItemAsync(userClient, sku);
        itemAfterRelease.AvailableQuantity.Should().Be(5);
        itemAfterRelease.ReservedQuantity.Should().Be(0);

        // Confirming a released reservation -> 422 INVALID_RESERVATION_STATE
        using var confirmReleasedReq = CreateEmptyPost(
            $"/api/v1/reservations/{reservation.Id}/confirm",
            Guid.NewGuid().ToString("D"));

        using var confirmReleasedResponse = await userClient.SendAsync(confirmReleasedReq);
        await AssertProblemDetailsAsync(
            confirmReleasedResponse,
            HttpStatusCode.UnprocessableEntity,
            "INVALID_RESERVATION_STATE");
    }

    [Fact]
    public async Task Idempotency_ShouldValidateKeyReplaySamePayloadRejectMismatchAndIsolateUsers()
    {
        using var adminClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "ADMIN");
        var userAId = Guid.NewGuid();
        var userBId = Guid.NewGuid();
        using var userAClient = _fixture.CreateAuthenticatedClient(userAId, "USER");
        using var userBClient = _fixture.CreateAuthenticatedClient(userBId, "USER");

        var sku = await CreateItemAsync(adminClient, initialQuantity: 20);
        var body = new CreateReservationRequest
        {
            Sku = sku,
            OrderId = Guid.NewGuid(),
            Quantity = 2,
            TtlSeconds = 300,
        };

        // Missing Idempotency-Key -> 400 VALIDATION_ERROR
        using (var missingKeyResponse = await userAClient.PostAsJsonAsync("/api/v1/reservations", body))
        {
            await AssertProblemDetailsAsync(missingKeyResponse, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        }

        // Invalid (non-UUID) Idempotency-Key -> 400 VALIDATION_ERROR
        using (var invalidKeyReq = CreateJsonPost("/api/v1/reservations", body, "not-a-uuid"))
        {
            using var invalidKeyResponse = await userAClient.SendAsync(invalidKeyReq);
            await AssertProblemDetailsAsync(invalidKeyResponse, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        }

        var sharedKey = Guid.NewGuid().ToString("D");

        // First call by User A -> 201 Created (not replayed)
        ReservationDto firstReservation;
        using (var firstReq = CreateJsonPost("/api/v1/reservations", body, sharedKey))
        {
            using var firstResponse = await userAClient.SendAsync(firstReq);
            firstResponse.StatusCode.Should().Be(HttpStatusCode.Created);
            firstResponse.Headers.Contains("Idempotent-Replayed").Should().BeFalse();
            firstReservation = (await firstResponse.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions))!;
        }

        // Replay by User A with same key + same body -> 201 + Idempotent-Replayed: true + same reservation ID
        using (var replayReq = CreateJsonPost("/api/v1/reservations", body, sharedKey))
        {
            using var replayResponse = await userAClient.SendAsync(replayReq);
            replayResponse.StatusCode.Should().Be(HttpStatusCode.Created);
            replayResponse.Headers.GetValues("Idempotent-Replayed").Single().Should().Be("true");
            var replayed = (await replayResponse.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions))!;
            replayed.Id.Should().Be(firstReservation.Id);
        }

        // Stock must only have been deducted once (20 - 2 = 18)
        var itemAfterReplay = await GetItemAsync(userAClient, sku);
        itemAfterReplay.AvailableQuantity.Should().Be(18);
        itemAfterReplay.ReservedQuantity.Should().Be(2);

        // Same key + different body by User A -> 422 IDEMPOTENCY_KEY_REUSED
        var differentBody = body with { Quantity = 5 };
        using (var mismatchReq = CreateJsonPost("/api/v1/reservations", differentBody, sharedKey))
        {
            using var mismatchResponse = await userAClient.SendAsync(mismatchReq);
            await AssertProblemDetailsAsync(
                mismatchResponse,
                HttpStatusCode.UnprocessableEntity,
                "IDEMPOTENCY_KEY_REUSED");
        }

        // User B reusing User A's key MUST NOT replay User A's response
        using (var userBReq = CreateJsonPost("/api/v1/reservations", body, sharedKey))
        {
            using var userBResponse = await userBClient.SendAsync(userBReq);
            userBResponse.StatusCode.Should().Be(HttpStatusCode.Created);
            userBResponse.Headers.Contains("Idempotent-Replayed").Should().BeFalse();
            var userBReservation = (await userBResponse.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions))!;
            userBReservation.Id.Should().NotBe(firstReservation.Id);
            userBReservation.UserId.Should().Be(userBId);
        }
    }

    [Fact]
    public async Task IdorProtection_ShouldForbidOtherUserAndAllowAdmin()
    {
        using var adminClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "ADMIN");
        using var userAClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "USER");
        using var userBClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "USER");

        var sku = await CreateItemAsync(adminClient, initialQuantity: 10);

        using var reserveReq = CreateJsonPost(
            "/api/v1/reservations",
            new CreateReservationRequest { Sku = sku, OrderId = Guid.NewGuid(), Quantity = 2, TtlSeconds = 300 },
            Guid.NewGuid().ToString("D"));

        using var reserveResponse = await userAClient.SendAsync(reserveReq);
        reserveResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var reservation = (await reserveResponse.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions))!;

        // User B GET -> 403 FORBIDDEN
        using (var getB = await userBClient.GetAsync($"/api/v1/reservations/{reservation.Id}"))
        {
            await AssertProblemDetailsAsync(getB, HttpStatusCode.Forbidden, "FORBIDDEN");
        }

        // User B POST /confirm -> 403 FORBIDDEN
        using (var confirmBReq = CreateEmptyPost($"/api/v1/reservations/{reservation.Id}/confirm", Guid.NewGuid().ToString("D")))
        {
            using var confirmB = await userBClient.SendAsync(confirmBReq);
            await AssertProblemDetailsAsync(confirmB, HttpStatusCode.Forbidden, "FORBIDDEN");
        }

        // User B POST /release -> 403 FORBIDDEN
        using (var releaseBReq = CreateJsonPost(
            $"/api/v1/reservations/{reservation.Id}/release",
            new ReleaseReservationRequest { Reason = "IDOR attempt" },
            Guid.NewGuid().ToString("D")))
        {
            using var releaseB = await userBClient.SendAsync(releaseBReq);
            await AssertProblemDetailsAsync(releaseB, HttpStatusCode.Forbidden, "FORBIDDEN");
        }

        // ADMIN GET -> 200 OK
        using (var getAdmin = await adminClient.GetAsync($"/api/v1/reservations/{reservation.Id}"))
        {
            getAdmin.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // ADMIN POST /release -> 200 OK
        using (var releaseAdminReq = CreateJsonPost(
            $"/api/v1/reservations/{reservation.Id}/release",
            new ReleaseReservationRequest { Reason = "Admin override" },
            Guid.NewGuid().ToString("D")))
        {
            using var releaseAdmin = await adminClient.SendAsync(releaseAdminReq);
            releaseAdmin.StatusCode.Should().Be(HttpStatusCode.OK);
            var released = (await releaseAdmin.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions))!;
            released.Status.Should().Be("RELEASED");
        }
    }

    [Fact]
    public async Task ConcurrentBurst_ShouldNeverOversellAndReturnZero5xx()
    {
        const int stock = 5;
        const int parallelRequests = 20;

        using var adminClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "ADMIN");
        var sku = await CreateItemAsync(adminClient, initialQuantity: stock);

        var tasks = Enumerable.Range(0, parallelRequests).Select(async _ =>
        {
            using var client = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "USER");
            using var req = CreateJsonPost(
                "/api/v1/reservations",
                new CreateReservationRequest
                {
                    Sku = sku,
                    OrderId = Guid.NewGuid(),
                    Quantity = 1,
                    TtlSeconds = 300,
                },
                Guid.NewGuid().ToString("D"));

            using var response = await client.SendAsync(req);
            return response.StatusCode;
        });

        var statuses = await Task.WhenAll(tasks);

        statuses.Should().NotContain(s => (int)s >= 500);

        var createdCount = statuses.Count(s => s == HttpStatusCode.Created);
        createdCount.Should().BeInRange(1, stock);

        var nonCreatedStatuses = statuses.Where(s => s != HttpStatusCode.Created).ToList();
        nonCreatedStatuses.Should().OnlyContain(
            s => s == HttpStatusCode.Conflict || s == HttpStatusCode.UnprocessableEntity);

        var item = await GetItemAsync(adminClient, sku);
        item.AvailableQuantity.Should().BeGreaterThanOrEqualTo(0);
        item.ReservedQuantity.Should().Be(createdCount);
        (item.AvailableQuantity + item.ReservedQuantity).Should().Be(stock);
        item.TotalQuantity.Should().Be(stock);
    }

    private static async Task<string> CreateItemAsync(HttpClient adminClient, int initialQuantity)
    {
        var sku = $"RES-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        using var response = await adminClient.PostAsJsonAsync("/api/v1/items", new CreateItemRequest
        {
            Sku = sku,
            Name = $"Item {sku}",
            InitialQuantity = initialQuantity,
            ReorderThreshold = 1,
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return sku;
    }

    private static async Task<InventoryItemDto> GetItemAsync(HttpClient client, string sku)
    {
        using var response = await client.GetAsync($"/api/v1/items/{sku}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<InventoryItemDto>(JsonOptions))!;
    }

    private static HttpRequestMessage CreateJsonPost<T>(string url, T body, string idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return request;
    }

    private static HttpRequestMessage CreateEmptyPost(string url, string idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return request;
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
