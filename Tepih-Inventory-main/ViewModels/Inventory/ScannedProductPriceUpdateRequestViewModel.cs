namespace Inventar.ViewModels.Inventory;

public sealed class ScannedProductPriceUpdateRequestViewModel
{
    public List<string> LineIds { get; set; } = new();
    public decimal Price { get; set; }
    public decimal? Rabat { get; set; }
}
