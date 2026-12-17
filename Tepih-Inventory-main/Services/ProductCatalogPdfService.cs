using Inventar.Interfaces;
using Inventar.Utils;
using Inventar.ViewModels.Inventory;
using iText.IO.Font;
using iText.IO.Image;
using iText.Kernel.Colors;
using iText.Kernel.Font;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas;
using iText.Kernel.Pdf.Event;
using iText.Kernel.Pdf.Extgstate;
using iText.Layout;
using iText.Layout.Borders;
using iText.Layout.Element;
using iText.Layout.Properties;
using System.Globalization;

namespace Inventar.Services;

public sealed class ProductCatalogPdfService : IProductCatalogPdfService
{
    private static readonly DeviceRgb BrandTeal = new(16, 92, 94);
    private static readonly DeviceRgb AccentGold = new(204, 151, 54);
    private static readonly DeviceRgb Ink = new(32, 47, 50);
    private static readonly DeviceRgb CoverBackground = new(243, 248, 246);

    private readonly HttpClient _httpClient;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<ProductCatalogPdfService> _logger;

    public ProductCatalogPdfService(
        HttpClient httpClient,
        IWebHostEnvironment environment,
        ILogger<ProductCatalogPdfService> logger)
    {
        _httpClient = httpClient;
        _environment = environment;
        _logger = logger;
    }

    public async Task<byte[]> GenerateAsync(ProductCatalogDocument catalog, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(catalog.ProductName))
        {
            throw new InvalidOperationException("A product name is required to generate a catalog.");
        }

        var groups = new List<LoadedCatalogGroup>();
        foreach (var group in catalog.Groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var images = new List<byte[]>();

            foreach (var imageUrl in group.ImageUrls.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var imageBytes = await TryLoadImageAsync(imageUrl, cancellationToken);
                if (imageBytes != null)
                {
                    images.Add(imageBytes);
                }
            }

            // A page without a product photo would not serve as a usable catalog page.
            if (images.Count > 0)
            {
                groups.Add(new LoadedCatalogGroup(group, images));
            }
        }

        if (groups.Count == 0)
        {
            throw new InvalidOperationException("No eligible product group has accessible gallery images.");
        }

        var fontPath = System.IO.Path.Combine(_environment.WebRootPath, "fonts", "arial.ttf");
        if (!File.Exists(fontPath))
        {
            _logger.LogError("Catalog PDF font file is missing at {FontPath}.", fontPath);
            throw new FileNotFoundException("Catalog PDF font file was not found.", fontPath);
        }

        var font = PdfFontFactory.CreateFont(
            fontPath,
            PdfEncodings.IDENTITY_H,
            PdfFontFactory.EmbeddingStrategy.PREFER_EMBEDDED);

        using var stream = new MemoryStream();
        using var writer = new PdfWriter(stream);
        using var pdf = new PdfDocument(writer);
        pdf.SetDefaultPageSize(PageSize.A4);
        pdf.AddEventHandler(PdfDocumentEvent.START_PAGE, new CatalogBackgroundHandler());

        using var document = new Document(pdf, PageSize.A4);
        document.SetMargins(42, 42, 42, 42);
        document.SetFont(font);
        document.SetFontColor(Ink);

        AddCoverPage(document, catalog);

        foreach (var group in groups)
        {
            pdf.SetDefaultPageSize(group.Images.Count == 2 ? PageSize.A4.Rotate() : PageSize.A4);
            document.Add(new AreaBreak(AreaBreakType.NEXT_PAGE));
            AddGroupPage(document, catalog, group, font);
        }

