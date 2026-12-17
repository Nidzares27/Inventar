namespace Inventar.ViewModels.Inventory;

public sealed class WarehousePurchasePriceUpdateRequestViewModel
{
    public string? Warehouse { get; init; }
    public List<WarehousePurchasePriceUpdateItemViewModel> ProductGroups { get; init; } = new();
}

public sealed class WarehousePurchasePriceUpdateItemViewModel
{
    public string? ProductNumber { get; init; }
    public string? ProductName { get; init; }
    public decimal PurchasePrice { get; init; }
}

public sealed class WarehouseInventoryListExcelExportRequestViewModel
{
    public string? Warehouse { get; init; }
    public List<WarehouseInventoryListExcelExportRowViewModel> Rows { get; init; } = new();
}

public sealed class WarehouseInventoryListExcelExportRowViewModel
{
    public string? ProductNumber { get; init; }
    public string? ProductName { get; init; }
    public decimal QuantityOrM2 { get; init; }
    public bool IsM2LikeGroup { get; init; }
    public decimal? PurchasePrice { get; init; }
    public decimal Price { get; init; }
    public decimal DiscountedPrice { get; init; }
}
