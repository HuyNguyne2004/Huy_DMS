using CloudDms.Auth.Infrastructure.Services;
using Microsoft.Extensions.Hosting;
namespace CloudDms.Auth.Infrastructure.Workers;
public sealed class AuthSecurityRecoveryWorker(AuthSecurityRecoveryService recovery, TimeProvider time) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await recovery.ExpireLeasesAsync(stoppingToken);
                await recovery.ReconcileExpiredFenceAsync(stoppingToken);
                await recovery.TryAdoptAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch { /* Remain locally closed until a later bounded maintenance verification succeeds. */ }
            await Task.Delay(TimeSpan.FromSeconds(1), time, stoppingToken);
        }
    }
}
