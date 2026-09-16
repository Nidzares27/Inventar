namespace Inventar.ViewModels.Sales.DTO
{
    public class AllSalesPdfRequest
    {
        public string Heading { get; set; }
        public string? FilterSummary { get; set; }
        public List<string[]> Data { get; set; }
        public Dictionary<int, string> Filters { get; set; }
        public string MinDate { get; set; }
        public string MaxDate { get; set; }
        public List<string> ColumnHeaders { get; set; }
        public int TotalQuantity { get; set; }
        public int TotalQuantityPerM2 { get; set; }
        public int TotalQuantityPerUnit { get; set; }
        public decimal TotalM2 { get; set; }
        public decimal TotalPrice { get; set; }
        public bool IncludeProductNumberSummaryTable { get; set; } = true;
        public List<int> RowQuantityPerM2Values { get; set; } = new();
        public List<int> RowQuantityPerUnitValues { get; set; } = new();
    }
}
