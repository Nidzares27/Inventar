namespace Inventar.ViewModels.Sales.DTO
{
    public class PerDayPdfRequest
    {
        public string Heading1 { get; set; }
        public string Heading2 { get; set; }
        public string? WarehouseSummary { get; set; }
        public string? StartDate { get; set; }
        public string? EndDate { get; set; }
        public List<PerDayExportDay> Days { get; set; } = new();
        public List<string[]> Data { get; set; }
        public Dictionary<int, string> Filters { get; set; }
        public List<string> ColumnHeaders { get; set; }
        public int TotalQuantity { get; set; }
        public int TotalQuantityPerM2 { get; set; }
        public int TotalQuantityPerUnit { get; set; }
        public decimal TotalM2 { get; set; }
        public decimal TotalPrice { get; set; }
        public List<int> RowQuantityPerM2Values { get; set; } = new();
        public List<int> RowQuantityPerUnitValues { get; set; } = new();
    }

    public class PerDayExportDay
    {
        public string DateLabel { get; set; } = string.Empty;
        public List<PerDayExportRow> Rows { get; set; } = new();
        public decimal TotalPrice { get; set; }
        public decimal TotalM2 { get; set; }
        public int TotalQuantityPerUnit { get; set; }
    }

    public class PerDayExportRow
    {
        public string CustomerName { get; set; } = string.Empty;
        public decimal TotalPrice { get; set; }
        public decimal TotalM2 { get; set; }
        public int QuantityPerUnit { get; set; }
    }
}
