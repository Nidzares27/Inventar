using System.Globalization;

namespace Inventar.Utils
{
    public static class DecimalPrecision
    {
        public const int Scale = 2;

        // Matches Excel's ROUND behavior so browser, PDF, and spreadsheet exports agree.
        public static decimal Round(decimal value) =>
            Math.Round(value, Scale, MidpointRounding.AwayFromZero);

        public static decimal? Round(decimal? value) =>
            value.HasValue ? Round(value.Value) : null;

        public static string Format(decimal value) =>
            Round(value).ToString("0.00", CultureInfo.InvariantCulture);

        public static string FormatOrEmpty(decimal? value) =>
            value.HasValue ? Format(value.Value) : string.Empty;
    }
}
