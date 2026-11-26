namespace CloudDms.Auth.Application.Common.Models;

public sealed record AuthRecoveryRuntime(string ServerRunId, long Epoch);
public sealed record AuthRecoveryRequest(string Generation, AuthRecoveryRuntime Runtime, string DmsWatermark);
public sealed record AuthRecoveryAcknowledgement(string Generation, string ServerRunId, string DurableWatermark, string LeaseId, DateTimeOffset ExpiresAt);
public sealed record AuthRecoveryVerifyRequest(AuthRecoveryRequest Request, string AuthWatermark);
public sealed record AuthSessionSnapshot(Guid UserId, Guid SessionId, bool IsActive, DateTimeOffset ExpiresAt, long Version);
public sealed record AuthSessionSnapshotPage(IReadOnlyList<AuthSessionSnapshot> Sessions, string? NextCursor);
