using CleanArchCqrs.Application.Features.SystemAdmin.Services;

namespace CloudDms.IntegrationTests.Support;

/// <summary>No-op implementation of IStorageProviderAlertMonitor for integration tests.</summary>
internal sealed class NullStorageProviderAlertMonitor : IStorageProviderAlertMonitor
{
    public Task ReevaluateAsync(Guid providerId, CancellationToken ct = default) => Task.CompletedTask;
    public Task ReportFullAsync(Guid providerId, CancellationToken ct = default) => Task.CompletedTask;
}
