namespace Inventar.ViewModels.Sales;

public sealed class AllSalesTableRequestViewModel
{
    public int Draw { get; set; }
    public int Start { get; set; }
    public int Length { get; set; } = 25;
    public int OrderColumn { get; set; } = 1;
    public string? OrderDirection { get; set; }
    public bool ExportAll { get; set; }
    public string? CustomerFullName { get; set; }
    public bool IncludeKasmir { get; set; } = true;
    public bool IncludeNagrada { get; set; } = true;
    public bool IncludeUnit { get; set; } = true;
    public bool IncludeM2 { get; set; } = true;
    public bool ShowTemporaryOnly { get; set; }
    public DateTime? MinDate { get; set; }
    public DateTime? MaxDate { get; set; }
    public string? FilterId { get; set; }
    public string? FilterProductNumber { get; set; }
    public string? FilterName { get; set; }
    public string? FilterModel { get; set; }
    public string? FilterColor { get; set; }
    public string? FilterSize { get; set; }
    public string? FilterM2 { get; set; }
    public string? FilterM2Total { get; set; }
    public string? FilterQuantity { get; set; }
    public string? FilterPrice { get; set; }
    public string? FilterRabat { get; set; }
    public string? FilterDiscountedPrice { get; set; }
    public string? FilterTotalPrice { get; set; }
    public string? FilterCustomerFullName { get; set; }
    public string? ExactProductNumber { get; set; }
    public string? ExactName { get; set; }
    public string? ExactModel { get; set; }
    public string? ExactColor { get; set; }
    public string? ExactSize { get; set; }
    public string? ExactCustomerFullName { get; set; }
}
