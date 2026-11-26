namespace CloudDms.Auth.Application.Common.Interfaces;
public interface IAuthIdentityStateStore
{
    Task<string> BlockAsync(Guid userId, Guid operationId, long expectedVersion, Guid? expectedPendingOperation, CancellationToken ct);
    Task<CloudDms.Auth.Application.Common.Models.AuthIdentityState> ReadCurrentAsync(Guid userId, CancellationToken ct);
}
