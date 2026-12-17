using Inventar.ViewModels.Shared;

namespace Inventar.ViewModels.Sales;

public sealed class AllSalesTableRowsViewModel
{
    public IReadOnlyList<ProdajaViewModel> Sales { get; init; } = Array.Empty<ProdajaViewModel>();
    public bool HideIdColumn { get; init; }
    public bool ShowDiscountedPriceColumn { get; init; }
    public string? ReturnUrl { get; init; }
}
