namespace Inventory.Infrastructure.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string Host { get; set; } = "localhost";

    public int Port { get; set; } = 5672;

    public string Username { get; set; } = "inventory";

    public string Password { get; set; } = "inventory_dev_pass";

    public string VirtualHost { get; set; } = "/";

    public string ExchangeName { get; set; } = "inventory.events";
}
