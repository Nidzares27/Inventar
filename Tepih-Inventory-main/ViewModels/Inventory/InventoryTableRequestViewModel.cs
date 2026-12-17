namespace Inventar.ViewModels.Inventory;

public sealed class InventoryTableRequestViewModel
{
    public int Draw { get; set; }
    public int Start { get; set; }
    public int Length { get; set; } = 25;
    public int OrderColumn { get; set; } = 9;
    public string? OrderDirection { get; set; }
    public bool ExportAll { get; set; }
    public bool IdsOnly { get; set; }
    public bool IncludeKasmir { get; set; } = true;
    public bool IncludeNagrada { get; set; } = true;
    public bool IncludeUnit { get; set; } = true;
    public bool IncludeM2 { get; set; } = true;
    public string? FilterId { get; set; }
    public string? FilterProductNumber { get; set; }
    public string? FilterName { get; set; }
    public string? FilterPrice { get; set; }
    public string? FilterModel { get; set; }
    public string? FilterColor { get; set; }
    public string? FilterSize { get; set; }
    public string? FilterM2 { get; set; }
    public string? FilterQuantity { get; set; }
    public string? FilterM2Total { get; set; }
    public string? ExactProductNumber { get; set; }
    public string? ExactName { get; set; }
    public string? ExactModel { get; set; }
    public string? ExactColor { get; set; }
    public string? UserName { get; set; }
    public string? UserModel { get; set; }
    public string? UserColor { get; set; }
    public string? UserSize { get; set; }
    public string? NotificationProductNumber { get; set; }
    public string? NotificationProductName { get; set; }
}
