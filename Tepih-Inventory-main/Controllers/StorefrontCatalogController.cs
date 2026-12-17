using Inventar.Data;
using Inventar.Interfaces;
using Inventar.Models;
using Inventar.Services;
using Inventar.Utils;
using Inventar.ViewModels.Inventory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Inventar.Controllers
{
    [Authorize(Roles = "admin,superadmin,employee")]
    public class StorefrontCatalogController : Controller
    {
        private readonly ITepihRepository _tepihRepository;
        private readonly ApplicationDbContext _context;
        private readonly IPhotoService _photoService;
        private readonly ILogger<StorefrontCatalogController> _logger;
        private readonly IWebHostEnvironment _env;
        private readonly IBusinessAuditLogger _businessAuditLogger;
        private readonly IRazorPartialRenderer _razorPartialRenderer;

        public StorefrontCatalogController(
            ITepihRepository tepihRepository,
            ApplicationDbContext context,
            IPhotoService photoService,
            ILogger<StorefrontCatalogController> logger,
            IWebHostEnvironment env,
            IBusinessAuditLogger businessAuditLogger,
            IRazorPartialRenderer razorPartialRenderer)
        {
            _tepihRepository = tepihRepository;
            _context = context;
            _photoService = photoService;
            _logger = logger;
            _env = env;
            _businessAuditLogger = businessAuditLogger;
            _razorPartialRenderer = razorPartialRenderer;
        }

        public IActionResult Index()
        {
            try
            {
                return View(Enumerable.Empty<Tepih>());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading storefront catalog admin.");
                return RedirectToAction("Index", "Home");
            }
        }

        [HttpGet]
        public async Task<IActionResult> IndexTableData([FromQuery] StorefrontCatalogTableRequestViewModel request)
        {
            try
            {
                var isAdminLike = User.IsInRole("admin") || User.IsInRole("superadmin");
                var isEmployee = User.IsInRole("employee");
                var products = ((await _tepihRepository.GetAllUndisabledAsync())?.ToList() ?? new List<Tepih>());
                TextEncodingHelper.DecodeProductsForDisplay(products);
                var recordsTotal = products.Count;

                products = products.Where(product =>
                    MatchesStorefrontWarehouseFilter(product.Warehouse, request.IncludeKasmir, request.IncludeNagrada) &&
                    MatchesStorefrontTypeFilter(product, request.IncludeUnit, request.IncludeM2) &&
                    MatchesStorefrontFilter(product.Id.ToString(), request.FilterId) &&
                    MatchesStorefrontFilter(product.ProductNumber, request.FilterProductNumber) &&
                    MatchesStorefrontFilter(product.Name, request.FilterName) &&
                    MatchesStorefrontFilter(product.Model, request.FilterModel) &&
                    MatchesStorefrontFilter(product.Color, request.FilterColor) &&
                    MatchesStorefrontFilter(FormatStorefrontSize(product), request.FilterSize) &&
                    MatchesStorefrontFilter($"{product.Price:0.00} €", request.FilterPrice) &&
                    MatchesStorefrontFilter($"{(product.OnlinePrice ?? product.Price):0.00} €", request.FilterOnlinePrice) &&
                    MatchesStorefrontFilter(product.UnID, request.FilterUnId) &&
                    MatchesStorefrontFilter(product.IsPublished ? "Yes" : "No", request.FilterPublished) &&
                    MatchesExactStorefrontFilter(product.ProductNumber, request.ExactProductNumber) &&
                    MatchesExactStorefrontFilter(product.Name, request.ExactName) &&
                    MatchesExactStorefrontFilter(product.Model, request.ExactModel) &&
                    MatchesExactStorefrontFilter(product.Color, request.ExactColor))
                    .ToList();

                var productIds = products.Select(product => product.Id).ToList();
                var activeReservations = await _context.InventoryReservations
                    .AsNoTracking()
                    .Where(reservation => productIds.Contains(reservation.TepihId) && reservation.Status == InventoryReservationStatuses.Active)
                    .Select(reservation => new ActiveReservationDisplaySeed
                    {
                        TepihId = reservation.TepihId,
                        Quantity = reservation.Quantity,
                        CutWidth = reservation.CutWidth,
                        CutLength = reservation.CutLength
                    })
                    .ToListAsync();

                var poMjeriProducts = products.Where(product => product.PoMjeri).ToList();
                var remainingLengths = await BuildRemainingLengthLookupAsync(poMjeriProducts);
                var reservedDisplay = BuildReservedDisplayLookup(products, activeReservations);
                var remainingSizeDisplay = BuildRemainingSizeLookup(poMjeriProducts, remainingLengths);
                var rows = products
                    .Select(product =>
                    {
                        var effectiveQuantity = DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks);
                        var m2 = PoMjeriHelper.CalculateInventoryDisplayM2PerUnit(product, remainingLengths);
                        var m2Total = PoMjeriHelper.CalculateInventoryDisplayM2Total(product, remainingLengths, effectiveQuantity);
                        var availableQuantity = Math.Max(effectiveQuantity - product.ReservedQuantity, 0);
                        var reserved = reservedDisplay.TryGetValue(product.Id, out var reservedValue)
                            ? reservedValue
                            : product.ReservedQuantity.ToString();
                        var remainingSize = product.PoMjeri && remainingSizeDisplay.TryGetValue(product.Id, out var remainingSizeValue)
                            ? remainingSizeValue
                            : "-";
                        return new StorefrontCatalogComputedRow(product, effectiveQuantity, availableQuantity, m2, m2Total, reserved, remainingSize);
                    })
                    .Where(row =>
                        MatchesStorefrontFilter(row.RemainingSize, request.FilterRemainingSize) &&
                        MatchesStorefrontFilter(row.M2?.ToString("0.00") ?? string.Empty, request.FilterM2) &&
                        MatchesStorefrontFilter(row.M2Total?.ToString("0.00") ?? string.Empty, request.FilterM2Total) &&
                        MatchesStorefrontFilter(row.EffectiveQuantity.ToString(), request.FilterQuantity) &&
                        MatchesStorefrontFilter(row.ReservedDisplay, request.FilterReserved) &&
                        MatchesStorefrontFilter(row.AvailableQuantity.ToString(), request.FilterAvailable))
                    .ToList();

                var totals = new
                {
                    quantityPerM2 = rows.Where(row => QuantitySplitHelper.IsM2Like(row.Product.PerM2, row.Product.PoMjeri)).Sum(row => row.EffectiveQuantity),
                    quantityPerUnit = rows.Where(row => !QuantitySplitHelper.IsM2Like(row.Product.PerM2, row.Product.PoMjeri)).Sum(row => row.EffectiveQuantity),
                    available = rows.Sum(row => row.AvailableQuantity),
                    m2 = rows.Sum(row => row.M2Total ?? 0m)
                };
                var filterOptions = rows.Select(row => new Dictionary<int, string?>
                {
                    [2] = row.Product.ProductNumber,
                    [3] = row.Product.Name,
                    [4] = row.Product.Model,
                    [5] = row.Product.Color
                }).ToList();
                var orderedRows = OrderStorefrontRows(rows, request.OrderColumn, request.OrderDirection);
                var pageRows = request.ExportAll
                    ? orderedRows.ToList()
                    : orderedRows.Skip(Math.Max(request.Start, 0)).Take(Math.Clamp(request.Length, 10, 100)).ToList();
                var rowsHtml = await _razorPartialRenderer.RenderAsync(
                    ControllerContext,
                    "~/Views/StorefrontCatalog/_StorefrontCatalogTableRows.cshtml",
                    new StorefrontCatalogTableRowsViewModel
                    {
                        Products = pageRows.Select(row => row.Product).ToList(),
                        ReservedDisplay = reservedDisplay,
                        RemainingSizeDisplay = remainingSizeDisplay,
                        RemainingLengths = remainingLengths,
                        IsAdminLike = isAdminLike,
                        IsEmployee = isEmployee
                    });

                return Json(new
                {
                    draw = request.Draw,
                    recordsTotal,
                    recordsFiltered = rows.Count,
                    data = Array.Empty<object>(),
                    rowsHtml,
                    totals,
                    filterOptions
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load paged storefront catalog data.");
                return StatusCode(500, new { message = "Unable to load catalog data." });
            }
        }

        private static bool MatchesStorefrontWarehouseFilter(string? warehouse, bool includeKasmir, bool includeNagrada)
        {
            if (includeKasmir && includeNagrada)
            {
                return true;
            }

            if (includeKasmir)
            {
                return string.Equals(warehouse, Tepih.KasmirWarehouseValue, StringComparison.OrdinalIgnoreCase);
            }

            if (includeNagrada)
            {
                return string.Equals(warehouse, Tepih.NagradaWarehouseValue, StringComparison.OrdinalIgnoreCase);
            }

            return string.IsNullOrWhiteSpace(warehouse);
        }

        private static bool MatchesStorefrontTypeFilter(Tepih product, bool includeUnit, bool includeM2)
        {
            return QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri) ? includeM2 : includeUnit;
        }

        private static bool MatchesStorefrontFilter(string? value, string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                return true;
            }

            return !string.IsNullOrWhiteSpace(value) && filter
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .All(term => value.Contains(term, StringComparison.CurrentCultureIgnoreCase));
        }

        private static bool MatchesExactStorefrontFilter(string? value, string? exactFilter)
        {
            return string.IsNullOrWhiteSpace(exactFilter) ||
                   string.Equals(value?.Trim(), exactFilter.Trim(), StringComparison.CurrentCultureIgnoreCase);
        }

        private static string FormatStorefrontSize(Tepih product) =>
            product.Width.HasValue && product.Length.HasValue
                ? $"{product.Width}X{product.Length}"
                : string.Empty;

        private static IOrderedEnumerable<StorefrontCatalogComputedRow> OrderStorefrontRows(
            IEnumerable<StorefrontCatalogComputedRow> rows,
            int column,
            string? direction)
        {
            var descending = !string.Equals(direction, "asc", StringComparison.OrdinalIgnoreCase);
            return column switch
            {
                0 or 1 => descending ? rows.OrderByDescending(row => row.Product.Id) : rows.OrderBy(row => row.Product.Id),
                2 => descending ? rows.OrderByDescending(row => row.Product.ProductNumber, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Product.ProductNumber, StringComparer.CurrentCultureIgnoreCase),
                3 => descending ? rows.OrderByDescending(row => row.Product.Name, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Product.Name, StringComparer.CurrentCultureIgnoreCase),
                4 => descending ? rows.OrderByDescending(row => row.Product.Model, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Product.Model, StringComparer.CurrentCultureIgnoreCase),
                5 => descending ? rows.OrderByDescending(row => row.Product.Color, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Product.Color, StringComparer.CurrentCultureIgnoreCase),
                6 => descending ? rows.OrderByDescending(row => FormatStorefrontSize(row.Product), StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => FormatStorefrontSize(row.Product), StringComparer.CurrentCultureIgnoreCase),
                7 => descending ? rows.OrderByDescending(row => row.RemainingSize, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.RemainingSize, StringComparer.CurrentCultureIgnoreCase),
                8 => descending ? rows.OrderByDescending(row => row.M2) : rows.OrderBy(row => row.M2),
                9 => descending ? rows.OrderByDescending(row => row.M2Total) : rows.OrderBy(row => row.M2Total),
                10 => descending ? rows.OrderByDescending(row => row.Product.Price) : rows.OrderBy(row => row.Product.Price),
                11 => descending ? rows.OrderByDescending(row => row.Product.OnlinePrice ?? row.Product.Price) : rows.OrderBy(row => row.Product.OnlinePrice ?? row.Product.Price),
                12 => descending ? rows.OrderByDescending(row => row.EffectiveQuantity) : rows.OrderBy(row => row.EffectiveQuantity),
                13 => descending ? rows.OrderByDescending(row => row.Product.ReservedQuantity) : rows.OrderBy(row => row.Product.ReservedQuantity),
                14 => descending ? rows.OrderByDescending(row => row.AvailableQuantity) : rows.OrderBy(row => row.AvailableQuantity),
                15 => descending ? rows.OrderByDescending(row => row.Product.UnID, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Product.UnID, StringComparer.CurrentCultureIgnoreCase),
                16 => descending ? rows.OrderByDescending(row => row.Product.IsPublished) : rows.OrderBy(row => row.Product.IsPublished),
                _ => rows.OrderByDescending(row => row.EffectiveQuantity)
            };
        }

        public async Task<IActionResult> Details(int id)
        {
            var tepih = await _context.Tepisi
                .Include(t => t.ProductImages)
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == id);

            if (tepih == null)
            {
                _logger.LogError("Storefront catalog details: no product was found matching ID {Id}.", id);
                return NotFound("No product was found with this ID.");
            }

            TextEncodingHelper.DecodeProductForDisplay(tepih);
            tepih.ProductImages = tepih.ProductImages
                .Where(image => !image.Disabled && ProductMediaFolders.IsStorefrontMedia(image.CloudinaryPublicId))
                .OrderBy(image => image.SortOrder)
                .ToList();

            return View(tepih);
        }

        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> Delete(int id)
        {
            var tepih = await _tepihRepository.GetByIdAsyncNoTracking(id);
            if (tepih == null)
            {
                _logger.LogError("Storefront catalog delete: no product was found matching ID {Id}.", id);
                return NotFound("No product was found for deleting.");
            }

            return View("~/Views/InventoryItem/Delete.cshtml", tepih);
        }

        [HttpPost, ActionName("Delete")]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> DeleteTepih(int id)
        {
            var tepih = await _tepihRepository.GetByIdAsync(id);
            if (tepih == null)
            {
                _logger.LogWarning("Storefront catalog delete: Tepih with ID {Id} not found.", id);
                return NotFound("Product not found.");
            }

            if (!string.IsNullOrWhiteSpace(tepih.QRCodeUrl))
            {
                try
                {
                    if (CloudinaryHelper.TryGetPublicIdFromUrlFromFolder(tepih.QRCodeUrl, out var publicId))
                    {
                        await _photoService.DeletePhotoAsync(publicId);
                    }
                    else if (QrCodeStorageHelper.TryMapLocalUrlToFilePath(
                                 _env.WebRootPath,
                                 tepih.QRCodeUrl,
                                 out var localFilePath) &&
                             System.IO.File.Exists(localFilePath))
                    {
                        System.IO.File.Delete(localFilePath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete QR code image for product {Id} with URL {Url}.", id, tepih.QRCodeUrl);
                    return StatusCode(500, "An error occurred while deleting the QR code image.");
                }
            }

            try
            {
                tepih.Disabled = true;
                var storefrontImages = await _context.ProductImages
                    .Where(image => image.TepihId == tepih.Id && !image.Disabled)
                    .ToListAsync();

                foreach (var storefrontImage in storefrontImages)
                {
                    storefrontImage.Disabled = true;
                }

                _tepihRepository.Update(tepih);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while disabling Tepih with ID {Id}.", id);
                return StatusCode(500, "An error occurred while deleting the product.");
            }

            return RedirectToAction(nameof(Index));
        }

        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> Edit(int id)
        {
            var tepih = await _context.Tepisi
                .Include(t => t.ProductImages)
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == id);

            if (tepih == null)
            {
                _logger.LogWarning("Storefront catalog edit: Tepih with ID {Id} not found.", id);
                return NotFound("Product not found.");
            }

            TextEncodingHelper.DecodeProductForDisplay(tepih);

            string? remainingSize = null;
            if (tepih.PoMjeri)
            {
                var sales = await _context.Prodaje
                    // The archived sale's cut remains unavailable in the catalog as well.
                    .Where(sale => sale.TepihId == tepih.Id)
                    .AsNoTracking()
                    .ToListAsync();

                remainingSize = PoMjeriHelper.FormatRemainingSize(tepih.Width, PoMjeriHelper.CalculateRemainingLength(tepih, sales));
            }

            var tepihVM = new EditTepihViewModel
            {
                Id = tepih.Id,
                Name = tepih.Name,
                ProductNumber = tepih.ProductNumber,
                Model = tepih.Model,
                BroaderCategory = tepih.BroaderCategory,
                NarrowerCategory = tepih.NarrowerCategory,
                Shape = tepih.Shape,
                Warehouse = tepih.Warehouse,
                DateTime = tepih.DateTime,
                Quantity = tepih.Quantity,
                QRCodeUrl = tepih.QRCodeUrl,
                Length = tepih.Length,
                Width = tepih.Width,
                Color = tepih.Color,
                Price = tepih.Price,
                OnlinePrice = tepih.OnlinePrice,
                PerM2 = tepih.PerM2,
                PoMjeri = tepih.PoMjeri,
                UnID = tepih.UnID,
                RemainingSize = remainingSize,
                Description = tepih.Description,
                ShortDescription = tepih.ShortDescription,
                SeoTitle = tepih.SeoTitle,
                SeoDescription = tepih.SeoDescription,
                Slug = tepih.Slug,
                IsPublished = tepih.IsPublished,
                ReservedQuantity = tepih.ReservedQuantity,
                AvailableQuantity = CalculateAvailableQuantity(tepih),
                ProductImages = MapProductImages(tepih.ProductImages),
                Disabled = tepih.Disabled
            };

            return View(tepihVM);
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> Edit(int id, EditTepihViewModel tepihVM)
        {
            tepihVM.Name = TextEncodingHelper.NormalizeInput(tepihVM.Name) ?? string.Empty;
            tepihVM.ProductNumber = TextEncodingHelper.NormalizeInput(tepihVM.ProductNumber) ?? string.Empty;
            tepihVM.Model = TextEncodingHelper.NormalizeInput(tepihVM.Model) ?? string.Empty;
            tepihVM.Color = TextEncodingHelper.NormalizeInput(tepihVM.Color) ?? string.Empty;
            tepihVM.BroaderCategory = TextEncodingHelper.NormalizeInput(tepihVM.BroaderCategory);
            tepihVM.NarrowerCategory = TextEncodingHelper.NormalizeInput(tepihVM.NarrowerCategory);
            tepihVM.Shape = TextEncodingHelper.NormalizeInput(tepihVM.Shape);
            tepihVM.Warehouse = TextEncodingHelper.NormalizeInput(tepihVM.Warehouse);
            tepihVM.Description = TextEncodingHelper.NormalizeInput(tepihVM.Description);
            tepihVM.ShortDescription = TextEncodingHelper.NormalizeInput(tepihVM.ShortDescription);
            tepihVM.SeoTitle = TextEncodingHelper.NormalizeInput(tepihVM.SeoTitle);
            tepihVM.SeoDescription = TextEncodingHelper.NormalizeInput(tepihVM.SeoDescription);
            tepihVM.Slug = TextEncodingHelper.NormalizeInput(tepihVM.Slug);

            if (string.IsNullOrWhiteSpace(tepihVM.Warehouse))
            {
                ModelState.AddModelError(
                    nameof(EditTepihViewModel.Warehouse),
                    Inventar.Resources.Resource.ResourceManager.GetString("WarehouseRequired") ?? "Warehouse is required.");
            }
            else if (!Tepih.TryNormalizeWarehouse(tepihVM.Warehouse, out var normalizedWarehouse))
            {
                ModelState.AddModelError(nameof(EditTepihViewModel.Warehouse), Inventar.Resources.Resource.InvalidWarehouse);
            }
            else
            {
                tepihVM.Warehouse = normalizedWarehouse;
            }

            if (!ModelState.IsValid)
            {
                ModelState.AddModelError("", "Editovanje tepiha nije uspjelo");
                _logger.LogWarning("Storefront catalog edit post: ModelState is invalid.");
                tepihVM.ProductImages = await LoadProductImagesAsync(id);
                return View("Edit", tepihVM);
            }

            var existingProduct = await _tepihRepository.GetByIdAsyncNoTracking(id);
            if (existingProduct == null)
            {
                _logger.LogWarning("Storefront catalog edit post: Tepih with ID {Id} not found.", id);
                return NotFound("Product not found.");
            }

            if (User.IsInRole("admin") && !User.IsInRole("superadmin"))
            {
                tepihVM.Slug = existingProduct.Slug;
            }

            var normalizedSlug = await ResolveSlugAsync(id, tepihVM, existingProduct);
            if (normalizedSlug == null)
            {
                tepihVM.ProductImages = await LoadProductImagesAsync(id);
                tepihVM.ReservedQuantity = existingProduct.ReservedQuantity;
                tepihVM.AvailableQuantity = CalculateAvailableQuantity(existingProduct);
                return View("Edit", tepihVM);
            }

            var tepihEdit = new Tepih
            {
                Id = id,
                Name = tepihVM.Name,
                ProductNumber = tepihVM.ProductNumber,
                Model = tepihVM.Model,
                BroaderCategory = ProductCategoryHelper.Normalize(tepihVM.BroaderCategory),
                NarrowerCategory = ProductCategoryHelper.Normalize(tepihVM.NarrowerCategory),
                Shape = tepihVM.Shape,
                Warehouse = tepihVM.Warehouse,
                DateTime = tepihVM.DateTime,
                Quantity = tepihVM.Quantity,
                QRCodeUrl = tepihVM.QRCodeUrl,
                Length = existingProduct.Length,
                Width = existingProduct.Width,
                Color = tepihVM.Color,
                Price = tepihVM.Price,
                GeneralRabat = existingProduct.GeneralRabat,
                OnlinePrice = tepihVM.OnlinePrice ?? tepihVM.Price,
                PerM2 = existingProduct.PoMjeri ? true : tepihVM.PerM2,
                PoMjeri = existingProduct.PoMjeri,
                UnID = existingProduct.UnID,
                Description = tepihVM.Description,
                ShortDescription = tepihVM.ShortDescription,
                SeoTitle = tepihVM.SeoTitle,
                SeoDescription = tepihVM.SeoDescription,
                Slug = normalizedSlug,
                IsPublished = tepihVM.IsPublished,
                ReservedQuantity = existingProduct.ReservedQuantity,
                RowVersion = existingProduct.RowVersion,
                Disabled = tepihVM.Disabled
            };

            try
            {
                _tepihRepository.Update(tepihEdit);
                _businessAuditLogger.LogProductChanged(existingProduct, tepihEdit);

                var shouldStayOnEdit = tepihVM.CopyDescriptionsToGroup
                    || (tepihVM.CopyDescriptionsToIdenticalPoMjeri && tepihEdit.PoMjeri);
                var messageParts = new List<string> { "Product updated." };

                if (tepihVM.CopyDescriptionsToGroup)
                {
                    var copiedProducts = await CopyDescriptionsToGroupAsync(tepihEdit);
                    messageParts.Add(copiedProducts > 0
                        ? $"Description and short description copied to {copiedProducts} other products in the same Name + Model group."
                        : "There were no other products in this Name + Model group to update.");
                }

                if (tepihVM.CopyDescriptionsToIdenticalPoMjeri && tepihEdit.PoMjeri)
                {
                    var copiedProducts = await CopyDescriptionsToIdenticalPoMjeriAsync(tepihEdit);
                    messageParts.Add(copiedProducts > 0
                        ? $"Description and short description copied to {copiedProducts} identical po mjeri products."
                        : "There were no other identical po mjeri products to update.");
                }

                TempData["StorefrontSuccessMessage"] = string.Join(" ", messageParts);
                return shouldStayOnEdit
                    ? RedirectToAction(nameof(Edit), new { id })
                    : RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Storefront catalog edit post: editing product with ID {Id} failed.", id);
                return StatusCode(500, "An error occurred while editing the product.");
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> UploadStorefrontImages(int id, List<IFormFile> files, string? altText, bool reuseForGroup)
        {
            var tepih = await _context.Tepisi
                .Include(t => t.ProductImages)
                .FirstOrDefaultAsync(t => t.Id == id && !t.Disabled);

            if (tepih == null)
            {
                return NotFound("Product not found.");
            }

            if (files == null || files.Count == 0)
            {
                TempData["StorefrontErrorMessage"] = "Select at least one photo or video to upload.";
                return RedirectToAction(nameof(Edit), new { id });
            }

            var activeImages = tepih.ProductImages
                .Where(image => !image.Disabled && ProductMediaFolders.IsStorefrontMedia(image.CloudinaryPublicId))
                .ToList();
            var hasPrimary = activeImages.Any(image => image.IsPrimary && !IsVideoMediaType(image.MediaType));
            var nextSortOrder = activeImages.Any() ? activeImages.Max(image => image.SortOrder) + 1 : 1;
            var successfulUploads = 0;
            var uploadedImageSeeds = new List<ProductImageSeed>();

            foreach (var file in files.Where(file => file.Length > 0))
            {
                var mediaType = file.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
                    ? "video"
                    : "image";

                if (!file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                    !file.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                {
                    TempData["StorefrontErrorMessage"] = $"'{file.FileName}' nije podržan fajl.";
                    continue;
                }

                using var stream = new MemoryStream();
                await file.CopyToAsync(stream);
                stream.Position = 0;

                (string PublicId, string SecureUrl, string MediaType) uploadResult;
                try
                {
                    uploadResult = await _photoService.UploadStorefrontMediaToCloudinary(
                        file.FileName,
                        stream,
                        "StorefrontProducts",
                        mediaType);
                }
                catch (ApplicationException ex)
                {
                    _logger.LogWarning(ex, "Storefront catalog media upload failed for product {ProductId} and file {FileName}.", id, file.FileName);
                    TempData["StorefrontErrorMessage"] = BuildDetailedStorefrontImageUploadErrorMessage(ex);
                    break;
                }

                if (string.IsNullOrWhiteSpace(uploadResult.SecureUrl) || string.IsNullOrWhiteSpace(uploadResult.PublicId))
                {
                    TempData["StorefrontErrorMessage"] = $"Upload failed for '{file.FileName}'.";
                    continue;
                }

                var imageSeed = new ProductImageSeed
                {
                    CloudinaryPublicId = uploadResult.PublicId,
                    Url = uploadResult.SecureUrl,
                    ThumbnailUrl = mediaType == "video" ? null : uploadResult.SecureUrl,
                    AltText = string.IsNullOrWhiteSpace(altText) ? tepih.Name : (TextEncodingHelper.NormalizeInput(altText) ?? altText.Trim()),
                    IsPrimary = !hasPrimary && mediaType == "image",
                    MediaType = uploadResult.MediaType
                };

                var createdImage = new ProductImage
                {
                    TepihId = tepih.Id,
                    CloudinaryPublicId = imageSeed.CloudinaryPublicId,
                    Url = imageSeed.Url,
                    ThumbnailUrl = imageSeed.ThumbnailUrl,
                    AltText = imageSeed.AltText,
                    IsPrimary = imageSeed.IsPrimary,
                    MediaType = imageSeed.MediaType,
                    SortOrder = nextSortOrder++,
                    Disabled = false,
                    CreatedUtc = DateTime.UtcNow
                };

                _context.ProductImages.Add(createdImage);
                tepih.ProductImages.Add(createdImage);

                uploadedImageSeeds.Add(imageSeed);
                hasPrimary = hasPrimary || imageSeed.IsPrimary;
                successfulUploads++;
            }

            var reusedImages = 0;
            if (successfulUploads > 0)
            {
                await _context.SaveChangesAsync();
            }

            if (reuseForGroup && uploadedImageSeeds.Count > 0)
            {
                reusedImages = await CopyMissingImagesToGroupMembersAsync(tepih, uploadedImageSeeds);
                if (reusedImages > 0)
                {
                    await _context.SaveChangesAsync();
                }
            }

            if (successfulUploads > 0)
            {
                var uploadMessage = successfulUploads == 1
                    ? "1 media file uploaded."
                    : $"{successfulUploads} media files uploaded.";

                TempData["StorefrontSuccessMessage"] = reusedImages > 0
                    ? $"{uploadMessage} Reused on {reusedImages} additional product image slots in the same group."
                    : uploadMessage;
            }
            else if (TempData["StorefrontErrorMessage"] == null)
            {
                TempData["StorefrontErrorMessage"] = "No media files were uploaded.";
            }

            return RedirectToAction(nameof(Edit), new { id });
        }

        private static string BuildStorefrontImageUploadErrorMessage(Exception ex)
        {
            if (ex.Message.Contains("Cloudinary is not configured", StringComparison.OrdinalIgnoreCase) ||
                ex.InnerException?.Message.Contains("Cloudinary is not configured", StringComparison.OrdinalIgnoreCase) == true)
            {
                return "Cloudinary nije konfigurisan. Dodajte ispravan ApiSecret prije otpremanja medija proizvoda.";
            }

            return "Došlo je do greške prilikom otpremanja medija proizvoda.";
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> SyncGroupStorefrontImages(int id)
        {
            var tepih = await _context.Tepisi
                .FirstOrDefaultAsync(t => t.Id == id && !t.Disabled);

            if (tepih == null)
            {
                return NotFound("Product not found.");
            }

            var groupProducts = await LoadGroupProductsAsync(tepih);
            if (groupProducts.Count < 2)
            {
                TempData["StorefrontErrorMessage"] = "There are no other products in this Name + Model group yet.";
                return RedirectToAction(nameof(Edit), new { id });
            }

            var sourceImages = groupProducts
                .OrderBy(product => product.Id == tepih.Id ? 0 : 1)
                .ThenBy(product => product.Id)
                .SelectMany(product => product.ProductImages
                    .Where(image => !image.Disabled && ProductMediaFolders.IsStorefrontMedia(image.CloudinaryPublicId))
                    .OrderByDescending(image => image.IsPrimary)
                    .ThenBy(image => image.SortOrder)
                    .ThenBy(image => image.Id))
                .Select(BuildImageSeed)
                .GroupBy(BuildImageIdentity, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();

            if (sourceImages.Count == 0)
            {
                TempData["StorefrontErrorMessage"] = "This group has no active storefront media to sync.";
                return RedirectToAction(nameof(Edit), new { id });
            }

            var copiedImages = await CopyMissingImagesToGroupMembersAsync(tepih, sourceImages);
            await _context.SaveChangesAsync();

            TempData["StorefrontSuccessMessage"] = copiedImages > 0
                ? $"Synced {copiedImages} missing product media entries across this group."
                : "All products in this group already have these media files.";

            return RedirectToAction(nameof(Edit), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> SetPrimaryStorefrontImage(int id, int imageId)
        {
            var images = await _context.ProductImages
                .Where(image =>
                    image.TepihId == id &&
                    !image.Disabled &&
                    !image.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix))
                .ToListAsync();

            if (images.Count == 0)
            {
                return NotFound("No product images found.");
            }

            if (!images.Any(image => image.Id == imageId))
            {
                return NotFound("Product image not found.");
            }

            var selectedImage = images.First(image => image.Id == imageId);
            if (IsVideoMediaType(selectedImage.MediaType))
            {
                TempData["StorefrontErrorMessage"] = "Video ne može biti postavljen kao glavna fotografija proizvoda.";
                return RedirectToAction(nameof(Edit), new { id });
            }

            foreach (var image in images)
            {
                image.IsPrimary = image.Id == imageId;
            }

            await _context.SaveChangesAsync();
            TempData["StorefrontSuccessMessage"] = "Primary image updated.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> DeleteStorefrontImage(int id, int imageId)
        {
            var image = await _context.ProductImages
                .FirstOrDefaultAsync(productImage =>
                    productImage.Id == imageId &&
                    productImage.TepihId == id &&
                    !productImage.Disabled &&
                    !productImage.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix));

            if (image == null)
            {
                return NotFound("Product image not found.");
            }

            try
            {
                var isSharedByOtherProducts = await _context.ProductImages
                    .AnyAsync(productImage =>
                        !productImage.Disabled &&
                        productImage.Id != image.Id &&
                        !productImage.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix) &&
                        productImage.CloudinaryPublicId == image.CloudinaryPublicId &&
                        productImage.MediaType == image.MediaType);

                if (!isSharedByOtherProducts)
                {
                    await _photoService.DeleteMediaAsync(image.CloudinaryPublicId, image.MediaType);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete storefront media {ImageId} from Cloudinary.", imageId);
                TempData["StorefrontErrorMessage"] = "Cloudinary media deletion failed. The record was still removed from the catalog.";
            }

            image.Disabled = true;
            image.IsPrimary = false;

            var replacementPrimary = await _context.ProductImages
                .Where(productImage =>
                    productImage.TepihId == id &&
                    !productImage.Disabled &&
                    productImage.Id != imageId &&
                    !productImage.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix) &&
                    productImage.MediaType != "video")
                .OrderBy(productImage => productImage.SortOrder)
                .FirstOrDefaultAsync();

            if (replacementPrimary != null)
            {
                replacementPrimary.IsPrimary = true;
            }

            await _context.SaveChangesAsync();
            TempData["StorefrontSuccessMessage"] = "Media removed.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        private static int CalculateAvailableQuantity(Tepih tepih)
        {
            return Math.Max(tepih.Quantity - tepih.ReservedQuantity, 0);
        }

        private async Task<Dictionary<int, int>> BuildRemainingLengthLookupAsync(IReadOnlyCollection<Tepih> poMjeriProducts)
        {
            if (poMjeriProducts.Count == 0)
            {
                return new Dictionary<int, int>();
            }

            var poMjeriProductIds = poMjeriProducts.Select(product => product.Id).ToList();
            var sales = await _context.Prodaje
                .AsNoTracking()
                // Do not make archived per-measure cuts available again.
                .Where(sale => poMjeriProductIds.Contains(sale.TepihId))
                .ToListAsync();

            var salesLookup = sales
                .GroupBy(sale => sale.TepihId)
                .ToDictionary(group => group.Key, group => (IReadOnlyCollection<Prodaja>)group.ToList());

            return poMjeriProducts.ToDictionary(
                product => product.Id,
                product =>
                {
                    var productSales = salesLookup.TryGetValue(product.Id, out var matchedSales)
                        ? matchedSales
                        : Array.Empty<Prodaja>();

                    return PoMjeriHelper.CalculateRemainingLength(product, productSales);
                });
        }

        private static Dictionary<int, string> BuildRemainingSizeLookup(
            IReadOnlyCollection<Tepih> poMjeriProducts,
            IReadOnlyDictionary<int, int> remainingLengths)
        {
            return poMjeriProducts.ToDictionary(
                product => product.Id,
                product =>
                {
                    var displayLength = remainingLengths.TryGetValue(product.Id, out var remainingLength)
                        ? remainingLength
                        : product.Length ?? 0;

                    return PoMjeriHelper.FormatRemainingSize(product.Width, displayLength) ?? "-";
                });
        }

        private static List<StorefrontProductImageViewModel> MapProductImages(IEnumerable<ProductImage>? productImages)
        {
            return productImages?
                .Where(image => !image.Disabled && ProductMediaFolders.IsStorefrontMedia(image.CloudinaryPublicId))
                .OrderBy(image => image.SortOrder)
                .Select(image => new StorefrontProductImageViewModel
                {
                    Id = image.Id,
                    Url = image.Url,
                    ThumbnailUrl = image.ThumbnailUrl,
                    AltText = image.AltText,
                    MediaType = NormalizeMediaType(image.MediaType),
                    IsPrimary = image.IsPrimary,
                    SortOrder = image.SortOrder
                })
                .ToList() ?? new List<StorefrontProductImageViewModel>();
        }

        private async Task<List<StorefrontProductImageViewModel>> LoadProductImagesAsync(int productId)
        {
            var productImages = await _context.ProductImages
                .Where(image =>
                    image.TepihId == productId &&
                    !image.Disabled &&
                    !image.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix))
                .OrderBy(image => image.SortOrder)
                .AsNoTracking()
                .ToListAsync();

            return MapProductImages(productImages);
        }

        private async Task<string?> ResolveSlugAsync(int productId, EditTepihViewModel tepihVM, Tepih existingProduct)
        {
            var isCustomSlug = !string.IsNullOrWhiteSpace(tepihVM.Slug);
            var requestedSlug = isCustomSlug
                ? ProductSlugHelper.NormalizeSlug(tepihVM.Slug)
                : await ProductSlugHelper.GenerateUniqueSlugAsync(
                    _context.Tepisi.AsQueryable(),
                    new Tepih
                    {
                        Id = productId,
                        Name = tepihVM.Name,
                        ProductNumber = tepihVM.ProductNumber,
                        Model = tepihVM.Model,
                        Width = tepihVM.Width,
                        Length = tepihVM.Length,
                        Color = tepihVM.Color,
                        UnID = existingProduct.UnID
                    },
                    excludedProductId: productId);

            if (string.IsNullOrWhiteSpace(requestedSlug))
            {
                requestedSlug = await ProductSlugHelper.GenerateUniqueSlugAsync(
                    _context.Tepisi.AsQueryable(),
                    existingProduct,
                    excludedProductId: productId);
            }

            if (!isCustomSlug)
            {
                return requestedSlug;
            }

            var slugExists = await _context.Tepisi
                .AnyAsync(product => product.Id != productId && product.Slug == requestedSlug);

            if (slugExists)
            {
                ModelState.AddModelError(nameof(EditTepihViewModel.Slug), "Slug must be unique.");
                return null;
            }

            return requestedSlug;
        }

        private async Task<List<Tepih>> LoadGroupProductsAsync(Tepih product)
        {
            return await _context.Tepisi
                .Include(tepih => tepih.ProductImages)
                .Where(tepih =>
                    !tepih.Disabled &&
                    tepih.Name == product.Name &&
                    tepih.Model == product.Model)
                .OrderBy(tepih => tepih.Id)
                .ToListAsync();
        }

        private async Task<int> CopyMissingImagesToGroupMembersAsync(Tepih sourceProduct, IReadOnlyCollection<ProductImageSeed> sourceImages)
        {
            if (sourceImages.Count == 0)
            {
                return 0;
            }

            var targetProducts = await _context.Tepisi
                .AsNoTracking()
                .Where(product =>
                    !product.Disabled &&
                    product.Id != sourceProduct.Id &&
                    product.Name == sourceProduct.Name &&
                    product.Model == sourceProduct.Model)
                .Select(product => new
                {
                    product.Id,
                    product.Name
                })
                .ToListAsync();

            if (targetProducts.Count == 0)
            {
                return 0;
            }

            var orderedImages = sourceImages
                .Where(image => !string.IsNullOrWhiteSpace(image.Url))
                .OrderByDescending(image => image.IsPrimary && !IsVideoMediaType(image.MediaType))
                .ThenBy(image => image.CloudinaryPublicId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var copiedImages = 0;

            foreach (var targetProduct in targetProducts)
            {
                var activeImages = await _context.ProductImages
                    .Where(image =>
                        !image.Disabled &&
                        !image.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix))
                    .Where(image => image.TepihId == targetProduct.Id)
                    .ToListAsync();

                var existingKeys = new HashSet<string>(
                    activeImages.Select(BuildImageIdentity),
                    StringComparer.OrdinalIgnoreCase);

                var hasPrimary = activeImages.Any(image => image.IsPrimary && !IsVideoMediaType(image.MediaType));
                var nextSortOrder = activeImages.Any() ? activeImages.Max(image => image.SortOrder) + 1 : 1;

                foreach (var sourceImage in orderedImages)
                {
                    var imageKey = BuildImageIdentity(sourceImage);
                    if (string.IsNullOrWhiteSpace(imageKey) || existingKeys.Contains(imageKey))
                    {
                        continue;
                    }

                    var copiedImage = new ProductImage
                    {
                        TepihId = targetProduct.Id,
                        CloudinaryPublicId = sourceImage.CloudinaryPublicId,
                        Url = sourceImage.Url,
                        ThumbnailUrl = sourceImage.ThumbnailUrl,
                        AltText = string.IsNullOrWhiteSpace(sourceImage.AltText) ? targetProduct.Name : sourceImage.AltText,
                        IsPrimary = !hasPrimary && !IsVideoMediaType(sourceImage.MediaType),
                        MediaType = NormalizeMediaType(sourceImage.MediaType),
                        SortOrder = nextSortOrder++,
                        Disabled = false,
                        CreatedUtc = DateTime.UtcNow
                    };

                    _context.ProductImages.Add(copiedImage);
                    existingKeys.Add(imageKey);
                    hasPrimary = hasPrimary || copiedImage.IsPrimary;
                    copiedImages++;
                }
            }

            return copiedImages;
        }

        private async Task<int> CopyDescriptionsToGroupAsync(Tepih sourceProduct)
        {
            var siblingProducts = await _context.Tepisi
                .Where(product =>
                    !product.Disabled &&
                    product.Id != sourceProduct.Id &&
                    product.Name == sourceProduct.Name &&
                    product.Model == sourceProduct.Model)
                .ToListAsync();

            foreach (var sibling in siblingProducts)
            {
                sibling.Description = sourceProduct.Description;
                sibling.ShortDescription = sourceProduct.ShortDescription;
            }

            if (siblingProducts.Count > 0)
            {
                await _context.SaveChangesAsync();
            }

            return siblingProducts.Count;
        }

        private async Task<int> CopyDescriptionsToIdenticalPoMjeriAsync(Tepih sourceProduct)
        {
            if (!sourceProduct.PoMjeri)
            {
                return 0;
            }

            var siblingProducts = await _context.Tepisi
                .Where(product =>
                    !product.Disabled &&
                    product.Id != sourceProduct.Id &&
                    product.PoMjeri &&
                    product.Name == sourceProduct.Name &&
                    product.ProductNumber == sourceProduct.ProductNumber &&
                    product.Model == sourceProduct.Model &&
                    product.Color == sourceProduct.Color &&
                    product.Width == sourceProduct.Width &&
                    product.Length == sourceProduct.Length)
                .ToListAsync();

            foreach (var sibling in siblingProducts)
            {
                sibling.Description = sourceProduct.Description;
                sibling.ShortDescription = sourceProduct.ShortDescription;
            }

            if (siblingProducts.Count > 0)
            {
                await _context.SaveChangesAsync();
            }

            return siblingProducts.Count;
        }

        private static Dictionary<int, string> BuildReservedDisplayLookup(
            IEnumerable<Tepih> products,
            IReadOnlyCollection<ActiveReservationDisplaySeed> reservations)
        {
            var lookup = new Dictionary<int, string>();

            foreach (var product in products)
            {
                if (!product.PoMjeri)
                {
                    lookup[product.Id] = product.ReservedQuantity.ToString();
                    continue;
                }

                var productReservations = reservations
                    .Where(reservation => reservation.TepihId == product.Id)
                    .ToList();

                if (productReservations.Count == 0)
                {
                    lookup[product.Id] = "0";
                    continue;
                }

                var formattedReservations = productReservations
                    .GroupBy(
                        reservation => new { reservation.CutWidth, reservation.CutLength },
                        reservation => reservation.Quantity)
                    .Select(group =>
                    {
                        var totalQuantity = group.Sum();
                        var sizeLabel = group.Key.CutWidth.HasValue && group.Key.CutLength.HasValue
                            ? $"{group.Key.CutWidth}x{group.Key.CutLength}"
                            : "custom";

                        return $"{totalQuantity} x {sizeLabel}";
                    })
                    .ToList();

                lookup[product.Id] = formattedReservations.Count > 0
                    ? string.Join(", ", formattedReservations)
                    : "0";
            }

            return lookup;
        }

        private static ProductImageSeed BuildImageSeed(ProductImage image)
        {
            return new ProductImageSeed
            {
                CloudinaryPublicId = image.CloudinaryPublicId,
                Url = image.Url,
                ThumbnailUrl = image.ThumbnailUrl,
                AltText = image.AltText,
                IsPrimary = image.IsPrimary,
                MediaType = NormalizeMediaType(image.MediaType)
            };
        }

        private static string BuildImageIdentity(ProductImage image)
        {
            var mediaType = NormalizeMediaType(image.MediaType);
            return !string.IsNullOrWhiteSpace(image.CloudinaryPublicId)
                ? $"{mediaType}:{image.CloudinaryPublicId.Trim()}"
                : $"{mediaType}:{image.Url.Trim()}";
        }

        private static string BuildImageIdentity(ProductImageSeed image)
        {
            var mediaType = NormalizeMediaType(image.MediaType);
            return !string.IsNullOrWhiteSpace(image.CloudinaryPublicId)
                ? $"{mediaType}:{image.CloudinaryPublicId.Trim()}"
                : $"{mediaType}:{image.Url.Trim()}";
        }

        private static bool IsVideoMediaType(string? mediaType)
        {
            return string.Equals(mediaType, "video", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeMediaType(string? mediaType)
        {
            return IsVideoMediaType(mediaType) ? "video" : "image";
        }

        private static string BuildDetailedStorefrontImageUploadErrorMessage(Exception ex)
        {
            var detail = ExtractUploadFailureDetail(ex);

            if (ex.Message.Contains("Cloudinary is not configured", StringComparison.OrdinalIgnoreCase) ||
                ex.InnerException?.Message.Contains("Cloudinary is not configured", StringComparison.OrdinalIgnoreCase) == true)
            {
                return "Cloudinary nije konfigurisan. Dodajte ispravan ApiSecret prije otpremanja medija proizvoda.";
            }

            return string.IsNullOrWhiteSpace(detail)
                ? "Došlo je do greške prilikom otpremanja medija proizvoda."
                : $"Došlo je do greške prilikom otpremanja medija proizvoda. Detalj: {detail}";
        }

        private static string? ExtractUploadFailureDetail(Exception ex)
        {
            var candidates = new[]
            {
                ex.Message,
                ex.InnerException?.Message,
                ex.GetBaseException().Message
            };

            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                if (candidate.Contains("Failed to upload media to Cloudinary.", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return candidate.Trim();
            }

            return null;
        }

        private sealed class ProductImageSeed
        {
            public string CloudinaryPublicId { get; init; } = string.Empty;
            public string Url { get; init; } = string.Empty;
            public string? ThumbnailUrl { get; init; }
            public string? AltText { get; init; }
            public bool IsPrimary { get; init; }
            public string MediaType { get; init; } = "image";
        }

        private sealed class ActiveReservationDisplaySeed
        {
            public int TepihId { get; init; }
            public int Quantity { get; init; }
            public int? CutWidth { get; init; }
            public int? CutLength { get; init; }
        }

        private sealed record StorefrontCatalogComputedRow(
            Tepih Product,
            int EffectiveQuantity,
            int AvailableQuantity,
            decimal? M2,
            decimal? M2Total,
            string ReservedDisplay,
            string RemainingSize);
    }
}
