namespace Inventar.ViewModels.Inventory
{
    public class InventoryItemDetailsViewModel
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? ProductNumber { get; set; }
        public string? Model { get; set; }
        public string? BroaderCategory { get; set; }
        public string? NarrowerCategory { get; set; }
        public string? Shape { get; set; }
        public string? Warehouse { get; set; }
        public string? DateTime { get; set; }
        public string? QRCodeUrl { get; set; }
        public int Quantity { get; set; }
        public int ReservedQuantity { get; set; }
        public IReadOnlyList<string> QuantityLines { get; set; } = Array.Empty<string>();
        public int? Length { get; set; }
        public int? Width { get; set; }
        public string? Color { get; set; }
        public decimal Price { get; set; }
        public decimal GeneralRabat { get; set; }
        public bool PerM2 { get; set; }
        public bool PoMjeri { get; set; }
        public string? UnID { get; set; }
        public string? Description { get; set; }
    }
}
