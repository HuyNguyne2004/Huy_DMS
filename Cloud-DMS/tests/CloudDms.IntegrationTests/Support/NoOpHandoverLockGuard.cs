using CleanArchCqrs.Application.Features.Drive.Services;

namespace CloudDms.IntegrationTests.Support;

/// <summary>No-op implementation of IHandoverLockGuard for integration tests that don't test handover locking.</summary>
public sealed class NoOpHandoverLockGuard : IHandoverLockGuard
{
    public Task EnsureNotLockedAsync(Guid? folderId, CancellationToken ct) => Task.CompletedTask;
}
