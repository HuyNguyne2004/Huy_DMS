using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

public sealed class SecurityRecoveryWorker(IServiceScopeFactory scopes, ISecurityReadiness readiness,
    ILogger<SecurityRecoveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RecoverIfClosedAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Security recovery failed: {Message}", ex.Message);
            }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
    public async Task RecoverIfClosedAsync(CancellationToken ct)
    {
        try { await readiness.AssertReadyAsync(ct); return; }
        catch (CleanArchCqrs.Application.Common.Exceptions.SecurityUnavailableException) { }
        using var scope = scopes.CreateScope();
        var rebuilder = scope.ServiceProvider.GetRequiredService<ISecurityRecoveryCoordinator>();
        try { await rebuilder.RecoverOrJoinAsync(ct); }
        finally
        {
            if (rebuilder is CleanArchCqrs.Infrastructure.Security.SecurityRebuilder recovery)
                logger.LogInformation("Security recovery generation {Generation}, pending {PendingCount}, duration {DurationMs} ms.",
                    recovery.Generation, recovery.PendingCount, recovery.RecoveryDuration.TotalMilliseconds);
        }
    }
}
