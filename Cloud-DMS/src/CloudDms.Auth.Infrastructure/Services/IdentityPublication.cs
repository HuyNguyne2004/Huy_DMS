using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
namespace CloudDms.Auth.Infrastructure.Services;
public sealed class IdentityPublication(AuthDbContext db, ISecurityRedis redis, TimeProvider time) : IIdentityPublication
{
    public async Task PublishAsync(Guid userId, CancellationToken ct)
    {
        await using var guard = await AuthMutationGuard.AcquireAsync(db, false, ct);
        await guard.LockIdentityAsync(userId, ct); db.ChangeTracker.Clear();
        var identity = await db.Identities.AsNoTracking().SingleAsync(x => x.UserId == userId, ct);
        await AuthIdentityOutboxPublisher.PublishHeldAsync(db, redis, identity, time.GetUtcNow(), ct);
    }
}
