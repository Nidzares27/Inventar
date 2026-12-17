namespace Inventar.ViewModels.InventoryReports
{
    public class InventoryColorReportExportRequest
    {
        public string Heading { get; set; } = string.Empty;
        public List<string> Colors { get; set; } = new();
        public bool UseCustomTable { get; set; }
        public bool IncludeKasmir { get; set; } = true;
        public bool IncludeNagrada { get; set; } = true;
        public bool IncludeUnit { get; set; } = true;
        public bool IncludeM2 { get; set; } = true;
    }
}
