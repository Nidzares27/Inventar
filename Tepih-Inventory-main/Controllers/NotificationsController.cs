using Inventar.Data;
using Inventar.Helpers;
using Inventar.Models;
using Inventar.Services;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace Inventar.Controllers
{
    [Authorize(Roles = "admin,superadmin")]
    public class NotificationsController : Controller
    {
        private readonly IAdminNotificationService _notificationService;
        private readonly ApplicationDbContext _context;

        public NotificationsController(
            IAdminNotificationService notificationService,
            ApplicationDbContext context)
        {
            _notificationService = notificationService;
            _context = context;
        }

        [HttpGet]
        public async Task<IActionResult> Unread(CancellationToken cancellationToken)
        {
            try
            {
                var feed = await _notificationService.GetFeedAsync(cancellationToken);
                return Json(new
                {
                    count = feed.UnreadCount,
                    notifications = feed.Notifications.Select(notification => new
                    {
                        notification.Id,
                        type = notification.Type,
                        isRead = notification.ReadUtc.HasValue,
                        title = GetTitle(notification.Type),
                        detail = GetDetail(notification),
                        openUrl = Url.Action(nameof(Open), new { id = notification.Id })
                    })
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return NoContent();
            }
            catch (SqlException ex) when (
                cancellationToken.IsCancellationRequested &&
                ex.Message.Contains("Operation cancelled by user", StringComparison.OrdinalIgnoreCase))
            {
                return NoContent();
            }
        }

        [HttpGet]
        public async Task<IActionResult> Open(int id, CancellationToken cancellationToken)
        {
            var notification = await _notificationService.MarkReadAsync(id, cancellationToken);
            if (notification == null)
            {
                return NotFound();
            }

            return LocalRedirect(await GetTargetUrlAsync(notification, cancellationToken));
        }

        private async Task<string> GetTargetUrlAsync(
            AdminNotification notification,
            CancellationToken cancellationToken)
        {
            if (notification.Type is AdminNotificationTypes.NegativeProductQuantity or AdminNotificationTypes.ZeroProductQuantity)
            {
                return Url.Action("Edit", "InventoryItem", new
                {
                    id = notification.TepihId,
                    notification = "quantity"
                })
                    ?? Url.Action("Index", "InventoryItem")
                    ?? "/InventoryItem";
            }

            if (notification.Type == AdminNotificationTypes.ZeroProductGroupQuantity)
            {
                return Url.Action("Index", "InventoryItem", new
                {
                    filterProductNumber = notification.ProductNumber,
                    filterProductName = notification.ProductName
                })
                    ?? Url.Action("Index", "InventoryItem")
                    ?? "/InventoryItem";
            }

            if (notification.Type == AdminNotificationTypes.ZeroProductGroupPrice)
            {
                var sourceProduct = notification.TepihId.HasValue
                    ? await _context.Tepisi
                        .AsNoTracking()
                        .Where(product => product.Id == notification.TepihId.Value)
                        .Select(product => new
                        {
                            product.ProductNumber,
                            product.Name,
                            product.PerM2,
                            product.PoMjeri,
                            product.Width,
                            product.Length
                        })
                        .FirstOrDefaultAsync(cancellationToken)
                    : null;
                var isUnitPriceGroup = sourceProduct != null &&
                    ProductPriceGroupHelper.IsPerUnit(sourceProduct.PerM2, sourceProduct.PoMjeri);
                var productSize = sourceProduct == null
                    ? null
                    : ProductPriceGroupHelper.GetSizeKey(
                        sourceProduct.PerM2,
                        sourceProduct.PoMjeri,
                        sourceProduct.Width,
                        sourceProduct.Length);

                return Url.Action("GeneralPrices", "InventoryReports", new
                {
                    highlightProductNumber = sourceProduct?.ProductNumber ?? notification.ProductNumber,
                    highlightProductName = sourceProduct?.Name ?? notification.ProductName,
                    highlightProductSize = productSize,
                    highlightIsUnitPriceGroup = isUnitPriceGroup,
                    highlightField = "price"
                })
                    ?? Url.Action("Index", "InventoryItem")
                    ?? "/InventoryItem";
            }

            if (notification.Type == AdminNotificationTypes.ProductReturn)
            {
                if (!notification.SaleTime.HasValue)
                {
                    return Url.Action("Edit", "InventoryItem", new { id = notification.TepihId })
                        ?? Url.Action("Index", "InventoryItem")
                        ?? "/InventoryItem";
                }

                return Url.Action("Details", "Sales", new
                {
                    customer = notification.CustomerFullName,
                    saleTime = notification.SaleTime,
                    groupByDay = false,
                    detailsView = "nested"
                }) ?? Url.Action("Index", "Sales") ?? "/Sales";
            }

            var isReservationNotification = notification.Type == AdminNotificationTypes.EmployeeReservationChanged;

            return Url.Action("Details", "Sales", new
            {
                customer = notification.CustomerFullName,
                saleTime = notification.SaleTime,
                groupByDay = false,
                highlightSaleId = notification.Type is AdminNotificationTypes.ZeroSoldProductTotal or
                    AdminNotificationTypes.EmployeeSaleQuantityChanged or
                    AdminNotificationTypes.EmployeeReservationChanged
                    ? notification.ProdajaId
                    : null,
                highlightGroupedTotal = notification.Type == AdminNotificationTypes.ZeroGroupedSaleTotal,
                isReservation = isReservationNotification,
                detailsView = "detailed"
            }) ?? Url.Action("Index", "Sales") ?? "/Sales";
        }

        private static string GetTitle(string notificationType) => notificationType switch
        {
            AdminNotificationTypes.NegativeProductQuantity => GetLocalizedText(
                "NotificationNegativeProductQuantity",
                "Negative product quantity"),
            AdminNotificationTypes.ZeroProductQuantity => GetLocalizedText(
                "NotificationZeroProductQuantity",
                "Product quantity is 0"),
            AdminNotificationTypes.ZeroProductGroupQuantity => GetLocalizedText(
                "NotificationZeroProductGroupQuantity",
                "Product group quantity is 0"),
            AdminNotificationTypes.ZeroProductGroupPrice => GetLocalizedText(
                "NotificationZeroProductGroupPrice",
                "Product group price is 0"),
            AdminNotificationTypes.ZeroGroupedSaleTotal => GetLocalizedText(
                "NotificationZeroGroupedSaleTotal",
                "Grouped sale total is 0"),
            AdminNotificationTypes.ZeroSoldProductTotal => GetLocalizedText(
                "NotificationZeroSoldProductTotal",
                "Sold product total is 0"),
            AdminNotificationTypes.ProductReturn => GetLocalizedText(
                "NotificationProductReturn",
                "Products returned"),
            AdminNotificationTypes.EmployeeSaleQuantityChanged => GetLocalizedText(
                "NotificationEmployeeSaleQuantityChanged",
                "Employee changed sold-product quantity"),
            AdminNotificationTypes.EmployeeSaleAddedToExistingGroup => GetLocalizedText(
                "NotificationEmployeeSaleAddedToExistingGroup",
                "Employee added products to an existing sale"),
            AdminNotificationTypes.EmployeeReservationChanged => GetLocalizedText(
                "NotificationEmployeeReservationChanged",
                "Employee changed reservation"),
            AdminNotificationTypes.EmployeeReservationMovedToSales => GetLocalizedText(
                "NotificationEmployeeReservationMovedToSales",
                "Employee moved reservation to sales"),
            _ => GetLocalizedText("Notifications", "Notifications")
        };

        private static string GetDetail(AdminNotification notification)
        {
            if (notification.Type is AdminNotificationTypes.EmployeeSaleQuantityChanged or
                AdminNotificationTypes.EmployeeSaleAddedToExistingGroup or
                AdminNotificationTypes.EmployeeReservationChanged or
                AdminNotificationTypes.EmployeeReservationMovedToSales)
            {
                var product = string.IsNullOrWhiteSpace(notification.ProductName)
                    ? string.Empty
                    : string.IsNullOrWhiteSpace(notification.ProductNumber)
                        ? notification.ProductName
                        : $"{notification.ProductName} ({notification.ProductNumber})";
                var actor = string.IsNullOrWhiteSpace(notification.ActorFullName)
                    ? string.Empty
                    : $"{notification.ActorFullName}: ";
                var change = notification.Details ?? string.Empty;
                var saleReference = !string.IsNullOrWhiteSpace(notification.CustomerFullName) && notification.SaleTime.HasValue
                    ? $"{notification.CustomerFullName} - {notification.SaleTime.Value.ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.CurrentCulture)}"
                    : string.Empty;

                return string.Join(" | ", new[] { actor + product, change, saleReference }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
            }

            if (notification.Type == AdminNotificationTypes.ProductReturn)
            {
                var product = string.IsNullOrWhiteSpace(notification.ProductName)
                    ? string.Empty
                    : string.IsNullOrWhiteSpace(notification.ProductNumber)
                        ? notification.ProductName
                        : $"{notification.ProductName} ({notification.ProductNumber})";
                var hasReturnedQuantity = int.TryParse(
                    notification.Details,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var quantity)
                    && quantity > 0;
                var returnTime = notification.CreatedUtc
                    .ToLocalTime()
                    .ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.CurrentCulture);
                var returnDetails = hasReturnedQuantity
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        GetLocalizedText(
                            "NotificationProductReturnDetails",
                            "Quantity returned: {0} | Return time: {1}"),
                        quantity.ToString(CultureInfo.CurrentCulture),
                        returnTime)
                    : returnTime;

                return string.Join(" | ", new[] { notification.CustomerFullName, product, returnDetails }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
            }

            if (!string.IsNullOrWhiteSpace(notification.ProductName))
            {
                return string.IsNullOrWhiteSpace(notification.ProductNumber)
                    ? notification.ProductName
                    : $"{notification.ProductName} ({notification.ProductNumber})";
            }

            if (!string.IsNullOrWhiteSpace(notification.CustomerFullName) && notification.SaleTime.HasValue)
            {
                return $"{notification.CustomerFullName} - {notification.SaleTime.Value.ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.CurrentCulture)}";
            }

            return string.Empty;
        }

        private static string GetLocalizedText(string resourceKey, string fallback) =>
            Inventar.Resources.Resource.ResourceManager.GetString(resourceKey, CultureInfo.CurrentUICulture) ?? fallback;
    }
}
