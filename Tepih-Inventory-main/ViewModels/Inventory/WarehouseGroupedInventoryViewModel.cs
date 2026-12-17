namespace Inventar.ViewModels.Inventory;

public sealed class WarehouseGroupedInventoryViewModel
{
    public string Warehouse { get; init; } = string.Empty;
    public List<WarehouseGroupedInventoryRowViewModel> Groups { get; init; } = new();
}

public sealed class WarehouseGroupedInventoryRowViewModel
{
    public string ProductNumber { get; init; } = string.Empty;
    public string ProductName { get; init; } = string.Empty;
    public int TotalQuantityPerM2 { get; init; }
    public int TotalQuantityPerUnit { get; init; }
    public decimal TotalM2 { get; init; }
    public bool HasM2Products { get; init; }
    public bool HasUnitProducts { get; init; }
    public bool IsPoMjeriGroup { get; init; }

    public int TotalQuantity => TotalQuantityPerM2 + TotalQuantityPerUnit;

    public bool HasZeroQuantityOrM2 =>
        (!HasM2Products || TotalM2 == 0m) &&
        (!HasUnitProducts || TotalQuantityPerUnit == 0);
}
