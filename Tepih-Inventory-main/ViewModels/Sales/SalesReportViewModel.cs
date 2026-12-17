using System.ComponentModel.DataAnnotations;

namespace Inventar.ViewModels.Sales
{
    public class SalesReportViewModel
    {
        public int ProductId { get; set; }
        public string ProductNumber { get; set; }
        public string Name { get; set; }
        public string Model { get; set; }
        public bool PoMjeri { get; set; }
        public int? Length { get; set; }
        public int? Width { get; set; }
        public string? Size { get; set; }
        public string Color { get; set; }
        public int TotalQuantity { get; set; }
        public int TotalQuantityPerM2 { get; set; }
        public int TotalQuantityPerUnit { get; set; }
        public decimal TotalPrice { get; set; }
        public decimal Price { get; set; }
        public bool PerM2 { get; set; }
        public bool IsDirectSaleProduct { get; set; }
        public bool IsProductDisabled { get; set; }
        [Range(0, 100)]
        public decimal? Rabat { get; set; }
    }
}
