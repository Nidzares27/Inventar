using Inventar.ViewModels.Inventory;

namespace Inventar.Interfaces;

public interface IProductCatalogPdfService
{
    Task<byte[]> GenerateAsync(ProductCatalogDocument catalog, CancellationToken cancellationToken = default);

    string GetFileName(string productName);
}
