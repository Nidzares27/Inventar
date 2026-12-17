using System.Globalization;
using Inventar.Interfaces;
using Inventar.Models;
using Microsoft.Extensions.Logging;

namespace Inventar.Services;

public sealed class BusinessAuditLogger : IBusinessAuditLogger
{
    public const string LoggerCategory = "Inventar.BusinessAudit";

    private readonly ILogger _logger;

    public BusinessAuditLogger(ILoggerFactory loggerFactory)
    {
        _logger = loggerFactory.CreateLogger(LoggerCategory);
    }

    public void LogProductCreated(Tepih product) =>
        Write("Product created", DescribeProduct(product));

    public void LogProductDeleted(Tepih product) =>
        Write("Product deleted", DescribeProduct(product));

    public void LogProductChanged(
        Tepih product,
        IReadOnlyCollection<BusinessAuditChange> changes,
        string action = "Product edited")
    {
        if (changes.Count == 0)
        {
            return;
        }

        Write(action, $"{DescribeProduct(product)} | Changed: {DescribeChanges(changes)}");
    }

    public void LogProductChanged(
        Tepih previousProduct,
        Tepih updatedProduct,
        string action = "Product edited") =>
        LogProductChanged(updatedProduct, GetProductChanges(previousProduct, updatedProduct), action);

    public void LogDzakCreated(Dzak dzak) =>
        Write("Dzak created", DescribeDzak(dzak));

    public void LogDzakDeleted(Dzak dzak) =>
        Write("Dzak deleted", DescribeDzak(dzak));

    public void LogDzakChanged(
        Dzak dzak,
        IReadOnlyCollection<BusinessAuditChange> changes,
        string action = "Dzak edited")
    {
        if (changes.Count == 0)
        {
            return;
        }

        Write(action, $"{DescribeDzak(dzak)} | Changed: {DescribeChanges(changes)}");
    }

    public void LogSaleCreated(Prodaja sale, bool addedToExistingGroupedSale) =>
        Write(
            addedToExistingGroupedSale ? "Sale added to existing grouped sale" : "Sale made",
            DescribeSale(sale));

    public void LogSaleDeleted(Prodaja sale) =>
        Write("Sale deleted", DescribeSale(sale));

    public void LogSaleChanged(
        Prodaja sale,
        IReadOnlyCollection<BusinessAuditChange> changes,
        string action = "Sale edited")
    {
        if (changes.Count == 0)
        {
            return;
        }

        Write(action, $"{DescribeSale(sale)} | Changed: {DescribeChanges(changes)}");
    }

    public void LogSaleChanged(
        Prodaja previousSale,
        Prodaja updatedSale,
        string action = "Sale edited") =>
        LogSaleChanged(updatedSale, GetSaleChanges(previousSale, updatedSale), action);

    public static IReadOnlyCollection<BusinessAuditChange> GetProductChanges(Tepih previous, Tepih current) =>
        KeepChanged(
        [
            new("Product Number", previous.ProductNumber, current.ProductNumber),
            new("Name", previous.Name, current.Name),
            new("Model", previous.Model, current.Model),
            new("Broader Category", previous.BroaderCategory, current.BroaderCategory),
            new("Narrower Category", previous.NarrowerCategory, current.NarrowerCategory),
            new("Shape", previous.Shape, current.Shape),
            new("Warehouse", previous.Warehouse, current.Warehouse),
            new("Date and Time", previous.DateTime, current.DateTime),
            new("Quantity", previous.Quantity, current.Quantity),
            new("Length", previous.Length, current.Length),
            new("Width", previous.Width, current.Width),
            new("Color", previous.Color, current.Color),
            new("Price", previous.Price, current.Price),
            new("General Rabat", previous.GeneralRabat, current.GeneralRabat),
            new("Online Price", previous.OnlinePrice, current.OnlinePrice),
            new("Per m2", previous.PerM2, current.PerM2),
            new("Per measure", previous.PoMjeri, current.PoMjeri),
            new("UnID", previous.UnID, current.UnID),
            new("Description", previous.Description, current.Description),
            new("Short Description", previous.ShortDescription, current.ShortDescription),
            new("SEO Title", previous.SeoTitle, current.SeoTitle),
            new("SEO Description", previous.SeoDescription, current.SeoDescription),
            new("Slug", previous.Slug, current.Slug),
            new("Published", previous.IsPublished, current.IsPublished),
            new("Reserved Quantity", previous.ReservedQuantity, current.ReservedQuantity),
            new("Disabled", previous.Disabled, current.Disabled)
        ]);

