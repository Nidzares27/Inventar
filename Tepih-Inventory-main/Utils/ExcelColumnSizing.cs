using ClosedXML.Excel;

namespace Inventar.Utils;

public static class ExcelColumnSizing
{
    public static void FitVisibleColumns(XLWorkbook workbook, bool preserveConfiguredMinimumWidths = true)
    {
        ExportPrintDateHelper.AddExcelHeaders(workbook);

        foreach (var worksheet in workbook.Worksheets)
        {
            foreach (var column in worksheet.ColumnsUsed())
            {
                if (column.IsHidden)
                    continue;

                var originalWidth = column.Width;
                column.AdjustToContents();
                var fittedWidth = column.Width + 1;
                column.Width = Math.Min(
                    255,
                    preserveConfiguredMinimumWidths
                        ? Math.Max(originalWidth, fittedWidth)
                        : Math.Max(1, fittedWidth));
            }

            // ClosedXML's auto-fit skips merged cells; share their text width across visible columns.
            foreach (var range in worksheet.MergedRanges)
            {
                var cell = range.FirstCell();
                if (cell.HasFormula || cell.DataType != XLDataType.Text)
                    continue;

                var text = cell.GetString();
                var requiredWidth = text.Split('\n').Max(line => line.Sum(character => character > 255 ? 2 : 1)) + 2;
                var columns = Enumerable.Range(range.RangeAddress.FirstAddress.ColumnNumber,
                        range.RangeAddress.LastAddress.ColumnNumber - range.RangeAddress.FirstAddress.ColumnNumber + 1)
                    .Select(worksheet.Column)
                    .Where(column => !column.IsHidden)
                    .ToList();
                if (columns.Count == 0)
                    continue;

                var additionalWidth = Math.Max(0, requiredWidth - columns.Sum(column => column.Width)) / columns.Count;
                foreach (var column in columns)
                    column.Width = Math.Min(255, column.Width + additionalWidth);
            }
        }
    }
}
