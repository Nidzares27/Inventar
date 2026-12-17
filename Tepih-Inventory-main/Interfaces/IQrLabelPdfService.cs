using Inventar.Models;

namespace Inventar.Interfaces;

public interface IQrLabelPdfService
{
    Task<byte[]> GenerateAsync(IReadOnlyCollection<Tepih> products, CancellationToken cancellationToken = default);

    string GetFileName(Tepih product);

    string GetFileName(string labelText);
}
