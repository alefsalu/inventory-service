using Dapper;
using Inventory.Application.Abstractions;
using Inventory.Application.Contracts;
using Inventory.Domain.Enums;
using Npgsql;

namespace Inventory.Infrastructure.Persistence;

public sealed class DapperInventoryReadRepository : IInventoryReadRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public DapperInventoryReadRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<InventoryItemDto?> GetItemBySkuAsync(string sku, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);

        const string sql = """
            SELECT
                id AS Id,
                sku AS Sku,
                name AS Name,
                available_quantity AS AvailableQuantity,
                reserved_quantity AS ReservedQuantity,
                reorder_threshold AS ReorderThreshold,
                version AS Version,
                created_at AS CreatedAt,
                updated_at AS UpdatedAt
            FROM inventory_items
            WHERE sku = @Sku
            """;

        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<InventoryItemRow>(
            new CommandDefinition(sql, new { Sku = sku.Trim().ToUpperInvariant() }, cancellationToken: ct));

        return row?.ToDto();
    }

    public async Task<PagedResult<InventoryItemDto>> ListItemsAsync(
        int page,
        int size,
        string? skuFilter,
        CancellationToken ct = default)
    {
        var offset = page * size;
        var hasFilter = !string.IsNullOrWhiteSpace(skuFilter);
        var pattern = hasFilter ? $"%{EscapeLikePattern(skuFilter!.Trim())}%" : null;

        var countSql = hasFilter
            ? """
              SELECT COUNT(*)
              FROM inventory_items
              WHERE sku ILIKE @Pattern ESCAPE '\'
              """
            : """
              SELECT COUNT(*)
              FROM inventory_items
              """;

        var itemsSql = hasFilter
            ? """
              SELECT
                  id AS Id,
                  sku AS Sku,
                  name AS Name,
                  available_quantity AS AvailableQuantity,
                  reserved_quantity AS ReservedQuantity,
                  reorder_threshold AS ReorderThreshold,
                  version AS Version,
                  created_at AS CreatedAt,
                  updated_at AS UpdatedAt
              FROM inventory_items
              WHERE sku ILIKE @Pattern ESCAPE '\'
              ORDER BY created_at DESC, id DESC
              LIMIT @Size OFFSET @Offset
              """
            : """
              SELECT
                  id AS Id,
                  sku AS Sku,
                  name AS Name,
                  available_quantity AS AvailableQuantity,
                  reserved_quantity AS ReservedQuantity,
                  reorder_threshold AS ReorderThreshold,
                  version AS Version,
                  created_at AS CreatedAt,
                  updated_at AS UpdatedAt
              FROM inventory_items
              ORDER BY created_at DESC, id DESC
              LIMIT @Size OFFSET @Offset
              """;

        var parameters = new { Pattern = pattern, Size = size, Offset = offset };

        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        var totalElements = await connection.ExecuteScalarAsync<long>(
            new CommandDefinition(countSql, parameters, cancellationToken: ct));

        var rows = await connection.QueryAsync<InventoryItemRow>(
            new CommandDefinition(itemsSql, parameters, cancellationToken: ct));

        var content = rows.Select(r => r.ToDto()).ToList();
        var totalPages = totalElements == 0 ? 0 : (int)Math.Ceiling((double)totalElements / size);

        return new PagedResult<InventoryItemDto>(content, page, size, totalElements, totalPages);
    }

    public async Task<PagedResult<StockMovementDto>> ListMovementsAsync(
        string sku,
        int page,
        int size,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);

        var normalizedSku = sku.Trim().ToUpperInvariant();
        var offset = page * size;

        const string countSql = """
            SELECT COUNT(*)
            FROM stock_movements
            WHERE sku = @Sku
            """;

        const string movementsSql = """
            SELECT
                id AS Id,
                inventory_item_id AS InventoryItemId,
                sku AS Sku,
                type AS Type,
                quantity_delta AS QuantityDelta,
                available_after AS AvailableAfter,
                reserved_after AS ReservedAfter,
                reference_id AS ReferenceId,
                reason AS Reason,
                actor_id AS ActorId,
                occurred_at AS OccurredAt
            FROM stock_movements
            WHERE sku = @Sku
            ORDER BY occurred_at DESC, id DESC
            LIMIT @Size OFFSET @Offset
            """;

        var parameters = new { Sku = normalizedSku, Size = size, Offset = offset };

        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        var totalElements = await connection.ExecuteScalarAsync<long>(
            new CommandDefinition(countSql, parameters, cancellationToken: ct));

        var rows = await connection.QueryAsync<StockMovementRow>(
            new CommandDefinition(movementsSql, parameters, cancellationToken: ct));

        var content = rows.Select(r => r.ToDto()).ToList();
        var totalPages = totalElements == 0 ? 0 : (int)Math.Ceiling((double)totalElements / size);

        return new PagedResult<StockMovementDto>(content, page, size, totalElements, totalPages);
    }

    public async Task<ReservationDto?> GetReservationByIdAsync(Guid id, CancellationToken ct = default)
    {
        const string sql = """
            SELECT
                id AS Id,
                inventory_item_id AS InventoryItemId,
                sku AS Sku,
                order_id AS OrderId,
                user_id AS UserId,
                quantity AS Quantity,
                status AS Status,
                expires_at AS ExpiresAt,
                created_at AS CreatedAt,
                updated_at AS UpdatedAt
            FROM reservations
            WHERE id = @Id
            """;

        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<ReservationRow>(
            new CommandDefinition(sql, new { Id = id }, cancellationToken: ct));

        return row?.ToDto();
    }

    private static string EscapeLikePattern(string input)
    {
        return input
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
    }

    private static DateTimeOffset ToUtcOffset(DateTime value)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    private sealed class InventoryItemRow
    {
        public Guid Id { get; set; }

        public string Sku { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public int AvailableQuantity { get; set; }

        public int ReservedQuantity { get; set; }

        public int ReorderThreshold { get; set; }

        public int Version { get; set; }

        public DateTime CreatedAt { get; set; }

        public DateTime UpdatedAt { get; set; }

        public InventoryItemDto ToDto() => new(
            Id,
            Sku,
            Name,
            AvailableQuantity,
            ReservedQuantity,
            AvailableQuantity + ReservedQuantity,
            ReorderThreshold,
            Version,
            ToUtcOffset(CreatedAt),
            ToUtcOffset(UpdatedAt));
    }

    private sealed class StockMovementRow
    {
        public Guid Id { get; set; }

        public Guid InventoryItemId { get; set; }

        public string Sku { get; set; } = string.Empty;

        public string Type { get; set; } = string.Empty;

        public int QuantityDelta { get; set; }

        public int AvailableAfter { get; set; }

        public int ReservedAfter { get; set; }

        public string? ReferenceId { get; set; }

        public string? Reason { get; set; }

        public string ActorId { get; set; } = string.Empty;

        public DateTime OccurredAt { get; set; }

        public StockMovementDto ToDto() => new(
            Id,
            InventoryItemId,
            Sku,
            Enum.Parse<MovementType>(Type, ignoreCase: true).ToWireString(),
            QuantityDelta,
            AvailableAfter,
            ReservedAfter,
            ReferenceId,
            Reason,
            ActorId,
            ToUtcOffset(OccurredAt));
    }

    private sealed class ReservationRow
    {
        public Guid Id { get; set; }

        public Guid InventoryItemId { get; set; }

        public string Sku { get; set; } = string.Empty;

        public Guid OrderId { get; set; }

        public Guid UserId { get; set; }

        public int Quantity { get; set; }

        public string Status { get; set; } = string.Empty;

        public DateTime ExpiresAt { get; set; }

        public DateTime CreatedAt { get; set; }

        public DateTime UpdatedAt { get; set; }

        public ReservationDto ToDto() => new(
            Id,
            InventoryItemId,
            Sku,
            OrderId,
            UserId,
            Quantity,
            Enum.Parse<ReservationStatus>(Status, ignoreCase: true).ToWireString(),
            ToUtcOffset(ExpiresAt),
            ToUtcOffset(CreatedAt),
            ToUtcOffset(UpdatedAt));
    }
}
