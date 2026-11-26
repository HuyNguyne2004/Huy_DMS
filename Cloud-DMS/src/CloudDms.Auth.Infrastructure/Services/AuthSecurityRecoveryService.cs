using System.Collections.Concurrent;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudDms.Auth.Infrastructure.Services;

public sealed class AuthSecurityRecoveryService(IServiceScopeFactory scopes, RedisSecurityClient redis, TimeProvider time, TimeSpan? leaseDuration = null)
    : IAuthSecurityRecoveryService, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, Lease> _leases = new(StringComparer.Ordinal);
    private readonly TimeSpan _duration = leaseDuration ?? TimeSpan.FromMinutes(5);
    private sealed class Lease(IServiceScope scope, AuthDbContext db, AuthMutationGuard guard, AuthRecoveryRequest request, AuthRecoveryRuntime runtime,
        string owner, string id, AuthRecoveryBatchLimiter limiter, long started)
    {
        public readonly IServiceScope Scope = scope;
        public readonly AuthDbContext Db = db;
        public readonly AuthMutationGuard Guard = guard;
        public readonly AuthRecoveryRequest Request = request;
        public readonly AuthRecoveryRuntime Runtime = runtime;
        public readonly string Owner = owner;
        public readonly string Id = id;
        public readonly AuthRecoveryBatchLimiter Limiter = limiter;
        public readonly SemaphoreSlim Mutex = new(1);
        public long Started = started;
        public string Watermark = string.Empty;
        public Dictionary<string, string> Entries = new(StringComparer.Ordinal);
        public bool Approved;
        public bool Ended;
        public AuthRecoveryAcknowledgement Ack => new(Request.Generation, Runtime.ServerRunId, Watermark, Id, Guard.ExpiresAt);
    }

    public Task<AuthRecoveryAcknowledgement> PrepareAsync(AuthRecoveryRequest request, string owner, CancellationToken ct)
        => BeginAsync(request, owner, null, ct);
    public Task<AuthRecoveryAcknowledgement> VerifyExistingAsync(AuthRecoveryRequest request, string authWatermark, string owner, CancellationToken ct)
        => BeginAsync(request, owner, authWatermark, ct);

    private async Task<AuthRecoveryAcknowledgement> BeginAsync(AuthRecoveryRequest request, string owner, string? existing, CancellationToken ct)
    {
        if (!Guid.TryParseExact(request.Generation, "N", out _) || string.IsNullOrWhiteSpace(owner) || owner.Length > 64
            || string.IsNullOrWhiteSpace(request.DmsWatermark) || request.DmsWatermark.Length > 128
            || request.Runtime is null || string.IsNullOrWhiteSpace(request.Runtime.ServerRunId)) throw new ArgumentException("Invalid recovery request.");
        redis.InvalidateApproval(); var runtime = await redis.CaptureRecoveryRuntimeAsync(ct);
        if (runtime.ServerRunId != request.Runtime.ServerRunId) throw new SecurityUnavailableException();
        await ReconcileExpiredFenceAsync(ct);
        var scope = scopes.CreateScope(); Lease? lease = null;
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>(); var id = Guid.NewGuid().ToString("N");
            var guard = await AuthMutationGuard.AcquireRecoveryAsync(db, id, owner, request.Generation, runtime.ServerRunId, _duration, ct);
            lease = new Lease(scope, db, guard, request, runtime, owner, id, new(), time.GetTimestamp());
            if (!_leases.TryAdd(id, lease)) throw new SecurityUnavailableException();
            var observedMeta = await ValidateMetaAsync(lease, existing is null ? "closed" : "ready", existing, ct);
            var reconciler = new AuthRecoveryKeyReconciler(db, redis, lease.Limiter);
            if (existing is null) await reconciler.ReconcileMarkersAsync(runtime, request.Generation, time.GetUtcNow(), ct);
            var builder = new AuthRecoveryProjectionBuilder(db, lease.Limiter, time.GetUtcNow()); await builder.BuildAsync(ct);
            lease.Watermark = builder.Watermark; lease.Entries = builder.Entries;
            if (existing is null)
            {
                foreach (var batch in builder.Entries.Select(x => new AuthRecoveryEntry(x.Key, x.Value)).Chunk(32)) await PublishAsync(lease, batch, ct);
                foreach (var batch in (await reconciler.KeysAsync(runtime, ct)).Where(x => !builder.Entries.ContainsKey(x)).Select(x => new AuthRecoveryEntry(x, null)).Chunk(32))
                    await PublishAsync(lease, batch, ct);
                await reconciler.ReconcileLedgerAsync(builder, time.GetUtcNow(), ct);
            }
            else
            {
                try
                {
                    if (existing != lease.Watermark || builder.Ledger.Values.Any(x => x.PublishedAt is null)) throw new SecurityUnavailableException();
                    await VerifyProjectionAsync(lease, ct);
                }
                catch (SecurityUnavailableException)
                {
                    await ValidateAliveAsync(lease, ct);
                    // Không tự approve watermark mới; đóng CAS để worker DMS phối hợp recovery.
                    await redis.ExecuteRecoveryAsync(runtime, "auth-recovery-close-existing", [], [observedMeta, request.Generation, runtime.ServerRunId], ct);
                    throw;
                }
            }
            await ValidateAliveAsync(lease, ct); await WriteRedisLeaseAsync(lease, ct);
            return lease.Ack;
        }
        catch
        {
            redis.InvalidateApproval();
            if (lease is not null) { _leases.TryRemove(lease.Id, out _); await EndHeldAsync(lease, true, CancellationToken.None); }
            else scope.Dispose();
            throw;
        }
    }

    public async Task ApproveAsync(string leaseId, string owner, CancellationToken ct)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct); bounded.CancelAfter(TimeSpan.FromSeconds(20)); ct = bounded.Token;
        var lease = Owned(leaseId, owner); await lease.Mutex.WaitAsync(ct);
        try
        {
            await ValidateAliveAsync(lease, ct); await VerifyProjectionAsync(lease, ct);
            await AssertRedisLeaseAsync(lease, ct);
            await redis.ApproveRecoveredAsync(lease.Request, lease.Runtime, lease.Watermark, ct); lease.Approved = true;
            await WriteRedisLeaseAsync(lease, ct);
        }
        catch { await EndHeldAsync(lease, true, CancellationToken.None); throw; }
        finally { lease.Mutex.Release(); }
    }

    public async Task<AuthRecoveryAcknowledgement> RenewAsync(string leaseId, string owner, CancellationToken ct)
    {
        var lease = Owned(leaseId, owner); await lease.Mutex.WaitAsync(ct);
        try
        {
            await ValidateAliveAsync(lease, ct); await AssertRedisLeaseAsync(lease, ct);
            await lease.Guard.RenewRecoveryAsync(_duration, ct); lease.Started = time.GetTimestamp();
            await WriteRedisLeaseAsync(lease, ct); return lease.Ack;
        }
        catch { await EndHeldAsync(lease, true, CancellationToken.None); throw; }
        finally { lease.Mutex.Release(); }
    }

    public Task AbortAsync(string leaseId, string owner, CancellationToken ct) => EndAsync(leaseId, owner, true, ct);
    public Task DisposeLeaseAsync(string leaseId, string owner, CancellationToken ct) => EndAsync(leaseId, owner, false, ct);
    private async Task EndAsync(string id, string owner, bool abort, CancellationToken ct)
    {
        if (!_leases.TryGetValue(id, out var lease)) return;
        if (lease.Owner != owner) throw new AuthRecoveryOwnershipException();
        await lease.Mutex.WaitAsync(ct);
        try
        {
            // Dispose releases after an exact coordinated ready commit; otherwise it aborts.
            if (!abort)
            {
                try { await ValidateMetaAsync(lease, "ready", lease.Watermark, ct); abort = !lease.Approved; }
                catch { abort = true; }
            }
            await EndHeldAsync(lease, abort, ct);
        }
        finally { lease.Mutex.Release(); }
    }

    private async Task EndHeldAsync(Lease lease, bool abort, CancellationToken ct)
    {
        if (lease.Ended) return; lease.Ended = true; _leases.TryRemove(lease.Id, out _);
        if (abort) redis.InvalidateApproval();
        var invalidated = false;
        try
        {
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct); bound.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var result = await redis.ExecuteRecoveryAsync(lease.Runtime, "auth-recovery-release", [],
                    [lease.Request.Generation, lease.Runtime.ServerRunId, lease.Id, abort ? "abort" : "dispose"], bound.Token);
                invalidated = result is "released" or "stale";
            }
            catch { redis.InvalidateApproval(); }
        }
        finally
        {
            try
            {
                if (invalidated) await lease.Guard.DisposeAsync();
                else await lease.Guard.AbandonRecoveryAsync();
            }
            catch { redis.InvalidateApproval(); } // dead connection leaves the committed fence for takeover
            lease.Scope.Dispose();
        }
        if (!invalidated) throw new SecurityUnavailableException();
    }

    public async Task<AuthSessionSnapshotPage> SnapshotAsync(string leaseId, string owner, string? cursor, CancellationToken ct)
    {
        var lease = Owned(leaseId, owner); await lease.Mutex.WaitAsync(ct);
        try
        {
            await ValidateAliveAsync(lease, ct);
            Guid? after = null;
            if (cursor is not null)
            {
                var parts = cursor.Split(':');
                if (parts.Length != 2 || parts[0] != leaseId || !Guid.TryParseExact(parts[1], "N", out var parsed)) throw new ArgumentException("Invalid snapshot cursor.");
                after = parsed;
            }
            await lease.Limiter.WaitAsync(ct);
            var query = after is null ? lease.Db.Sessions.FromSqlRaw("SELECT * FROM Sessions ORDER BY SessionId LIMIT 500")
                : lease.Db.Sessions.FromSqlInterpolated($"SELECT * FROM Sessions WHERE SessionId>{after.Value} ORDER BY SessionId LIMIT 500");
            var rows = await query.AsNoTracking().ToListAsync(ct); lease.Limiter.Complete();
            var values = rows.Select(x =>
            {
                using var projection = JsonDocument.Parse(lease.Entries[RedisSessionStateStore.Key(x.SessionId)]);
                return new AuthSessionSnapshot(x.UserId, x.SessionId, projection.RootElement.GetProperty("active").GetBoolean() && x.AbsoluteExpiresAt > time.GetUtcNow(), x.AbsoluteExpiresAt, x.Version);
            }).ToArray();
            return new(values, rows.Count == 500 ? leaseId + ":" + rows[^1].SessionId.ToString("N") : null);
        }
        finally { lease.Mutex.Release(); }
    }

    private Lease Owned(string id, string owner)
    {
        if (!_leases.TryGetValue(id, out var lease) || lease.Ended) throw new SecurityUnavailableException();
        if (lease.Owner != owner) throw new AuthRecoveryOwnershipException();
        return lease;
    }
    private async Task ValidateAliveAsync(Lease lease, CancellationToken ct)
    {
        if (lease.Ended || time.GetElapsedTime(lease.Started) >= _duration) throw new SecurityUnavailableException();
        await lease.Guard.ValidateRecoveryAsync(ct);
    }
    private async Task WriteRedisLeaseAsync(Lease lease, CancellationToken ct)
    {
        await ValidateAliveAsync(lease, ct);
        var ttl = (long)Math.Floor(Math.Min(lease.Guard.Remaining.TotalMilliseconds, (_duration - time.GetElapsedTime(lease.Started)).TotalMilliseconds)) - 50;
        if (ttl <= 0 || ttl > 300000) throw new SecurityUnavailableException();
        var result = await redis.ExecuteRecoveryAsync(lease.Runtime, "auth-recovery-lease", [],
            [lease.Request.Generation, lease.Runtime.ServerRunId, lease.Id, lease.Watermark, lease.Request.DmsWatermark, ttl.ToString(System.Globalization.CultureInfo.InvariantCulture), lease.Approved ? "true" : "false"], ct);
        if (result != "leased") throw new SecurityUnavailableException();
    }
    private async Task AssertRedisLeaseAsync(Lease lease, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(await redis.ExecuteRecoveryAsync(lease.Runtime, "auth-recovery-read", ["auth:recovery:lease"], [], ct));
        var value = document.RootElement;
        if (value.ValueKind != JsonValueKind.Object || value.GetProperty("schemaVersion").GetInt32() != 1 || value.GetProperty("leaseId").GetString() != lease.Id
            || value.GetProperty("generation").GetString() != lease.Request.Generation || value.GetProperty("serverRunId").GetString() != lease.Runtime.ServerRunId
            || value.GetProperty("authWatermark").GetString() != lease.Watermark || value.GetProperty("dmsWatermark").GetString() != lease.Request.DmsWatermark) throw new SecurityUnavailableException();
    }
    private async Task<string> ValidateMetaAsync(Lease lease, string state, string? watermark, CancellationToken ct)
    {
        var raw = await redis.ExecuteRecoveryAsync(lease.Runtime, "auth-recovery-read", ["security:meta"], [], ct);
        using var document = JsonDocument.Parse(raw);
        var meta = document.RootElement;
        if (meta.GetProperty("schemaVersion").GetInt32() != 1 || meta.GetProperty("state").GetString() != state || meta.GetProperty("generation").GetString() != lease.Request.Generation
            || meta.GetProperty("serverRunId").GetString() != lease.Runtime.ServerRunId) throw new SecurityUnavailableException();
        if (state == "ready" && (meta.GetProperty("dmsWatermark").GetString() != lease.Request.DmsWatermark || meta.GetProperty("authWatermark").GetString() != watermark))
            throw new SecurityUnavailableException();
        return raw;
    }
    private async Task VerifyProjectionAsync(Lease lease, CancellationToken ct)
    {
        var keys = await new AuthRecoveryKeyReconciler(lease.Db, redis, lease.Limiter).KeysAsync(lease.Runtime, ct);
        if (!keys.ToHashSet(StringComparer.Ordinal).SetEquals(lease.Entries.Keys)) throw new SecurityUnavailableException();
        foreach (var batch in keys.Chunk(32))
        {
            await lease.Limiter.WaitAsync(ct);
            var raw = await redis.ExecuteRecoveryAsync(lease.Runtime, "auth-recovery-read-batch", batch, [], ct); lease.Limiter.Complete();
            var values = JsonSerializer.Deserialize<string?[]>(raw) ?? throw new SecurityUnavailableException();
            for (var i = 0; i < batch.Length; i++) if (values[i] != lease.Entries[batch[i]]) throw new SecurityUnavailableException();
        }
    }
    private async Task PublishAsync(Lease lease, AuthRecoveryEntry[] entries, CancellationToken ct)
    {
        await ValidateAliveAsync(lease, ct); await lease.Limiter.WaitAsync(ct);
        var key = "auth:recovery:staging:" + lease.Id;
        if (await redis.ExecuteRecoveryAsync(lease.Runtime, "auth-recovery-stage", [key], [JsonSerializer.Serialize(entries, Json)], ct) != "staged") throw new SecurityUnavailableException();
        if (await redis.ExecuteRecoveryAsync(lease.Runtime, "auth-recovery-publish", [key], [lease.Request.Generation, lease.Runtime.ServerRunId], ct) != "published") throw new SecurityUnavailableException();
        lease.Limiter.Complete();
    }
    internal async Task ExpireLeasesAsync(CancellationToken ct)
    {
        foreach (var lease in _leases.Values)
        {
            if (time.GetElapsedTime(lease.Started) < _duration) continue;
            await lease.Mutex.WaitAsync(ct);
            try { if (time.GetElapsedTime(lease.Started) >= _duration) await EndHeldAsync(lease, true, ct); }
            finally { lease.Mutex.Release(); }
        }
    }
    internal async Task ReconcileExpiredFenceAsync(CancellationToken ct)
    {
        if (!_leases.IsEmpty) return;
        using var scope = scopes.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await using var guard = await AuthMutationGuard.AcquireAsync(db, true, ct);
        var expired = await guard.ReadExpiredFenceAsync(ct); if (expired is not { } old) return;
        redis.InvalidateApproval(); var runtime = await redis.CaptureRecoveryRuntimeAsync(ct);
        var result = await redis.ExecuteRecoveryAsync(runtime, "auth-recovery-release", [], [old.Generation, old.RunId, old.Id, "abort"], ct);
        if (result is not ("released" or "stale")) throw new SecurityUnavailableException();
        guard.OwnExpiredFence(old.Id); // conditional committed release only after proof invalidation
    }
    internal async Task<bool> TryAdoptAsync(CancellationToken ct)
    {
        if (!_leases.IsEmpty) return false;
        try
        {
            try { await redis.AssertReadyAsync(ct); return true; } catch (SecurityUnavailableException) { }
            var runtime = await redis.CaptureRecoveryRuntimeAsync(ct);
            using var document = JsonDocument.Parse(await redis.ExecuteRecoveryAsync(runtime, "auth-recovery-read", ["security:meta"], [], ct)); var meta = document.RootElement;
            if (meta.GetProperty("state").GetString() != "ready" || meta.GetProperty("serverRunId").GetString() != runtime.ServerRunId) return false;
            var request = new AuthRecoveryRequest(meta.GetProperty("generation").GetString()!, runtime, meta.GetProperty("dmsWatermark").GetString()!);
            var ack = await VerifyExistingAsync(request, meta.GetProperty("authWatermark").GetString()!, "local-adoption", ct);
            try { await ApproveAsync(ack.LeaseId, "local-adoption", ct); }
            finally { await DisposeLeaseAsync(ack.LeaseId, "local-adoption", ct); }
            await redis.AssertReadyAsync(ct); return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { redis.InvalidateApproval(); return false; }
    }
    public async Task<int> PurgeOrphanedOutboxMessagesAsync(CancellationToken ct)
    {
        // Chỉ xóa các message đã published (PublishedAt != null) mà UserId không còn trong Identities.
        // Message chưa publish (PublishedAt == null) là lỗi toàn vẹn thực sự — không tự xóa.
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var orphaned = await db.Database.ExecuteSqlRawAsync(
            "DELETE m FROM OutboxMessages m LEFT JOIN Identities i ON m.UserId = i.UserId WHERE i.UserId IS NULL AND m.PublishedAt IS NOT NULL",
            ct);
        return orphaned;
    }

    public void Dispose() { redis.InvalidateApproval(); }
}
