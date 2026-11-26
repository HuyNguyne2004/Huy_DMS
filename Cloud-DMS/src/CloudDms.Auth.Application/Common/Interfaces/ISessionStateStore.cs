using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Application.Common.Interfaces;
public interface ISessionStateStore
{
    Task BlockAsync(Guid sessionId, Guid operationId, CancellationToken ct);
    Task<SessionBlockResult> BlockAsync(SessionBlockContext context, CancellationToken ct);
    Task PublishAsync(SessionState state, CancellationToken ct);
    Task ConfirmAsync(SessionState state, CancellationToken ct);
    Task ReblockAsync(SessionState state, CancellationToken ct);
}
