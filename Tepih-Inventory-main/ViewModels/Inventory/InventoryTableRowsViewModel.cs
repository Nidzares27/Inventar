using Inventar.Models;

namespace Inventar.ViewModels.Inventory;

public sealed class InventoryTableRowsViewModel
{
    public IReadOnlyList<Tepih> Products { get; init; } = Array.Empty<Tepih>();
    public IReadOnlyDictionary<int, int> RemainingLengths { get; init; } = new Dictionary<int, int>();
    public bool IsAdminLike { get; init; }
    public bool IsEmployee { get; init; }
    public bool IsUser { get; init; }
    public bool CanViewProductGallery { get; init; }
}
