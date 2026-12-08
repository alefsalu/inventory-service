using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Inventory.Api.Contracts;
using Inventory.Application.Contracts;
using Inventory.Domain.Events;
using Inventory.IntegrationTests.Infrastructure;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Xunit;

namespace Inventory.IntegrationTests;

[Collection(InventoryApiFixture.CollectionName)]
public sealed class OutboxAndExpirationIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly InventoryApiFixture _fixture;

    public OutboxAndExpirationIntegrationTests(InventoryApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task OutboxRelayWorker_ShouldPublishItemAndReservationEventsToRabbitMq()
    {
        var factory = new ConnectionFactory
        {
            HostName = _fixture.RabbitMqHost,
            Port = _fixture.RabbitMqPort,
            UserName = _fixture.RabbitMqUsername,
            Password = _fixture.RabbitMqPassword,
            VirtualHost = "/",
        };

        using var connection = factory.CreateConnection("integration-test-consumer");
        using var channel = connection.CreateModel();

        channel.ExchangeDeclare(
            exchange: _fixture.RabbitMqExchangeName,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false);

        var queueName = channel.QueueDeclare(
            queue: string.Empty,
            durable: false,
            exclusive: true,
            autoDelete: true).QueueName;

        channel.QueueBind(
            queue: queueName,
            exchange: _fixture.RabbitMqExchangeName,
            routingKey: "inventory.#");

        var receivedEnvelopes = new ConcurrentQueue<OutboxEnvelopeDto>();
        var consumer = new EventingBasicConsumer(channel);
        consumer.Received += (_, ea) =>
        {
            var json = Encoding.UTF8.GetString(ea.Body.ToArray());
            var envelope = JsonSerializer.Deserialize<OutboxEnvelopeDto>(json, JsonOptions);
            if (envelope is not null)
            {
                receivedEnvelopes.Enqueue(envelope);
            }
        };

        channel.BasicConsume(queue: queueName, autoAck: true, consumer: consumer);

        using var adminClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "ADMIN");
        using var userClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "USER");

        var sku = $"OUT-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var createCorrelationId = Guid.NewGuid().ToString("D");

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/items")
        {
            Content = JsonContent.Create(new CreateItemRequest
            {
                Sku = sku,
                Name = "Outbox Test Item",
                InitialQuantity = 15,
                ReorderThreshold = 2,
            }),
        };
        createReq.Headers.Add("X-Correlation-Id", createCorrelationId);

        using var createResponse = await adminClient.SendAsync(createReq);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var item = (await createResponse.Content.ReadFromJsonAsync<InventoryItemDto>(JsonOptions))!;

        var reserveCorrelationId = Guid.NewGuid().ToString("D");
        using var reserveReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/reservations")
        {
            Content = JsonContent.Create(new CreateReservationRequest
            {
                Sku = sku,
                OrderId = Guid.NewGuid(),
                Quantity = 3,
                TtlSeconds = 300,
            }),
        };
        reserveReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        reserveReq.Headers.Add("X-Correlation-Id", reserveCorrelationId);

        using var reserveResponse = await userClient.SendAsync(reserveReq);
        reserveResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var reservation = (await reserveResponse.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions))!;

        OutboxEnvelopeDto? itemCreatedEvent = null;
        OutboxEnvelopeDto? reservationCreatedEvent = null;

        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline && (itemCreatedEvent is null || reservationCreatedEvent is null))
        {
            while (receivedEnvelopes.TryDequeue(out var envelope))
            {
                if (envelope.EventType == InventoryEventTypes.ItemCreated && envelope.AggregateId == item.Id)
                {
                    itemCreatedEvent = envelope;
                }
                else if (envelope.EventType == InventoryEventTypes.ReservationCreated && envelope.AggregateId == item.Id)
                {
                    reservationCreatedEvent = envelope;
                }
            }

            if (itemCreatedEvent is null || reservationCreatedEvent is null)
            {
                await Task.Delay(150);
            }
        }

        itemCreatedEvent.Should().NotBeNull("OutboxRelayWorker should publish inventory.item.created.v1");
        itemCreatedEvent!.AggregateType.Should().Be("InventoryItem");
        itemCreatedEvent.CorrelationId.Should().Be(createCorrelationId);
        itemCreatedEvent.EventId.Should().NotBeEmpty();
        itemCreatedEvent.Payload.GetProperty("sku").GetString().Should().Be(sku);

        reservationCreatedEvent.Should().NotBeNull("OutboxRelayWorker should publish inventory.reservation.created.v1");
        reservationCreatedEvent!.AggregateType.Should().Be("InventoryItem");
        reservationCreatedEvent.CorrelationId.Should().Be(reserveCorrelationId);
        reservationCreatedEvent.EventId.Should().NotBeEmpty();
        reservationCreatedEvent.Payload.GetProperty("reservationId").GetGuid().Should().Be(reservation.Id);
    }

    [Fact]
    public async Task ReservationExpirationWorker_ShouldExpireShortTtlReservationAndRestoreStock()
    {
        using var adminClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "ADMIN");
        using var userClient = _fixture.CreateAuthenticatedClient(Guid.NewGuid(), "USER");

        var sku = $"EXP-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        using var createResponse = await adminClient.PostAsJsonAsync("/api/v1/items", new CreateItemRequest
        {
            Sku = sku,
            Name = "Expiration Test Item",
            InitialQuantity = 10,
            ReorderThreshold = 2,
        });
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        using var reserveReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/reservations")
        {
            Content = JsonContent.Create(new CreateReservationRequest
            {
                Sku = sku,
                OrderId = Guid.NewGuid(),
                Quantity = 3,
                TtlSeconds = 5,
            }),
        };
        reserveReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));

        using var reserveResponse = await userClient.SendAsync(reserveReq);
        reserveResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var reservation = (await reserveResponse.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions))!;
        reservation.Status.Should().Be("PENDING");

        // Poll up to 12 seconds until ReservationExpirationWorker transitions status to EXPIRED.
        ReservationDto? latest = reservation;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(12);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var getRes = await userClient.GetAsync($"/api/v1/reservations/{reservation.Id}");
            getRes.StatusCode.Should().Be(HttpStatusCode.OK);
            latest = await getRes.Content.ReadFromJsonAsync<ReservationDto>(JsonOptions);
            if (latest?.Status == "EXPIRED")
            {
                break;
            }

            await Task.Delay(500);
        }

        latest.Should().NotBeNull();
        latest!.Status.Should().Be("EXPIRED");

        // Stock should be fully restored.
        using var itemResponse = await userClient.GetAsync($"/api/v1/items/{sku}");
        itemResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var item = (await itemResponse.Content.ReadFromJsonAsync<InventoryItemDto>(JsonOptions))!;
        item.AvailableQuantity.Should().Be(10);
        item.ReservedQuantity.Should().Be(0);

        // EXPIRE movement should be recorded in the ledger.
        using var movementsResponse = await userClient.GetAsync($"/api/v1/items/{sku}/movements?page=0&size=20");
        movementsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var movements = (await movementsResponse.Content.ReadFromJsonAsync<PagedResult<StockMovementDto>>(JsonOptions))!;
        movements.Content.Should().Contain(m =>
            m.Type == "EXPIRE" && m.ReferenceId == reservation.Id.ToString("D"));
    }

    private sealed record OutboxEnvelopeDto(
        Guid EventId,
        string EventType,
        DateTimeOffset OccurredAt,
        string AggregateType,
        Guid AggregateId,
        string CorrelationId,
        JsonElement Payload);
}
