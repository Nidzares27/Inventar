namespace Inventar.Utils
{
    public readonly record struct ReportExportHeading(string Title, string FilterSummary)
    {
        private const char Separator = '\u001f';

        public static string Combine(string title, string? filterSummary)
        {
            return string.IsNullOrWhiteSpace(filterSummary)
                ? title
                : string.Concat(title, Separator, filterSummary);
        }

        public static ReportExportHeading Parse(string? value)
        {
            var heading = value ?? string.Empty;
            var separatorIndex = heading.IndexOf(Separator);

            return separatorIndex < 0
                ? new ReportExportHeading(heading, string.Empty)
                : new ReportExportHeading(
                    heading[..separatorIndex],
                    heading[(separatorIndex + 1)..]);
        }
    }
}
