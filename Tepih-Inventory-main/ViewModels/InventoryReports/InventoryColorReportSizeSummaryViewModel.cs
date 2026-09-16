namespace Inventar.ViewModels.InventoryReports
{
    public class InventoryColorReportSizeSummaryViewModel
    {
        public string SizeLabel { get; set; } = string.Empty;
        public decimal TotalM2 { get; set; }
        public int TotalQuantity { get; set; }
        public int TotalQuantityPerM2 { get; set; }
        public int TotalQuantityPerUnit { get; set; }
    }
}
