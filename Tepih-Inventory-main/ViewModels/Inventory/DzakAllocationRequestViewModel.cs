using System.ComponentModel.DataAnnotations;

namespace Inventar.ViewModels.Inventory
{
    public class DzakAllocationRequestViewModel
    {
        [Required]
        public int ProductId { get; set; }

        public string? LineId { get; set; }

        public List<DzakAllocationItemViewModel> Items { get; set; } = new();
    }
}
