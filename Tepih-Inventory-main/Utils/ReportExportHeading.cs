namespace Inventar.Utils
{
    public readonly record struct ReportExportHeading(
        string Title,
        string LeftFilterSummary,
        string RightFilterSummary)
    {
        private const char Separator = '\u001f';

        public bool HasFilterSummary =>
            !string.IsNullOrWhiteSpace(LeftFilterSummary) ||
            !string.IsNullOrWhiteSpace(RightFilterSummary);

        public string FilterSummary
        {
            get
            {
                if (string.IsNullOrWhiteSpace(LeftFilterSummary))
                {
                    return RightFilterSummary;
                }

                if (string.IsNullOrWhiteSpace(RightFilterSummary))
                {
                    return LeftFilterSummary;
                }

                return string.Concat(LeftFilterSummary, "  |  ", RightFilterSummary);
            }
        }

        public static string Combine(string title, string? filterSummary)
        {
            return Combine(title, null, filterSummary);
        }

        public static string Combine(string title, string? leftFilterSummary, string? rightFilterSummary)
        {
            var normalizedLeftFilterSummary = leftFilterSummary?.Trim() ?? string.Empty;
            var normalizedRightFilterSummary = rightFilterSummary?.Trim() ?? string.Empty;

            return string.IsNullOrWhiteSpace(normalizedLeftFilterSummary) &&
                   string.IsNullOrWhiteSpace(normalizedRightFilterSummary)
                ? title
                : string.Concat(
                    title,
                    Separator,
                    normalizedLeftFilterSummary,
                    Separator,
                    normalizedRightFilterSummary);
        }

        public static ReportExportHeading Parse(string? value)
        {
            var heading = value ?? string.Empty;
            var separatorIndex = heading.IndexOf(Separator);

            return separatorIndex < 0
                ? new ReportExportHeading(heading, string.Empty, string.Empty)
                : ParseFilterSummaries(
                    heading[..separatorIndex],
                    heading[(separatorIndex + 1)..]);
        }

        private static ReportExportHeading ParseFilterSummaries(string title, string summaries)
        {
            var separatorIndex = summaries.IndexOf(Separator);

            // Existing exports contain only the right-side warehouse summary.
            return separatorIndex < 0
                ? new ReportExportHeading(title, string.Empty, summaries)
                : new ReportExportHeading(
                    title,
                    summaries[..separatorIndex],
                    summaries[(separatorIndex + 1)..]);
        }
    }
}
