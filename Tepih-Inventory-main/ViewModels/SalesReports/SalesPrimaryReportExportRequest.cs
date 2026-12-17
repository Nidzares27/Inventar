namespace Inventar.ViewModels.SalesReports
{
    public class SalesPrimaryReportExportRequest
    {
        public string Heading { get; set; } = string.Empty;
        public List<string> Keys { get; set; } = new();
        public bool UseCustomTable { get; set; }
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public bool IncludeKasmir { get; set; } = true;
        public bool IncludeNagrada { get; set; } = true;
        public bool IncludeUnit { get; set; } = true;
        public bool IncludeM2 { get; set; } = true;
    }
}
