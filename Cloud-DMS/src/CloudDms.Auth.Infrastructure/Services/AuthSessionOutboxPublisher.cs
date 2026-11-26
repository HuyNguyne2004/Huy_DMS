using System.Data;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Infrastructure.Services;

internal static class AuthSessionOutboxPublisher
{
    // Caller holds shared global + family guard through publication and durable ACK.
    internal static async Task PublishHeldAsync(AuthDbContext db, ISessionStateStore store, SessionState state, DateTimeOffset now, CancellationToken ct)
    {
        var confirmed = false;
        try
        {
            await store.PublishAsync(state, ct);
            await AcknowledgeAsync(db, state, now, false, ct);
            await store.ConfirmAsync(state, ct);
            confirmed = true;
            await AcknowledgeAsync(db, state, now, true, ct);
        }
        catch
        {
            // A definite Confirm ACK already proves the durable projection. A lost final DB ACK
            // must not reblock a possibly completed ledger entry that the worker will not select.
            if (confirmed) throw;
            // Confirm may have executed without an ACK. Block only this exact version/operation/generation.
            using var repair = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await store.ReblockAsync(state, repair.Token); } catch { }
            throw;
        }
    }

    private static async Task AcknowledgeAsync(AuthDbContext db, SessionState state, DateTimeOffset now, bool confirmed, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var session = await db.Sessions.FromSqlInterpolated($"SELECT * FROM Sessions WHERE SessionId={state.SessionId} FOR UPDATE").SingleAsync(ct);
        var message = await db.OutboxMessages.SingleAsync(x => x.OperationId == state.OperationId, ct);
        if (session.Version != state.Version || session.PendingOperationId != state.OperationId || message.Version != state.Version)
            throw new SecurityUnavailableException();
        if (confirmed)
        {
            if (message.ProjectionAppliedAt is null) throw new SecurityUnavailableException();
            message.PublishedAt = now; session.PendingOperationId = null;
        }
        else message.ProjectionAppliedAt ??= now;
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
    }
}
