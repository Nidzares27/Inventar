namespace Inventar.ViewModels.Inventory;

public sealed class ProductCatalogRequest
{
    public string? ProductName { get; set; }
    public bool? IncludeKasmir { get; set; }
    public bool? IncludeNagrada { get; set; }
    public bool? IncludeUnit { get; set; }
    public bool? IncludeM2 { get; set; }
}

public sealed class ProductCatalogDocument
{
    public string Title { get; init; } = string.Empty;
    public string ProductName { get; init; } = string.Empty;
    public string ModelLabel { get; init; } = string.Empty;
    public string ColorLabel { get; init; } = string.Empty;
    public string AvailableLabel { get; init; } = string.Empty;
    public IReadOnlyList<ProductCatalogGroup> Groups { get; init; } = Array.Empty<ProductCatalogGroup>();
}

public sealed class ProductCatalogGroup
{
    public string Model { get; init; } = string.Empty;
    public string Color { get; init; } = string.Empty;
    public IReadOnlyList<string> AvailableSizes { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ImageUrls { get; init; } = Array.Empty<string>();
}
