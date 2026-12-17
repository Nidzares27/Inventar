namespace Inventar.ViewModels.Sales.DTO
{
    public class DetailsPdfRequest
    {
        public string HeadingLeft { get; set; }    // h2 text
        public string HeadingRight { get; set; }   // h4 text
        public List<string[]> Data { get; set; }
        public List<string> Filters { get; set; }
        public List<string> ColumnHeaders { get; set; }
        public int TotalQuantity { get; set; }
        public int TotalQuantityPerM2 { get; set; }
        public int TotalQuantityPerUnit { get; set; }
        public decimal TotalM2 { get; set; }
        public decimal TotalPrice { get; set; }
        public string? BuyerName { get; set; }
        public DateTime? SaleTime { get; set; }
        public bool IsSeparatedSale { get; set; }
        public bool IncludeProductNumberSummaryTable { get; set; } = true;
        public List<int> RowQuantityPerM2Values { get; set; } = new();
        public List<int> RowQuantityPerUnitValues { get; set; } = new();
        public List<bool> RowPoMjeriValues { get; set; } = new();
        public List<string?> RowWarehouseValues { get; set; } = new();
    }
}
