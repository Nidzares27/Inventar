using Inventar.Data;
using Inventar.Helpers;
using Inventar.Models;
using Inventar.Utils;
using Microsoft.EntityFrameworkCore;

namespace Inventar.Services
{
    public static class AdminNotificationTypes
    {
        public const string NegativeProductQuantity = "negative-product-quantity";
        public const string ZeroProductQuantity = "zero-product-quantity";
        public const string ZeroProductGroupQuantity = "zero-product-group-quantity";
        public const string ZeroProductGroupPrice = "zero-product-group-price";
        public const string ZeroGroupedSaleTotal = "zero-grouped-sale-total";
        public const string ZeroSoldProductTotal = "zero-sold-product-total";
        public const string ProductReturn = "product-return";
        public const string EmployeeSaleQuantityChanged = "employee-sale-quantity-changed";
        public const string EmployeeSaleAddedToExistingGroup = "employee-sale-added-to-group";
        public const string EmployeeReservationChanged = "employee-reservation-changed";
        public const string EmployeeReservationMovedToSales = "employee-reservation-moved-to-sales";
    }

    public interface IAdminNotificationService
    {
        Task<AdminNotificationFeed> GetFeedAsync(CancellationToken cancellationToken = default);
        Task<AdminNotification?> MarkReadAsync(int notificationId, CancellationToken cancellationToken = default);
    }

    public sealed record AdminNotificationFeed(
        IReadOnlyList<AdminNotification> Notifications,
        int UnreadCount);

    public sealed class AdminNotificationService : IAdminNotificationService
    {
        private static readonly TimeSpan OpenedNotificationRetention = TimeSpan.FromDays(7);
        private static readonly string[] PersistentEventTypes =
        [
            AdminNotificationTypes.ProductReturn,
            AdminNotificationTypes.EmployeeSaleQuantityChanged,
            AdminNotificationTypes.EmployeeSaleAddedToExistingGroup,
            AdminNotificationTypes.EmployeeReservationChanged,
            AdminNotificationTypes.EmployeeReservationMovedToSales
        ];
        // Every bell refresh reconciles notification rows. Serializing the refresh avoids
        // concurrent cleanup commands from separate admin tabs working on the same rows.
        private static readonly SemaphoreSlim FeedRefreshGate = new(1, 1);
        private readonly ApplicationDbContext _context;

