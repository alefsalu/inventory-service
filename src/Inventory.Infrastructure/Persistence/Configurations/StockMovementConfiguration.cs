using Inventory.Domain.Entities;
using Inventory.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Persistence.Configurations;

internal sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> builder)
    {
        builder.ToTable("stock_movements");

        builder.HasKey(e => e.Id);

        builder.Property(e => e.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(e => e.InventoryItemId)
            .HasColumnName("inventory_item_id")
            .IsRequired();

        builder.Property(e => e.Sku)
            .HasColumnName("sku")
            .HasMaxLength(64)
            .IsRequired()
            .HasConversion(
                sku => sku.Value,
                value => Sku.Create(value));

        builder.Property(e => e.Type)
            .HasColumnName("type")
            .HasMaxLength(32)
            .HasConversion<string>()
            .IsRequired();

        builder.Property(e => e.QuantityDelta)
            .HasColumnName("quantity_delta")
            .IsRequired();

        builder.Property(e => e.AvailableAfter)
            .HasColumnName("available_after")
            .IsRequired();

        builder.Property(e => e.ReservedAfter)
            .HasColumnName("reserved_after")
            .IsRequired();

        builder.Property(e => e.ReferenceId)
            .HasColumnName("reference_id")
            .HasMaxLength(128);

        builder.Property(e => e.Reason)
            .HasColumnName("reason")
            .HasMaxLength(InventoryItem.MaxReasonLength);

        builder.Property(e => e.ActorId)
            .HasColumnName("actor_id")
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(e => e.OccurredAt)
            .HasColumnName("occurred_at")
            .IsRequired();

        builder.Ignore(e => e.DomainEvents);

        builder.HasOne<InventoryItem>()
            .WithMany()
            .HasForeignKey(e => e.InventoryItemId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => new { e.InventoryItemId, e.OccurredAt })
            .IsDescending(false, true)
            .HasDatabaseName("ix_stock_movements_item_occurred_at");

        builder.HasIndex(e => new { e.Sku, e.OccurredAt })
            .IsDescending(false, true)
            .HasDatabaseName("ix_stock_movements_sku_occurred_at");
    }
}