    public static IReadOnlyCollection<BusinessAuditChange> GetSaleChanges(Prodaja previous, Prodaja current) =>
        KeepChanged(
        [
            new("Product ID", previous.TepihId, current.TepihId),
            new("Customer", previous.CustomerFullName, current.CustomerFullName),
            new("Sale Time", previous.VrijemeProdaje, current.VrijemeProdaje),
            new("Quantity", previous.Quantity, current.Quantity),
            new("Price", previous.Price, current.Price),
            new("Rabat", previous.Rabat, current.Rabat),
            new("Custom Width", previous.CustomWidth, current.CustomWidth),
            new("Custom Length", previous.CustomLength, current.CustomLength),
            new("Consumed Length", previous.ConsumedLength, current.ConsumedLength),
            new("Planned Payment Type", previous.PlannedPaymentType, current.PlannedPaymentType),
            new("Seller", previous.Prodavac, current.Prodavac),
            new("Disabled", previous.Disabled, current.Disabled)
        ]);

    private static IReadOnlyCollection<BusinessAuditChange> KeepChanged(IEnumerable<BusinessAuditChange> changes) =>
        changes.Where(change => !Equals(change.PreviousValue, change.CurrentValue)).ToList();

    private void Write(string action, string details) =>
        _logger.LogInformation("{AuditAction} | {AuditDetails}", action, details);

    private static string DescribeProduct(Tepih product) =>
        string.Join(
            "; ",
            $"Product ID: {product.Id}",
            $"Product Number: {FormatValue(product.ProductNumber)}",
            $"Name: {FormatValue(product.Name)}",
            $"Model: {FormatValue(product.Model)}",
            $"Color: {FormatValue(product.Color)}",
            $"Size: {FormatSize(product.Width, product.Length)}",
            $"Quantity: {product.Quantity}",
            $"Price: {FormatValue(product.Price)}",
            $"Warehouse: {FormatValue(product.Warehouse)}",
            $"Type: {FormatProductType(product)}");

    private static string DescribeDzak(Dzak dzak) =>
        string.Join(
            "; ",
            $"Dzak ID: {dzak.Id}",
            $"Product ID: {dzak.TepihId}",
            $"Sacks: {dzak.Sacks}",
            $"Quantity per sack: {dzak.Quantity}",
            $"Sack Capacity: {dzak.SackCapacity}",
            $"Warehouse: {FormatValue(dzak.Warehouse)}");

    private static string DescribeSale(Prodaja sale)
    {
        var allocationSummary = sale.DzakAllocations.Count == 0
            ? string.Empty
            : $"; Dzak allocations: {string.Join(", ", sale.DzakAllocations.Select(allocation => $"Dzak {allocation.SourceDzakId}: {allocation.Amount}"))}";

        return string.Join(
                   "; ",
                   $"Sale ID: {sale.Id}",
                   $"Product ID: {sale.TepihId}",
                   $"Customer: {FormatValue(sale.CustomerFullName)}",
                   $"Sale Time: {FormatValue(sale.VrijemeProdaje)}",
                   $"Quantity: {sale.Quantity}",
                   $"Price: {FormatValue(sale.Price)}",
                   $"Rabat: {FormatValue(sale.Rabat)}",
                   $"Seller: {FormatValue(sale.Prodavac)}") + allocationSummary;
    }

    private static string DescribeChanges(IEnumerable<BusinessAuditChange> changes) =>
        string.Join(
            "; ",
            changes.Select(change =>
                $"{change.Property}: {FormatValue(change.PreviousValue)} -> {FormatValue(change.CurrentValue)}"));

    private static string FormatProductType(Tepih product) =>
        product.PoMjeri ? "Per measure" : product.PerM2 ? "Per m2" : "Per unit";

    private static string FormatSize(int? width, int? length) =>
        width.HasValue && length.HasValue
            ? $"{width.Value}x{length.Value}"
            : "-";

    private static string FormatValue(object? value) =>
        value switch
        {
            null => "-",
            string text when string.IsNullOrWhiteSpace(text) => "-",
            string text => Truncate(text.Trim()),
            decimal number => number.ToString("0.00", CultureInfo.InvariantCulture),
            DateTime dateTime => dateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            bool boolean => boolean ? "True" : "False",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "-"
        };

    private static string Truncate(string value) =>
        value.Length <= 180 ? value : string.Concat(value.AsSpan(0, 177), "...");
}
