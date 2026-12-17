namespace Inventar.ViewModels.Sales
{
    public class PerDayViewModel
    {
        public DateOnly? StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
        public bool IncludeKasmir { get; set; } = true;
        public bool IncludeNagrada { get; set; } = true;
        public int RequestedRowLimit { get; set; } = 300;
        public bool HasMoreRows { get; set; }
        public List<PerDayDailyReportViewModel> DailyReports { get; set; } = new();
        public List<PerDayWarningViewModel> Warnings { get; set; } = new();
    }
}