        public AdminNotificationService(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<AdminNotificationFeed> GetFeedAsync(CancellationToken cancellationToken = default)
        {
            await FeedRefreshGate.WaitAsync(cancellationToken);
            try
            {
                var candidates = await BuildCandidatesAsync(cancellationToken);
                var candidateKeys = candidates
                    .Select(candidate => candidate.NotificationKey)
                    .ToList();
                var nowUtc = DateTime.UtcNow;
                var openedRetentionCutoff = nowUtc.Subtract(OpenedNotificationRetention);
                var persistentEventRetentionCutoff = nowUtc.Subtract(OpenedNotificationRetention);

                // Unread notifications reflect current issues. Opened notifications remain as a
                // neutral history item for seven days, even if the underlying issue is resolved.
                await _context.AdminNotifications
                    .Where(notification =>
                        (PersistentEventTypes.Contains(notification.Type) &&
                         notification.CreatedUtc < persistentEventRetentionCutoff) ||
                        (!PersistentEventTypes.Contains(notification.Type) &&
                         !notification.ReadUtc.HasValue &&
                         !candidateKeys.Contains(notification.NotificationKey)) ||
                        (notification.ReadUtc.HasValue && notification.ReadUtc.Value < openedRetentionCutoff))
                    .ExecuteDeleteAsync(cancellationToken);

                var knownKeys = await _context.AdminNotifications
                    .AsNoTracking()
                    .Where(notification => candidateKeys.Contains(notification.NotificationKey))
                    .Select(notification => notification.NotificationKey)
                    .ToListAsync(cancellationToken);
                var knownKeySet = knownKeys.ToHashSet(StringComparer.Ordinal);
                var newNotifications = candidates
                    .Where(candidate => !knownKeySet.Contains(candidate.NotificationKey))
                    .Select(candidate => candidate.ToEntity(nowUtc))
                    .ToList();

                if (newNotifications.Count > 0)
                {
                    _context.AdminNotifications.AddRange(newNotifications);
                    try
                    {
                        await _context.SaveChangesAsync(cancellationToken);
                    }
                    catch (DbUpdateException)
                    {
                        // Two administrators may refresh the bell together. The unique index
                        // keeps one copy, while the next query returns that shared notification.
                        _context.ChangeTracker.Clear();
                    }
                }

                var notifications = await _context.AdminNotifications
                    .AsNoTracking()
                    .Where(notification =>
                        (PersistentEventTypes.Contains(notification.Type) &&
                         notification.CreatedUtc >= persistentEventRetentionCutoff) ||
                        (!PersistentEventTypes.Contains(notification.Type) &&
                         !notification.ReadUtc.HasValue && candidateKeys.Contains(notification.NotificationKey)) ||
                        (notification.ReadUtc.HasValue && notification.ReadUtc.Value >= openedRetentionCutoff))
                    .OrderBy(notification => notification.ReadUtc.HasValue)
                    .ThenByDescending(notification => notification.CreatedUtc)
                    .ThenByDescending(notification => notification.Id)
                    .ToListAsync(cancellationToken);

                return new AdminNotificationFeed(
                    notifications,
                    notifications.Count(notification => !notification.ReadUtc.HasValue));
            }
            finally
            {
                FeedRefreshGate.Release();
            }
        }

        public async Task<AdminNotification?> MarkReadAsync(
            int notificationId,
            CancellationToken cancellationToken = default)
        {
            var notification = await _context.AdminNotifications
                .FirstOrDefaultAsync(item => item.Id == notificationId, cancellationToken);
            if (notification == null)
            {
                return null;
            }

            if (!notification.ReadUtc.HasValue)
            {
                notification.ReadUtc = DateTime.UtcNow;
                await _context.SaveChangesAsync(cancellationToken);
            }

            return notification;
        }

        private async Task<IReadOnlyList<NotificationCandidate>> BuildCandidatesAsync(
            CancellationToken cancellationToken)
        {
            var candidates = new List<NotificationCandidate>();
            var products = await _context.Tepisi
                .AsNoTracking()
                .Include(product => product.Dzaks)
                .Where(product => !product.Disabled)
                .OrderBy(product => product.Id)
                .ToListAsync(cancellationToken);

            foreach (var product in products)
            {
                var effectiveQuantity = (long)product.Quantity + product.Dzaks.Sum(dzak => (long)dzak.Sacks * dzak.Quantity);
                var productReference = new ProductReference(product.Id, product.Name, product.ProductNumber);
                if (effectiveQuantity < 0)
                {
                    candidates.Add(CreateProductCandidate(
                        $"negative-product-quantity:{product.Id}:{effectiveQuantity}",
                        AdminNotificationTypes.NegativeProductQuantity,
                        productReference));
                }
                else if (effectiveQuantity == 0)
                {
                    candidates.Add(CreateProductCandidate(
                        $"zero-product-quantity:{product.Id}",
                        AdminNotificationTypes.ZeroProductQuantity,
                        productReference));
                }
            }

            foreach (var group in products.GroupBy(BuildProductGroupKey, StringComparer.Ordinal))
            {
                var representative = group.First();
                var totalQuantity = group.Sum(product =>
                    (long)product.Quantity + product.Dzaks.Sum(dzak => (long)dzak.Sacks * dzak.Quantity));
                var groupReference = new ProductReference(
                    representative.Id,
                    representative.Name,
                    representative.ProductNumber);

                if (totalQuantity == 0)
                {
                    candidates.Add(CreateProductCandidate(
                        $"zero-product-group-quantity:{group.Key}",
                        AdminNotificationTypes.ZeroProductGroupQuantity,
                        groupReference));
                }
            }

            // Price groups distinguish per-unit products by size, exactly as General Prices does.
            // Quantity groups intentionally stay broader: Product Number + Name.
            foreach (var group in products.GroupBy(BuildProductPriceGroupKey, StringComparer.Ordinal))
            {
                var representative = group.First();
                if (representative.Price != 0m)
                {
                    continue;
                }

                candidates.Add(CreateProductCandidate(
                    $"zero-product-group-price:{group.Key}",
                    AdminNotificationTypes.ZeroProductGroupPrice,
                    new ProductReference(
                        representative.Id,
                        representative.Name,
                        representative.ProductNumber)));
            }

            // This flag was introduced as a forward-only marker, so older sales stay out of these alerts.
            var eligibleSales = await _context.Prodaje
                .AsNoTracking()
                .Include(sale => sale.Tepih)
                .Where(sale => !sale.Disabled && sale.IsDiaryAlertEligible)
                .ToListAsync(cancellationToken);

            foreach (var sale in eligibleSales.Where(sale => sale.Tepih != null))
            {
                if (GetSaleTotal(sale) != 0m)
                {
                    continue;
                }

                candidates.Add(new NotificationCandidate(
                    $"zero-sold-product-total:{sale.Id}",
                    AdminNotificationTypes.ZeroSoldProductTotal,
                    sale.TepihId,
                    sale.Id,
                    sale.CustomerFullName,
                    sale.VrijemeProdaje,
                    sale.Tepih.Name,
                    sale.Tepih.ProductNumber));
            }

            foreach (var groupedSale in eligibleSales
                         .Where(sale => sale.Tepih != null && !string.IsNullOrWhiteSpace(sale.CustomerFullName))
                         .GroupBy(sale => new { Customer = sale.CustomerFullName.Trim(), sale.VrijemeProdaje }))
            {
                if (groupedSale.Sum(GetSaleTotal) != 0m)
                {
                    continue;
                }

                var representative = groupedSale.First();
                var customerKey = groupedSale.Key.Customer.ToUpperInvariant();
                candidates.Add(new NotificationCandidate(
                    $"zero-grouped-sale-total:{customerKey}:{groupedSale.Key.VrijemeProdaje.Ticks}",
                    AdminNotificationTypes.ZeroGroupedSaleTotal,
                    representative.TepihId,
                    representative.Id,
                    groupedSale.Key.Customer,
                    groupedSale.Key.VrijemeProdaje,
                    null,
                    null));
            }

            return candidates;
        }

        private static NotificationCandidate CreateProductCandidate(
            string notificationKey,
            string type,
            ProductReference product) =>
            new(
                notificationKey,
                type,
                product.Id,
                null,
                null,
                null,
                product.Name,
                product.ProductNumber);

        private static string BuildProductGroupKey(Tepih product) =>
            $"{product.ProductNumber?.Trim().ToUpperInvariant()}|{product.Name?.Trim().ToUpperInvariant()}";

        private static string BuildProductPriceGroupKey(Tepih product)
        {
            var sizeKey = ProductPriceGroupHelper.GetSizeKey(
                product.PerM2,
                product.PoMjeri,
                product.Width,
                product.Length);
            return $"{BuildProductGroupKey(product)}|{sizeKey ?? "M2"}";
        }

        private static decimal GetSaleTotal(Prodaja sale) =>
            sale.DirectSaleOriginalTotal ?? InventoryPricingHelper.CalculateDiscountedLineTotal(
                sale.Tepih.PerM2,
                sale.Tepih.PoMjeri,
                sale.Price,
                PoMjeriHelper.GetEffectiveWidth(sale.Tepih, sale),
                PoMjeriHelper.GetEffectiveLength(sale.Tepih, sale),
                sale.Quantity,
                sale.Rabat);

        private sealed record ProductReference(int Id, string? Name, string? ProductNumber);

        private sealed record NotificationCandidate(
            string NotificationKey,
            string Type,
            int? TepihId,
            int? ProdajaId,
            string? CustomerFullName,
            DateTime? SaleTime,
            string? ProductName,
            string? ProductNumber)
        {
            public AdminNotification ToEntity(DateTime createdUtc) => new()
            {
                NotificationKey = NotificationKey,
                Type = Type,
                TepihId = TepihId,
                ProdajaId = ProdajaId,
                CustomerFullName = CustomerFullName,
                SaleTime = SaleTime,
                ProductName = ProductName,
                ProductNumber = ProductNumber,
                CreatedUtc = createdUtc
            };
        }
    }
}
