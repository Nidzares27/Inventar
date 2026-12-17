namespace Inventar.ViewModels.Inventory.DTO
{
    public class InventoryPdfRequest
    {
        public string Heading { get; set; }
        public string? FilterSummary { get; set; }
        public List<string[]> Data { get; set; }
        public Dictionary<int, string> Filters { get; set; }
        public List<string> ColumnHeaders { get; set; }
        public int TotalQuantity { get; set; }
        public int TotalQuantityPerM2 { get; set; }
        public int TotalQuantityPerUnit { get; set; }
        public decimal? TotalM2 { get; set; }
        public bool IncludeTotalM2 { get; set; } = true;
        public bool IncludeUnitTotals { get; set; } = true;
        public bool IncludeM2Totals { get; set; } = true;
        public bool IncludeProductNumberSummaryTable { get; set; } = true;
        public bool IsWarehouseGroupedCompact { get; set; }
        public List<int> RowQuantityPerM2Values { get; set; } = new();
        public List<int> RowQuantityPerUnitValues { get; set; } = new();
    }
}
