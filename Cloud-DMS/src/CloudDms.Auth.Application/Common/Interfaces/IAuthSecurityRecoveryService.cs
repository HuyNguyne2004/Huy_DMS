using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Application.Common.Interfaces;

public interface IAuthSecurityRecoveryService
{
    Task<AuthRecoveryAcknowledgement> PrepareAsync(AuthRecoveryRequest request, string owner, CancellationToken ct);
    Task<AuthRecoveryAcknowledgement> VerifyExistingAsync(AuthRecoveryRequest request, string authWatermark, string owner, CancellationToken ct);
    Task ApproveAsync(string leaseId, string owner, CancellationToken ct);
    Task<AuthRecoveryAcknowledgement> RenewAsync(string leaseId, string owner, CancellationToken ct);
    Task AbortAsync(string leaseId, string owner, CancellationToken ct);
    Task DisposeLeaseAsync(string leaseId, string owner, CancellationToken ct);
    Task<AuthSessionSnapshotPage> SnapshotAsync(string leaseId, string owner, string? cursor, CancellationToken ct);
    /// <summary>Xóa các OutboxMessage mồ côi đã published mà UserId không còn tồn tại trong Identities.</summary>
    Task<int> PurgeOrphanedOutboxMessagesAsync(CancellationToken ct);
}
