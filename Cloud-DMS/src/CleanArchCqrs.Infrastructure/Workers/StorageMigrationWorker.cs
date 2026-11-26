using CleanArchCqrs.Application.Features.SystemAdmin.StorageMigrations;
using CleanArchCqrs.Infrastructure.StorageMigrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;

namespace CleanArchCqrs.Infrastructure.Workers;

public sealed class StorageMigrationWorker(IServiceScopeFactory scopes, MigrationOperationGate gate,
    ILogger<StorageMigrationWorker> logger, IConfiguration configuration) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;
            Guid? processing = null;
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue<int?>("StorageMigration:StepTimeoutSeconds") ?? 300, 30, 3600)));
                await using var lease = await gate.EnterAsync(null, true, deadline.Token);
                using var scope = scopes.CreateScope();
                var processor = scope.ServiceProvider.GetRequiredService<StorageMigrationService>();
                try { worked = await processor.ProcessOneAsync(MigrationOperationGate.Cancellation(lease, deadline.Token)); }
                finally { processing = processor.ProcessingJobId; }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (OperationCanceledException)
            {
                try
                {
                    await using var lease = await gate.EnterAsync(null, true, stoppingToken);
                    using var scope = scopes.CreateScope();
                    if (processing is Guid id) await scope.ServiceProvider.GetRequiredService<StorageMigrationService>().RecordTimeoutAsync(id, stoppingToken);
                }
                catch { logger.LogWarning("Storage migration timeout reconciliation deferred."); }
            }
            catch { logger.LogWarning("Storage migration iteration deferred; checkpoint retained."); }
            await Task.Delay(worked ? 250 : 5000, stoppingToken);
        }
    }
}
