namespace Inventory.Domain.Enums;

public enum MovementType
{
    InitialStock = 0,
    Restock = 1,
    Adjustment = 2,
    Reserve = 3,
    Confirm = 4,
    Release = 5,
    Expire = 6,
}
