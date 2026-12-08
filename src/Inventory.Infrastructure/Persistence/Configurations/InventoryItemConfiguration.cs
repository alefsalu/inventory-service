using Inventory.Domain.Entities;
using Inventory.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Persistence.Configurations;

internal sealed class InventoryItemConfiguration : IEntityTypeConfiguration<InventoryItem>
{
    public void Configure(EntityTypeBuilder<InventoryItem> builder)
    {
        builder.ToTable("inventory_items");

        builder.HasKey(e => e.Id);

        builder.Property(e => e.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(e => e.Sku)
            .HasColumnName("sku")
            .HasMaxLength(64)
            .IsRequired()
            .HasConversion(
                sku => sku.Value,
                value => Sku.Create(value));

        builder.Property(e => e.Name)
            .HasColumnName("name")
            .HasMaxLength(InventoryItem.MaxNameLength)
            .IsRequired();

        builder.Property(e => e.AvailableQuantity)
            .HasColumnName("available_quantity")
            .IsRequired();

        builder.Property(e => e.ReservedQuantity)
            .HasColumnName("reserved_quantity")
            .IsRequired();

        builder.Property(e => e.ReorderThreshold)
            .HasColumnName("reorder_threshold")
            .IsRequired();

        builder.Property(e => e.Version)
            .HasColumnName("version")
            .IsRequired()
            .IsConcurrencyToken();

        builder.Property(e => e.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(e => e.UpdatedAt)
            .HasColumnName("updated_at")
            .IsRequired();

        builder.Ignore(e => e.DomainEvents);
        builder.Ignore(e => e.TotalQuantity);

        builder.HasIndex(e => e.Sku)
            .IsUnique()
            .HasDatabaseName("ux_inventory_items_sku");
    }
}
