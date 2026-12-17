namespace Inventar.ViewModels.Inventory;

public sealed class WarehouseProductNumberSummaryViewModel
{
    public string Warehouse { get; init; } = string.Empty;
    public bool IncludeUnit { get; init; } = true;
    public bool IncludeM2 { get; init; } = true;
    public List<WarehouseProductNumberSummaryRowViewModel> ProductNumbers { get; init; } = new();
}

public sealed class WarehouseProductNumberSummaryRowViewModel
{
    public string ProductNumber { get; init; } = string.Empty;
    public long Quantity { get; init; }
    public decimal TotalM2 { get; init; }
    public bool HasM2Products { get; init; }
    public bool HasUnitProducts { get; init; }

    public bool IsM2Only => HasM2Products && !HasUnitProducts;
    public bool IsUnitOnly => HasUnitProducts && !HasM2Products;
}
