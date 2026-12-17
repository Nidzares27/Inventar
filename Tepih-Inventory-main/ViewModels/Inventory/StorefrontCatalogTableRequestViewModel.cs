namespace Inventar.ViewModels.Inventory;

public sealed class StorefrontCatalogTableRequestViewModel
{
    public int Draw { get; set; }
    public int Start { get; set; }
    public int Length { get; set; } = 25;
    public int OrderColumn { get; set; } = 12;
    public string? OrderDirection { get; set; }
    public bool ExportAll { get; set; }
    public bool IncludeKasmir { get; set; } = true;
    public bool IncludeNagrada { get; set; } = true;
    public bool IncludeUnit { get; set; } = true;
    public bool IncludeM2 { get; set; } = true;
    public string? FilterId { get; set; }
    public string? FilterProductNumber { get; set; }
    public string? FilterName { get; set; }
    public string? FilterModel { get; set; }
    public string? FilterColor { get; set; }
    public string? FilterSize { get; set; }
    public string? FilterRemainingSize { get; set; }
    public string? FilterM2 { get; set; }
    public string? FilterM2Total { get; set; }
    public string? FilterPrice { get; set; }
    public string? FilterOnlinePrice { get; set; }
    public string? FilterQuantity { get; set; }
    public string? FilterReserved { get; set; }
    public string? FilterAvailable { get; set; }
    public string? FilterUnId { get; set; }
    public string? FilterPublished { get; set; }
    public string? ExactProductNumber { get; set; }
    public string? ExactName { get; set; }
    public string? ExactModel { get; set; }
    public string? ExactColor { get; set; }
}
