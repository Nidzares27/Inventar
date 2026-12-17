namespace Inventar.ViewModels.Inventory;

public sealed class WarehouseInventoryListViewModel
{
    public string Warehouse { get; init; } = string.Empty;
    public bool IncludeUnit { get; init; } = true;
    public bool IncludeM2 { get; init; } = true;
    public List<WarehouseInventoryListRowViewModel> ProductGroups { get; init; } = new();
}

public sealed class WarehouseInventoryListRowViewModel
{
    public string StorageProductNumber { get; init; } = string.Empty;
    public string StorageProductName { get; init; } = string.Empty;
    public string ProductNumber { get; init; } = string.Empty;
    public string ProductName { get; init; } = string.Empty;
    public long Quantity { get; init; }
    public decimal TotalM2 { get; init; }
    public bool IsM2LikeGroup { get; init; }
    public decimal? PurchasePrice { get; init; }
    public decimal Price { get; init; }
    public decimal DiscountedPrice { get; init; }

    // A group has one sales unit: pieces or square metres.
    public decimal QuantityOrM2 => IsM2LikeGroup ? TotalM2 : Quantity;
}
