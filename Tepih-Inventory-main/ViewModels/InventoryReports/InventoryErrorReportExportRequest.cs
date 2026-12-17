namespace Inventar.ViewModels.InventoryReports
{
    public class InventoryErrorReportExportRequest
    {
        public string Heading { get; set; } = string.Empty;
        public List<string> ProductNames { get; set; } = new();
        public bool IncludeKasmir { get; set; } = true;
        public bool IncludeNagrada { get; set; } = true;
        public bool IncludeUnit { get; set; } = true;
        public bool IncludeM2 { get; set; } = true;
    }
}
