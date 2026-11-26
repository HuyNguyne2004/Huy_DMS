namespace CleanArchCqrs.Application.Common.Interfaces;

public interface ISecurityRebuilder
{
    Task<string> RebuildAsync(CancellationToken ct);
}

public sealed record SecurityRecoveryRuntime(string ServerRunId, long Epoch);
public interface ISecurityRecoveryCoordinator
{
    Task<string> RecoverOrJoinAsync(CancellationToken ct);
}
public sealed record SecurityRecoveryRequest(string Generation, SecurityRecoveryRuntime Runtime, string DmsWatermark);
public sealed record AuthSecurityRecoveryAcknowledgement(string Generation, string ServerRunId, string DurableWatermark)
{
    public string LeaseId { get; init; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; init; }
}

// Auth giữ freeze/reconcile guard từ Prepare đến Dispose; Abort luôn giữ read gate đóng.
public interface IAuthSecurityRecoveryParticipant
{
    Task<IAuthSecurityRecoveryLease> PrepareAsync(SecurityRecoveryRequest request, CancellationToken ct);
    // Join không rewrite Auth keys; chứng minh snapshot khớp DB Auth dưới freeze.
    Task<IAuthSecurityRecoveryLease> VerifyExistingAsync(SecurityRecoveryRequest request, string authWatermark, CancellationToken ct);
}

public interface IAuthSecurityRecoveryLease : IAsyncDisposable
{
    AuthSecurityRecoveryAcknowledgement Acknowledgement { get; }
    Task ApproveAsync(CancellationToken ct);
    Task AbortAsync(CancellationToken ct);
}
