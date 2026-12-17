using ClosedXML.Excel;
using iText.Kernel.Font;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas;
using iText.Kernel.Pdf.Event;
using iText.Layout;
using iText.Layout.Element;
using iText.Layout.Properties;
using Inventar.Resources;
using System.Globalization;

namespace Inventar.Utils;

public static class ExportPrintDateHelper
{
    private const float PdfHeaderLeftOffset = 20f;
        private const float PdfHeaderTopOffset = 22f;

    public static string GetPrintDateText(DateTime? printedAt = null)
    {
        var timestamp = printedAt ?? DateTime.Now;
        return $"{Resource.PrintDate}: {timestamp.ToString("dd.MM.yyyy HH:mm", CultureInfo.CurrentCulture)}";
    }

    public static void AddPdfHeader(
        PdfDocument pdf,
        PdfFont font,
        DateTime? printedAt = null,
        string? rightHeaderText = null)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        ArgumentNullException.ThrowIfNull(font);
        pdf.AddEventHandler(
            PdfDocumentEvent.END_PAGE,
            new PdfPrintDateHeaderHandler(GetPrintDateText(printedAt), rightHeaderText, font));
    }

    public static void AddExcelHeaders(XLWorkbook workbook, DateTime? printedAt = null)
    {
        ArgumentNullException.ThrowIfNull(workbook);

        var printDateText = GetPrintDateText(printedAt);
        foreach (var worksheet in workbook.Worksheets)
        {
            worksheet.PageSetup.Header.Left.AddText(printDateText);
        }
    }

    private sealed class PdfPrintDateHeaderHandler : AbstractPdfDocumentEventHandler
    {
        private readonly string _printDateText;
        private readonly string? _rightHeaderText;
        private readonly PdfFont _font;

        public PdfPrintDateHeaderHandler(string printDateText, string? rightHeaderText, PdfFont font)
        {
            _printDateText = printDateText;
            _rightHeaderText = rightHeaderText;
            _font = font;
        }

        protected override void OnAcceptedEvent(AbstractPdfDocumentEvent @event)
        {
            if (@event is not PdfDocumentEvent documentEvent)
            {
                return;
            }

            var page = documentEvent.GetPage();
            var pageSize = page.GetPageSize();
            var pdfCanvas = new PdfCanvas(page.NewContentStreamAfter(), page.GetResources(), documentEvent.GetDocument());
            var canvas = new Canvas(pdfCanvas, pageSize);

            canvas.ShowTextAligned(
                new Paragraph(_printDateText)
                    .SetFont(_font)
                    .SetFontSize(8)
                    .SetMargin(0),
                pageSize.GetLeft() + PdfHeaderLeftOffset,
                pageSize.GetTop() - PdfHeaderTopOffset,
                TextAlignment.LEFT);

            if (!string.IsNullOrWhiteSpace(_rightHeaderText))
            {
                canvas.ShowTextAligned(
                    new Paragraph(_rightHeaderText)
                        .SetFont(_font)
                        .SetFontSize(8)
                        .SetMargin(0),
                    pageSize.GetRight() - PdfHeaderLeftOffset,
                    pageSize.GetTop() - PdfHeaderTopOffset,
                    TextAlignment.RIGHT);
            }

            canvas.Close();
        }
    }
}
