using Inventar.Interfaces;
using Microsoft.Data.SqlClient;

namespace Inventar.Services
{
    public class ExpiredReservationCleanupService : BackgroundService
    {
        private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan DatabaseReconnectInterval = TimeSpan.FromMinutes(1);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ExpiredReservationCleanupService> _logger;

        public ExpiredReservationCleanupService(
            IServiceScopeFactory scopeFactory,
            ILogger<ExpiredReservationCleanupService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var nextRunDelay = CleanupInterval;

                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var orderProcessingService = scope.ServiceProvider.GetRequiredService<IWebOrderProcessingService>();
                    await orderProcessingService.ExpireReservationsAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (SqlException ex) when (ex.Number == 53)
                {
                    // A missing network path is normally a temporary database-host connectivity issue.
                    nextRunDelay = DatabaseReconnectInterval;
                    _logger.LogWarning(
                        ex,
                        "Expired reservation cleanup could not reach SQL Server. It will retry in {RetryDelay}.",
                        DatabaseReconnectInterval);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Expired reservation cleanup failed.");
                }

                await Task.Delay(nextRunDelay, stoppingToken);
            }
        }
    }
}