        document.Close();
        return stream.ToArray();
    }

    public string GetFileName(string productName)
    {
        var sanitized = string.IsNullOrWhiteSpace(productName) ? "Product" : productName.Trim();
        foreach (var invalidCharacter in System.IO.Path.GetInvalidFileNameChars())
        {
            sanitized = sanitized.Replace(invalidCharacter, '_');
        }

        sanitized = sanitized.Replace('/', '-').Replace('\\', '-').Trim();
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            sanitized = "Product";
        }

        var createdOn = DateTime.Now.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
        return $"Catalog - {sanitized[..Math.Min(sanitized.Length, 120)]} - {createdOn}.pdf";
    }

    private void AddCoverPage(Document document, ProductCatalogDocument catalog)
    {
        var logoPath = System.IO.Path.Combine(_environment.WebRootPath, "KHLOGO-supplied.png");
        if (File.Exists(logoPath))
        {
            document.Add(new Image(ImageDataFactory.Create(File.ReadAllBytes(logoPath)))
                .ScaleToFit(225, 225)
                .SetHorizontalAlignment(HorizontalAlignment.CENTER)
                .SetMarginTop(125)
                .SetMarginBottom(28));
        }

        document.Add(new Paragraph(catalog.Title.ToUpperInvariant())
            .SetTextAlignment(TextAlignment.CENTER)
            .SetFontColor(BrandTeal)
            .SetFontSize(25)
            .SetCharacterSpacing(4.2f)
            .SimulateBold()
            .SetMarginBottom(18));

        document.Add(new Paragraph(catalog.ProductName)
            .SetTextAlignment(TextAlignment.CENTER)
            .SetFontColor(Ink)
            .SetFontSize(42)
            .SetMultipliedLeading(1.08f)
            .SimulateBold()
            .SetMarginBottom(24));

        var rule = new Table(1)
            .UseAllAvailableWidth()
            .SetBorder(Border.NO_BORDER)
            .SetMarginLeft(95)
            .SetMarginRight(95)
            .SetMarginBottom(0);
        rule.AddCell(new Cell()
            .SetBorder(Border.NO_BORDER)
            .SetBackgroundColor(AccentGold)
            .SetHeight(3));
        document.Add(rule);

    }

    private static void AddGroupPage(
        Document document,
        ProductCatalogDocument catalog,
        LoadedCatalogGroup group,
        PdfFont accentFont)
    {
        var heading = new Table(UnitValue.CreatePercentArray([1, 1]))
            .UseAllAvailableWidth()
            .SetBorder(Border.NO_BORDER)
            .SetMarginBottom(16);

        heading.AddCell(CreateHeaderCell(catalog.ModelLabel, DisplayValue(group.Group.Model), TextAlignment.LEFT));
        heading.AddCell(CreateHeaderCell(catalog.ColorLabel, DisplayValue(group.Group.Color), TextAlignment.RIGHT));
        document.Add(heading);

        AddImageLayout(document, group.Images);

        var availableSizes = group.Group.AvailableSizes.Count == 0
            ? "-"
            : string.Join("  •  ", group.Group.AvailableSizes);
        var availability = new Paragraph()
            .SetTextAlignment(TextAlignment.CENTER)
            .SetMarginTop(8)
            .SetMarginBottom(0)
            .SetFontColor(BrandTeal)
            .SetFont(accentFont)
            .SetFontSize(14)
            .SetCharacterSpacing(0.75f)
            .SimulateItalic();
        availability.Add(new Text($"{catalog.AvailableLabel.ToUpperInvariant()}: ").SimulateBold().SimulateItalic());
        availability.Add(new Text(availableSizes)
            .SetFontColor(Ink)
            .SetFont(accentFont)
            .SetFontSize(16)
            .SimulateBold()
            .SimulateItalic());
        document.Add(availability);
    }

    private static void AddImageLayout(Document document, IReadOnlyList<byte[]> images)
    {
        switch (images.Count)
        {
            case 1:
                // Give a single image slightly more room and set it lower in the page.
                AddImageRow(document, images, 510f, 550f, marginTop: 14f);
                return;
            case 2:
                AddImageRow(document, images, 365f, 390f);
                return;
            case 3:
                AddImageRow(document, images.Take(1).ToList(), 505f, 315f, marginBottom: 6f);
                AddImageRow(document, images.Skip(1).ToList(), 252f, 265f);
                return;
            case 4:
                AddImageRow(document, images.Take(2).ToList(), 252f, 300f, marginBottom: 6f);
                AddImageRow(document, images.Skip(2).ToList(), 252f, 300f);
                return;
        }

        for (var index = 0; index < images.Count; index += 3)
        {
            var rowImages = images.Skip(index).Take(3).ToList();
            AddImageRow(document, rowImages, rowImages.Count == 1 ? 490f : rowImages.Count == 2 ? 245f : 158f, 190f);
        }
    }

    private static void AddImageRow(
        Document document,
        IReadOnlyList<byte[]> images,
        float maxWidth,
        float maxHeight,
        float marginTop = 0,
        float marginBottom = 10)
    {
        var row = new Table(UnitValue.CreatePercentArray(Enumerable.Repeat(1f, images.Count).ToArray()))
            .UseAllAvailableWidth()
            .SetBorder(Border.NO_BORDER)
            .SetMarginTop(marginTop)
            .SetMarginBottom(marginBottom);

        foreach (var imageBytes in images)
        {
            row.AddCell(new Cell()
                .SetBorder(Border.NO_BORDER)
                .SetPadding(0)
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .Add(new Image(ImageDataFactory.Create(imageBytes))
                    .ScaleToFit(maxWidth, maxHeight)
                    .SetHorizontalAlignment(HorizontalAlignment.CENTER)));
        }

        document.Add(row);
    }

    private static Cell CreateHeaderCell(string label, string value, TextAlignment alignment)
    {
        var cell = new Cell()
            .SetBorder(Border.NO_BORDER)
            .SetPadding(0)
            .SetTextAlignment(alignment);
        cell.Add(new Paragraph(label.ToUpperInvariant())
            .SetMargin(0)
            .SetFontColor(BrandTeal)
            .SetFontSize(9)
            .SetCharacterSpacing(0.9f));
        cell.Add(new Paragraph(value)
            .SetMargin(0)
            .SetFontColor(Ink)
            .SetFontSize(18)
            .SimulateBold());
        return cell;
    }

    private async Task<byte[]?> TryLoadImageAsync(string imageUrl, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
        {
            return null;
        }

        try
        {
            if (Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                using var response = await _httpClient.GetAsync(uri, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Catalog image could not be downloaded from {ImageUrl}. Status: {StatusCode}", imageUrl, response.StatusCode);
                    return null;
                }

                return await response.Content.ReadAsByteArrayAsync(cancellationToken);
            }

            var relativePath = imageUrl.TrimStart('/', '\\').Replace('/', System.IO.Path.DirectorySeparatorChar);
            var localPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(_environment.WebRootPath, relativePath));
            var webRootPath = System.IO.Path.GetFullPath(_environment.WebRootPath + System.IO.Path.DirectorySeparatorChar);
            if (!localPath.StartsWith(webRootPath, StringComparison.OrdinalIgnoreCase) || !File.Exists(localPath))
            {
                return null;
            }

            return await File.ReadAllBytesAsync(localPath, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or ArgumentException)
        {
            _logger.LogWarning(exception, "Catalog image could not be read from {ImageUrl}.", imageUrl);
            return null;
        }
    }

    private static string DisplayValue(string value) => string.IsNullOrWhiteSpace(value) ? "-" : value;

    private sealed record LoadedCatalogGroup(ProductCatalogGroup Group, List<byte[]> Images);

    private sealed class CatalogBackgroundHandler : AbstractPdfDocumentEventHandler
    {
        protected override void OnAcceptedEvent(AbstractPdfDocumentEvent @event)
        {
            if (@event is not PdfDocumentEvent documentEvent)
            {
                return;
            }

            var page = documentEvent.GetPage();
            var pageSize = page.GetPageSize();
            var canvas = new PdfCanvas(page.NewContentStreamBefore(), page.GetResources(), documentEvent.GetDocument());

            canvas.SaveState()
                .SetFillColor(CoverBackground)
                .Rectangle(pageSize.GetLeft(), pageSize.GetBottom(), pageSize.GetWidth(), pageSize.GetHeight())
                .Fill()
                .RestoreState();

            DrawCatalogPattern(canvas, pageSize);
        }

        private static void DrawCatalogPattern(PdfCanvas canvas, Rectangle pageSize)
        {
            var width = pageSize.GetWidth();
            var height = pageSize.GetHeight();

            // Keep the more frequent decoration on the perimeter, behind the content.
            DrawRing(canvas, width * 0.03f, height * 0.13f, 118f, BrandTeal, 0.2f, 1.45f);
            DrawRing(canvas, width * 0.09f, height * 0.18f, 82f, AccentGold, 0.24f, 1.2f);
            DrawRing(canvas, width * 0.05f, height * 0.84f, 92f, BrandTeal, 0.17f, 1.2f);
            DrawRing(canvas, width * 0.12f, height * 0.79f, 60f, AccentGold, 0.22f, 1.05f);
            DrawRing(canvas, width * 0.97f, height * 0.86f, 132f, BrandTeal, 0.2f, 1.45f);
            DrawRing(canvas, width * 0.9f, height * 0.8f, 96f, AccentGold, 0.23f, 1.2f);
            DrawRing(canvas, width * 0.96f, height * 0.15f, 114f, BrandTeal, 0.18f, 1.35f);
            DrawRing(canvas, width * 0.88f, height * 0.21f, 74f, AccentGold, 0.22f, 1.1f);
            DrawRing(canvas, width * 0.02f, height * 0.49f, 56f, AccentGold, 0.16f, 0.95f);
            DrawRing(canvas, width * 0.98f, height * 0.5f, 64f, BrandTeal, 0.16f, 1f);
        }

        private static void DrawRing(PdfCanvas canvas, float x, float y, float radius, DeviceRgb color, float opacity, float lineWidth)
        {
            canvas.SaveState()
                .SetStrokeColor(color)
                .SetLineWidth(lineWidth)
                .SetExtGState(new PdfExtGState().SetStrokeOpacity(opacity))
                .Circle(x, y, radius)
                .Stroke()
                .RestoreState();
        }
    }
}
