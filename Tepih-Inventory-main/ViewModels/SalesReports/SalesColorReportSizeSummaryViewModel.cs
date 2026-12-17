namespace Inventar.ViewModels.SalesReports
{
    public class SalesColorReportSizeSummaryViewModel
    {
        public string SizeLabel { get; set; } = string.Empty;
        public bool IsProductDisabled { get; set; }
        public decimal TotalM2 { get; set; }
        public int TotalQuantity { get; set; }
        public int TotalQuantityPerM2 { get; set; }
        public int TotalQuantityPerUnit { get; set; }
    }
}
