using CloudDms.Auth.Domain.Entities;
using Microsoft.EntityFrameworkCore;
namespace CloudDms.Auth.Application.Common.Interfaces;
public interface IAuthDbContext
{
    DbSet<AuthIdentity> Identities { get; }
    DbSet<ExternalIdentity> ExternalIdentities { get; }
    DbSet<AuthSession> Sessions { get; }
    DbSet<RefreshCredential> RefreshCredentials { get; }
    DbSet<AuthOutboxMessage> OutboxMessages { get; }
    DbSet<Invitation> Invitations { get; }
    Task<int> SaveChangesAsync(CancellationToken ct);
    // Delegate chỉ thao tác DB; không gọi Redis/dịch vụ ngoài trong vùng có retry.
    Task<T> ExecuteSerializableAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct);
    // One attempt; external blocking publication must never be replayed by a DB retry.
    Task<T> ExecuteIdentityMutationAsync<T>(Guid userId, Func<CancellationToken, Task<T>> action, CancellationToken ct);
}
