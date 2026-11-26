using System.Data;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using CloudDms.Auth.Infrastructure.Security;

namespace CloudDms.Auth.Infrastructure.Persistence;

public sealed class AuthDbContext(DbContextOptions<AuthDbContext> options) : DbContext(options), IAuthDbContext
{
    public DbSet<AuthIdentity> Identities => Set<AuthIdentity>();
    public DbSet<ExternalIdentity> ExternalIdentities => Set<ExternalIdentity>();
    public DbSet<AuthSession> Sessions => Set<AuthSession>();
    public DbSet<RefreshCredential> RefreshCredentials => Set<RefreshCredential>();
    public DbSet<AuthOutboxMessage> OutboxMessages => Set<AuthOutboxMessage>();
    public DbSet<Invitation> Invitations => Set<Invitation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        AuthEntityConfigurations.Configure(modelBuilder, Database.IsMySql());

    public async Task<T> ExecuteIdentityMutationAsync<T>(Guid userId, Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        await using var guard = Database.IsMySql() ? await AuthMutationGuard.AcquireAsync(this, false, ct) : null;
        if (guard is not null) await guard.LockIdentityAsync(userId, ct);
        ChangeTracker.Clear();
        await using var transaction = await Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var result = await action(ct); await transaction.CommitAsync(ct); return result;
    }

    public async Task<T> ExecuteSerializableAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        await using var guard = Database.IsMySql() ? await AuthMutationGuard.AcquireAsync(this, false, ct) : null;
        for (var attempt = 0; ; attempt++)
        {
            await using var transaction = await Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            try
            {
                var result = await action(ct);
                await transaction.CommitAsync(ct);
                return result;
            }
            catch (Exception error) when (attempt < 3 && Retryable(error))
            {
                // 1205 chỉ rollback statement: phải rollback toàn transaction thành công trước retry.
                await transaction.RollbackAsync(ct);
                ChangeTracker.Clear();
                await Task.Delay(TimeSpan.FromMilliseconds(25 * (attempt + 1)), ct);
            }
        }
    }

    private static bool Retryable(Exception error)
    {
        // Pomelo có thể bọc deadlock; không retry lỗi network/timeout/commit mơ hồ.
        for (Exception? current = error; current is not null; current = current.InnerException)
            if (current is DbUpdateConcurrencyException
                || current is MySqlException { Number: 1062 or 1213 or 1205 }) return true;
        return false;
    }
}
