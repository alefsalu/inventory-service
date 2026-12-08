using System.Text;
using Inventory.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Inventory.Infrastructure.Messaging;

public sealed class RabbitMqEventPublisher : IRabbitMqEventPublisher, IDisposable
{
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(5);

    private readonly RabbitMqOptions _options;
    private readonly ILogger<RabbitMqEventPublisher> _logger;
    private readonly object _syncRoot = new();

    private IConnection? _connection;
    private IModel? _channel;
    private bool _disposed;

    public RabbitMqEventPublisher(RabbitMqOptions options, ILogger<RabbitMqEventPublisher> logger)
    {
        _options = options;
        _logger = logger;
    }

    public Task PublishAsync(OutboxMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();

        var body = Encoding.UTF8.GetBytes(message.Payload);

        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            try
            {
                var channel = EnsureChannelLocked();
                var properties = channel.CreateBasicProperties();
                properties.DeliveryMode = 2;
                properties.ContentType = "application/json";
                properties.MessageId = message.Id.ToString();
                properties.Type = message.EventType;
                properties.Timestamp = new AmqpTimestamp(message.OccurredAt.ToUnixTimeSeconds());
                properties.Headers = new Dictionary<string, object>
                {
                    ["X-Correlation-Id"] = message.CorrelationId,
                };

                channel.BasicPublish(
                    exchange: _options.ExchangeName,
                    routingKey: message.EventType,
                    mandatory: false,
                    basicProperties: properties,
                    body: body);

                channel.WaitForConfirmsOrDie(ConfirmTimeout);
            }
            catch
            {
                ResetConnectionLocked();
                throw;
            }
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ResetConnectionLocked();
        }
    }

    private IModel EnsureChannelLocked()
    {
        if (_connection is { IsOpen: true } && _channel is { IsOpen: true })
        {
            return _channel;
        }

        ResetConnectionLocked();

        var factory = new ConnectionFactory
        {
            HostName = _options.Host,
            Port = _options.Port,
            UserName = _options.Username,
            Password = _options.Password,
            VirtualHost = _options.VirtualHost,
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
            RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
        };

        _connection = factory.CreateConnection("inventory-service-outbox-publisher");
        _channel = _connection.CreateModel();
        _channel.ExchangeDeclare(
            exchange: _options.ExchangeName,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null);
        _channel.ConfirmSelect();

        _logger.LogInformation(
            "Connected to RabbitMQ at {Host}:{Port} and declared topic exchange {Exchange}.",
            _options.Host,
            _options.Port,
            _options.ExchangeName);

        return _channel;
    }

    private void ResetConnectionLocked()
    {
        try
        {
            _channel?.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignoring error while disposing RabbitMQ channel.");
        }
        finally
        {
            _channel = null;
        }

        try
        {
            _connection?.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignoring error while disposing RabbitMQ connection.");
        }
        finally
        {
            _connection = null;
        }
    }
}
