using Inventar.Models;

namespace Inventar.ViewModels.Inventory;

public sealed class StorefrontCatalogTableRowsViewModel
{
    public IReadOnlyList<Tepih> Products { get; init; } = Array.Empty<Tepih>();
    public IReadOnlyDictionary<int, string> ReservedDisplay { get; init; } = new Dictionary<int, string>();
    public IReadOnlyDictionary<int, string> RemainingSizeDisplay { get; init; } = new Dictionary<int, string>();
    public IReadOnlyDictionary<int, int> RemainingLengths { get; init; } = new Dictionary<int, int>();
    public bool IsAdminLike { get; init; }
    public bool IsEmployee { get; init; }
}
