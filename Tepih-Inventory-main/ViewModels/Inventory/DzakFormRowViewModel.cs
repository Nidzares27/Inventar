using System.ComponentModel.DataAnnotations;

namespace Inventar.ViewModels.Inventory
{
    public class DzakFormRowViewModel
    {
        [Range(1, int.MaxValue)]
        public int? Sacks { get; set; }

        [Range(1, int.MaxValue)]
        public int? Quantity { get; set; }

        public string? Warehouse { get; set; }
    }
}
