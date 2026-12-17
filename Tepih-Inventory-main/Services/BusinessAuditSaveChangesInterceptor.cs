using System.Runtime.CompilerServices;
using Inventar.Interfaces;
using Inventar.Models;
using Inventar.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Inventar.Services;

public sealed class BusinessAuditSaveChangesInterceptor : SaveChangesInterceptor
{
    private readonly IBusinessAuditLogger _auditLogger;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ConditionalWeakTable<DbContext, List<PendingAuditEvent>> _pendingEvents = new();

    public BusinessAuditSaveChangesInterceptor(
        IBusinessAuditLogger auditLogger,
        IHttpContextAccessor httpContextAccessor)
    {
        _auditLogger = auditLogger;
        _httpContextAccessor = httpContextAccessor;
    }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        CaptureChanges(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        CaptureChanges(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        WriteCapturedChanges(eventData.Context);
        return base.SavedChanges(eventData, result);
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        WriteCapturedChanges(eventData.Context);
        return await base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        DiscardCapturedChanges(eventData.Context);
        base.SaveChangesFailed(eventData);
    }

    public override async Task SaveChangesFailedAsync(
        DbContextErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        DiscardCapturedChanges(eventData.Context);
        await base.SaveChangesFailedAsync(eventData, cancellationToken);
    }

    private void CaptureChanges(DbContext? context)
    {
        if (context == null)
        {
            return;
        }

        _pendingEvents.Remove(context);
        var events = new List<PendingAuditEvent>();

        foreach (var entry in context.ChangeTracker.Entries())
        {
            switch (entry.Entity)
            {
                case Tepih product:
                    CaptureProductChange(entry, product, events);
                    break;
                case Dzak dzak:
                    CaptureDzakChange(entry, dzak, events);
                    break;
                case Prodaja sale:
                    CaptureSaleChange(entry, sale, events);
                    break;
            }
        }

        if (events.Count > 0)
        {
            _pendingEvents.Add(context, events);
        }
    }

    private void CaptureProductChange(EntityEntry entry, Tepih product, ICollection<PendingAuditEvent> events)
    {
        switch (entry.State)
        {
            case EntityState.Added:
                events.Add(new PendingAuditEvent(() => _auditLogger.LogProductCreated(product)));
                break;
            case EntityState.Deleted:
                events.Add(new PendingAuditEvent(() => _auditLogger.LogProductDeleted(product)));
                break;
            case EntityState.Modified:
            {
                var changes = GetChanges(entry, ProductPropertyNames);
                if (changes.Count == 0)
                {
                    return;
                }

                var wasDisabled = GetOriginalBool(entry, nameof(Tepih.Disabled));
                var isDisabled = product.Disabled;
                events.Add(new PendingAuditEvent(() =>
                {
                    if (!wasDisabled && isDisabled)
                    {
                        _auditLogger.LogProductDeleted(product);
                        return;
                    }

                    _auditLogger.LogProductChanged(product, changes);
                }));
                break;
            }
        }
    }

    private void CaptureDzakChange(EntityEntry entry, Dzak dzak, ICollection<PendingAuditEvent> events)
    {
        switch (entry.State)
        {
            case EntityState.Added:
                events.Add(new PendingAuditEvent(() => _auditLogger.LogDzakCreated(dzak)));
                break;
            case EntityState.Deleted:
                events.Add(new PendingAuditEvent(() => _auditLogger.LogDzakDeleted(dzak)));
                break;
            case EntityState.Modified:
            {
                var changes = GetChanges(entry, DzakPropertyNames);
                if (changes.Count > 0)
                {
                    var action = ResolveDzakAction();
                    events.Add(new PendingAuditEvent(() => _auditLogger.LogDzakChanged(dzak, changes, action)));
                }

                break;
            }
        }
    }

    private void CaptureSaleChange(EntityEntry entry, Prodaja sale, ICollection<PendingAuditEvent> events)
    {
        switch (entry.State)
        {
            case EntityState.Added:
            {
                var addedToExistingGroupedSale = IsAddingSaleToExistingGroup();
                events.Add(new PendingAuditEvent(() => _auditLogger.LogSaleCreated(sale, addedToExistingGroupedSale)));
                break;
            }
            case EntityState.Deleted:
                events.Add(new PendingAuditEvent(() => _auditLogger.LogSaleDeleted(sale)));
                break;
            case EntityState.Modified:
            {
                var changes = GetChanges(entry, SalePropertyNames);
                if (changes.Count == 0)
                {
                    return;
                }

                var wasDisabled = GetOriginalBool(entry, nameof(Prodaja.Disabled));
                var isDisabled = sale.Disabled;
                events.Add(new PendingAuditEvent(() =>
                {
                    if (!wasDisabled && isDisabled)
                    {
                        _auditLogger.LogSaleDeleted(sale);
                        return;
                    }

                    _auditLogger.LogSaleChanged(sale, changes);
                }));
                break;
            }
        }
    }

    private void WriteCapturedChanges(DbContext? context)
    {
        if (context == null || !_pendingEvents.TryGetValue(context, out var events))
        {
            return;
        }

        _pendingEvents.Remove(context);
        foreach (var auditEvent in events)
        {
            auditEvent.Write();
        }
    }

    private void DiscardCapturedChanges(DbContext? context)
    {
        if (context != null)
        {
            _pendingEvents.Remove(context);
        }
    }

    private static IReadOnlyCollection<BusinessAuditChange> GetChanges(
        EntityEntry entry,
        IReadOnlyDictionary<string, string> propertyNames)
    {
        return entry.Properties
            .Where(property =>
                propertyNames.TryGetValue(property.Metadata.Name, out _) &&
                !Equals(property.OriginalValue, property.CurrentValue))
            .Select(property => new BusinessAuditChange(
                propertyNames[property.Metadata.Name],
                property.OriginalValue,
                property.CurrentValue))
            .ToList();
    }

    private static bool GetOriginalBool(EntityEntry entry, string propertyName) =>
        entry.Property(propertyName).OriginalValue is true;

    private string ResolveDzakAction()
    {
        var requestPath = _httpContextAccessor.HttpContext?.Request.Path.Value ?? string.Empty;
        if (requestPath.EndsWith("/EmptyDzak", StringComparison.OrdinalIgnoreCase))
        {
            return "Dzak emptied";
        }

        return requestPath.EndsWith("/ScannedProductsToBePurchased", StringComparison.OrdinalIgnoreCase)
            ? "Dzak adjusted during sale"
            : "Dzak edited";
    }

    private bool IsAddingSaleToExistingGroup()
    {
        var context = _httpContextAccessor.HttpContext;
        var requestPath = context?.Request.Path.Value;
        if (context == null ||
            string.IsNullOrWhiteSpace(requestPath) ||
            !requestPath.EndsWith("/ScannedProductsToBePurchased", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            return SaleEditSession.Get(context.Session) != null;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private sealed record PendingAuditEvent(Action Write);

    private static readonly IReadOnlyDictionary<string, string> ProductPropertyNames = new Dictionary<string, string>
    {
        [nameof(Tepih.ProductNumber)] = "Product Number",
        [nameof(Tepih.Name)] = "Name",
        [nameof(Tepih.Model)] = "Model",
        [nameof(Tepih.BroaderCategory)] = "Broader Category",
        [nameof(Tepih.NarrowerCategory)] = "Narrower Category",
        [nameof(Tepih.Shape)] = "Shape",
        [nameof(Tepih.Warehouse)] = "Warehouse",
        [nameof(Tepih.DateTime)] = "Date and Time",
        [nameof(Tepih.Quantity)] = "Quantity",
        [nameof(Tepih.Length)] = "Length",
        [nameof(Tepih.Width)] = "Width",
        [nameof(Tepih.Color)] = "Color",
        [nameof(Tepih.Price)] = "Price",
        [nameof(Tepih.GeneralRabat)] = "General Rabat",
        [nameof(Tepih.OnlinePrice)] = "Online Price",
        [nameof(Tepih.PerM2)] = "Per m2",
        [nameof(Tepih.PoMjeri)] = "Per measure",
        [nameof(Tepih.UnID)] = "UnID",
        [nameof(Tepih.Description)] = "Description",
        [nameof(Tepih.ShortDescription)] = "Short Description",
        [nameof(Tepih.SeoTitle)] = "SEO Title",
        [nameof(Tepih.SeoDescription)] = "SEO Description",
        [nameof(Tepih.Slug)] = "Slug",
        [nameof(Tepih.IsPublished)] = "Published",
        [nameof(Tepih.ReservedQuantity)] = "Reserved Quantity",
        [nameof(Tepih.Disabled)] = "Disabled"
    };

    private static readonly IReadOnlyDictionary<string, string> DzakPropertyNames = new Dictionary<string, string>
    {
        [nameof(Dzak.TepihId)] = "Product ID",
        [nameof(Dzak.Sacks)] = "Sacks",
        [nameof(Dzak.Quantity)] = "Quantity per sack",
        [nameof(Dzak.SackCapacity)] = "Sack Capacity",
        [nameof(Dzak.Warehouse)] = "Warehouse"
    };

    private static readonly IReadOnlyDictionary<string, string> SalePropertyNames = new Dictionary<string, string>
    {
        [nameof(Prodaja.TepihId)] = "Product ID",
        [nameof(Prodaja.CustomerFullName)] = "Customer",
        [nameof(Prodaja.VrijemeProdaje)] = "Sale Time",
        [nameof(Prodaja.Quantity)] = "Quantity",
        [nameof(Prodaja.Price)] = "Price",
        [nameof(Prodaja.Rabat)] = "Rabat",
        [nameof(Prodaja.CustomWidth)] = "Custom Width",
        [nameof(Prodaja.CustomLength)] = "Custom Length",
        [nameof(Prodaja.ConsumedLength)] = "Consumed Length",
        [nameof(Prodaja.PlannedPaymentType)] = "Planned Payment Type",
        [nameof(Prodaja.Prodavac)] = "Seller",
        [nameof(Prodaja.Disabled)] = "Disabled"
    };
}
