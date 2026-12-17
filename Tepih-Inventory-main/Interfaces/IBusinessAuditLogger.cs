using Inventar.Models;

namespace Inventar.Interfaces;

public sealed record BusinessAuditChange(string Property, object? PreviousValue, object? CurrentValue);

public interface IBusinessAuditLogger
{
    void LogProductCreated(Tepih product);
    void LogProductDeleted(Tepih product);
    void LogProductChanged(Tepih product, IReadOnlyCollection<BusinessAuditChange> changes, string action = "Product edited");
    void LogProductChanged(Tepih previousProduct, Tepih updatedProduct, string action = "Product edited");
    void LogDzakCreated(Dzak dzak);
    void LogDzakDeleted(Dzak dzak);
    void LogDzakChanged(Dzak dzak, IReadOnlyCollection<BusinessAuditChange> changes, string action = "Dzak edited");
    void LogSaleCreated(Prodaja sale, bool addedToExistingGroupedSale);
    void LogSaleDeleted(Prodaja sale);
    void LogSaleChanged(Prodaja sale, IReadOnlyCollection<BusinessAuditChange> changes, string action = "Sale edited");
    void LogSaleChanged(Prodaja previousSale, Prodaja updatedSale, string action = "Sale edited");
}
