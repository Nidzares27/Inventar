namespace Inventar.ViewModels.Inventory
{
    public class DzakProductDetailsViewModel
    {
        public int ProductId { get; set; }
        public string ProductNumber { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string Color { get; set; } = string.Empty;
        public int BaseQuantity { get; set; }
        public int DzakQuantity { get; set; }
        public int EffectiveQuantity { get; set; }
        public List<DzakInstanceListItemViewModel> Items { get; set; } = new();
    }
}
