using Microsoft.Extensions.Logging;
using Npgsql;

namespace Inventory.Infrastructure.Persistence;

public sealed class DatabaseInitializer
{
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS inventory_items (
            id UUID PRIMARY KEY,
            sku VARCHAR(64) NOT NULL,
            name VARCHAR(120) NOT NULL,
            available_quantity INTEGER NOT NULL CHECK (available_quantity >= 0),
            reserved_quantity INTEGER NOT NULL CHECK (reserved_quantity >= 0),
            reorder_threshold INTEGER NOT NULL CHECK (reorder_threshold >= 0),
            version INTEGER NOT NULL,
            created_at TIMESTAMPTZ NOT NULL,
            updated_at TIMESTAMPTZ NOT NULL
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ux_inventory_items_sku
            ON inventory_items (sku);

        CREATE TABLE IF NOT EXISTS reservations (
            id UUID PRIMARY KEY,
            inventory_item_id UUID NOT NULL REFERENCES inventory_items(id) ON DELETE RESTRICT,
            sku VARCHAR(64) NOT NULL,
            order_id UUID NOT NULL,
            user_id UUID NOT NULL,
            quantity INTEGER NOT NULL CHECK (quantity > 0),
            status VARCHAR(32) NOT NULL,
            expires_at TIMESTAMPTZ NOT NULL,
            created_at TIMESTAMPTZ NOT NULL,
            updated_at TIMESTAMPTZ NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_reservations_status_expires_at
            ON reservations (status, expires_at);

        CREATE INDEX IF NOT EXISTS ix_reservations_inventory_item_id
            ON reservations (inventory_item_id);

        CREATE TABLE IF NOT EXISTS stock_movements (
            id UUID PRIMARY KEY,
            inventory_item_id UUID NOT NULL REFERENCES inventory_items(id) ON DELETE RESTRICT,
            sku VARCHAR(64) NOT NULL,
            type VARCHAR(32) NOT NULL,
            quantity_delta INTEGER NOT NULL,
            available_after INTEGER NOT NULL,
            reserved_after INTEGER NOT NULL,
            reference_id VARCHAR(128) NULL,
            reason VARCHAR(500) NULL,
            actor_id VARCHAR(128) NOT NULL,
            occurred_at TIMESTAMPTZ NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_stock_movements_item_occurred_at
            ON stock_movements (inventory_item_id, occurred_at DESC);

        CREATE INDEX IF NOT EXISTS ix_stock_movements_sku_occurred_at
            ON stock_movements (sku, occurred_at DESC);

        CREATE TABLE IF NOT EXISTS outbox_messages (
            id UUID PRIMARY KEY,
            event_type VARCHAR(128) NOT NULL,
            aggregate_type VARCHAR(64) NOT NULL,
            aggregate_id UUID NOT NULL,
            correlation_id VARCHAR(128) NOT NULL,
            payload TEXT NOT NULL,
            occurred_at TIMESTAMPTZ NOT NULL,
            published_at TIMESTAMPTZ NULL,
            attempts INTEGER NOT NULL DEFAULT 0
        );

        CREATE INDEX IF NOT EXISTS ix_outbox_messages_published_occurred
            ON outbox_messages (published_at, occurred_at);
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly ILogger<DatabaseInitializer> _logger;

    public DatabaseInitializer(NpgsqlDataSource dataSource, ILogger<DatabaseInitializer> logger)
    {
        _dataSource = dataSource;
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = SchemaSql;
        await command.ExecuteNonQueryAsync(ct);

        _logger.LogInformation("Database schema initialized successfully.");
    }
}
