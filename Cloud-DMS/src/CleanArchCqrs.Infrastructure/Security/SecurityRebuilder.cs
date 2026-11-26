using System.Diagnostics;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Infrastructure.Security;

public sealed class SecurityRebuilder(AppDbContext db, RedisSecurityClient redis, IAuthSecurityRecoveryParticipant auth) : ISecurityRebuilder, ISecurityRecoveryCoordinator
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] MaintenanceScriptNames = [
        "stage-change.lua", "recover-security.lua", "read-recovery-meta.lua",
        "read-recovery-markers.lua", "verify-recovery.lua", "read-projection-manifest.lua",
        "stage-manifest.lua", "ensure-scope.lua"
    ];
    public static IDictionary<string, string> MaintenanceScripts =>
        MaintenanceScriptNames.ToDictionary(name => name, LoadScript, StringComparer.Ordinal);

    internal static string LoadScript(string name)
    {
        using var stream = typeof(SecurityRebuilder).Assembly.GetManifestResourceStream(
            "CleanArchCqrs.Infrastructure.Security.Scripts." + name) ?? throw new InvalidOperationException($"Security script missing: {name}");
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }

    public string? Generation { get; private set; }
    public long PendingCount { get; private set; }
    public TimeSpan RecoveryDuration { get; private set; }

    public async Task<string> RecoverOrJoinAsync(CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var joined = await new SecurityRecoveryJoinVerifier(db, redis, auth).TryJoinAsync(ct);
            Generation = joined;
            return joined ?? await RebuildAsync(ct);
        }
        catch
        {
            try { await redis.CloseForRecoveryAsync(Guid.NewGuid().ToString("N"), CancellationToken.None); } catch { }
            throw;
        }
        finally { RecoveryDuration = watch.Elapsed; }
    }

    public async Task<string> RebuildAsync(CancellationToken ct)
    {
        var watch = Stopwatch.StartNew(); var generation = Guid.NewGuid().ToString("N");
        Generation = generation;
        IAuthSecurityRecoveryLease? lease = null;
        try
        {
            var runtime = await redis.CloseForRecoveryAsync(generation, ct);
            await new AuthorizationExecutionStrategy(db).ExecuteAsync(async () =>
            {
                await using var publication = await AuthorizationPublicationLock.AcquireAsync(db, "global", ct);
                db.ChangeTracker.Clear();
                var limiter = new SecurityRecoveryBatchLimiter();
                var builder = new SecurityRecoveryProjectionBuilder(db, limiter);
                await builder.ReadScopesAsync(ct);
                await ValidatePendingScopesAsync(builder, ct);
                await foreach (var page in builder.PagesAsync<OutboxMessage>("OutboxMessages", q => q.Where(x => x.PublishedAt == null), ct))
                {
                    var ids = page.Select(x => x.Id).ToArray();
                    await builder.WaitBatchAsync(ct);
                    var pending = await db.AuthorizationOperations.AsNoTracking().Where(x => ids.Contains(x.Id)
                        && x.Status == AuthorizationOperationStatus.Pending).Select(x => x.ScopeKey).ToListAsync(ct);
                    builder.CompleteBatch();
                    foreach (var key in pending) builder.RetainedPendingScopes.Add(key);
                }
                // Recovery cannot invent a physical storage ACK or release quota.
                await foreach (var page in builder.PagesAsync<AuthorizationOperation>("AuthorizationOperations", q => q.Where(x => x.Status == AuthorizationOperationStatus.Pending
                    && db.AuditLogs.Any(a => a.Id == x.Id && a.Action == "PurgePending" && a.EntityName == "FileEntry")), ct))
                    foreach (var operation in page) builder.RetainedPendingScopes.Add(operation.ScopeKey);
                var keys = new SecurityRecoveryKeyReconciler(db, redis, limiter);
                await keys.ValidateUpdatingMarkersAsync(builder, runtime, ct);
                PendingCount = await db.OutboxMessages.CountAsync(x => x.PublishedAt == null, ct);
                var old = (await ProjectionManifest.TryReadAsync((ISecurityRedisMaintenance)redis, "dms:projection:manifest:global", ct) ?? []).Where(SecurityRecoveryKeyReconciler.IsOwnedKey).ToArray();
                var entries = new List<RecoveryEntry>(32);
                async Task FlushAsync()
                {
                    if (entries.Count == 0) return;
                    await PublishAsync(entries, runtime, generation, limiter, ct); entries.Clear();
                }
                await foreach (var entry in builder.BuildAsync(ct))
                {
                    entries.Add(entry); if (entries.Count == 32) await FlushAsync();
                }
                await FlushAsync();
                var current = builder.Manifests.GetValueOrDefault("global") ?? new HashSet<string>(StringComparer.Ordinal);
                foreach (var key in old.Except(current, StringComparer.Ordinal))
                { entries.Add(new(key, null)); if (entries.Count == 32) await FlushAsync(); }
                await FlushAsync();
                foreach (var scope in builder.Scopes.Values)
                {
                    entries.Add(new($"dms:scope:{scope.ScopeKey}", Serialize(new { schemaVersion = 1, complete = true, updating = builder.RetainedPendingScopes.Contains(scope.ScopeKey),
                        version = scope.Version, operationId = scope.ActiveOperationId?.ToString("N") })));
                    if (entries.Count == 32) { await PublishAsync(entries, runtime, generation, limiter, ct); entries.Clear(); }
                }
                foreach (var manifest in builder.ManifestEntries())
                {
                    entries.Add(manifest);
                    if (entries.Count == 32) { await PublishAsync(entries, runtime, generation, limiter, ct); entries.Clear(); }
                }
                if (entries.Count > 0) await PublishAsync(entries, runtime, generation, limiter, ct);
                await keys.RemoveUnexpectedKeysAsync(builder.OwnedKeys, runtime,
                    chunk => PublishAsync(chunk, runtime, generation, limiter, ct), ct);
                await ReconcileAsync(builder, ct);
                var request = new SecurityRecoveryRequest(generation, runtime, builder.Watermark);
                lease = await auth.PrepareAsync(request, ct);
                var acknowledgement = lease.Acknowledgement;
                if (acknowledgement.Generation != generation || acknowledgement.ServerRunId != runtime.ServerRunId
                    || string.IsNullOrWhiteSpace(acknowledgement.DurableWatermark)) throw new SecurityUnavailableException();
                await lease.ApproveAsync(ct);
                await redis.OpenRecoveredAsync(request, acknowledgement, ct);
                Generation = generation; PendingCount = await db.OutboxMessages.CountAsync(x => x.PublishedAt == null, ct);
            });
            Application.Common.Diagnostics.SecurityTelemetry.RecoveryGeneration.Add(1);
            return generation;
        }
        catch
        {
            if (lease is not null) { try { await lease.AbortAsync(CancellationToken.None); } catch { } }
            try { await redis.CloseForRecoveryAsync(Guid.NewGuid().ToString("N"), CancellationToken.None); } catch { }
            throw;
        }
        finally
        {
            if (lease is not null) await lease.DisposeAsync();
            RecoveryDuration = watch.Elapsed;
        }
    }

    private async Task ReconcileAsync(SecurityRecoveryProjectionBuilder builder, CancellationToken ct)
    {
        // identity:* rows belong to the identity provisioning pipeline, not the authorization pipeline.
        // They have no matching AuthorizationOperation and must be excluded to prevent SecurityUnavailableException.
        await foreach (var page in builder.PagesAsync<OutboxMessage>("OutboxMessages", q => q.Where(x => x.PublishedAt == null && !x.AggregateKey.StartsWith("identity:")), ct))
        {
            var ids = page.Select(x => x.Id).ToArray();
            await builder.WaitBatchAsync(ct);
            var operations = await db.AuthorizationOperations.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            builder.CompleteBatch();
            foreach (var message in page)
            {
                if (!operations.TryGetValue(message.Id, out var operation) || operation.ScopeKey != message.AggregateKey
                    || operation.Version != message.Version || !builder.Scopes.TryGetValue(operation.ScopeKey, out var scope)
                    || scope.Version < operation.Version) throw new SecurityUnavailableException();
                if (builder.RetainedPendingScopes.Contains(operation.ScopeKey)) continue;
                db.Attach(operation); db.Attach(message);
                operation.Status = operation.Status == AuthorizationOperationStatus.Pending ? AuthorizationOperationStatus.Failed : operation.Status;
                message.PublishedAt = DateTimeOffset.UtcNow;
            }
            await db.SaveChangesAsync(ct); db.ChangeTracker.Clear();
        }
        await foreach (var page in builder.PagesAsync<AuthorizationScope>("AuthorizationScopes", q => q.Where(x => x.IsUpdating), ct))
        {
            foreach (var scope in page)
            {
                if (builder.RetainedPendingScopes.Contains(scope.ScopeKey)) continue;
                db.Attach(scope); scope.IsUpdating = false;
            }
            await db.SaveChangesAsync(ct); db.ChangeTracker.Clear();
        }
        var retained = builder.RetainedPendingScopes.ToArray();
        // Exclude identity:* rows from the final sanity check — they are managed by the provisioning pipeline.
        if (await db.OutboxMessages.AnyAsync(x => x.PublishedAt == null && !retained.Contains(x.AggregateKey) && !x.AggregateKey.StartsWith("identity:"), ct)) throw new SecurityUnavailableException();
    }
    private async Task ValidatePendingScopesAsync(SecurityRecoveryProjectionBuilder builder, CancellationToken ct)
    {
        foreach (var page in builder.Scopes.Values.Where(x => x.IsUpdating).Chunk(500))
        {
            if (page.Any(x => x.ActiveOperationId is null)) throw new SecurityUnavailableException();
            var ids = page.Select(x => x.ActiveOperationId!.Value).ToArray();
            await builder.WaitBatchAsync(ct);
            var operations = await db.AuthorizationOperations.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            builder.CompleteBatch();
            await builder.WaitBatchAsync(ct);
            var messages = await db.OutboxMessages.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            builder.CompleteBatch();
            foreach (var scope in page)
                if (!operations.TryGetValue(scope.ActiveOperationId!.Value, out var operation) || operation.ScopeKey != scope.ScopeKey
                    || operation.Version != scope.Version || !messages.TryGetValue(operation.Id, out var message)
                    || message.Version != operation.Version || message.AggregateKey != operation.ScopeKey) throw new SecurityUnavailableException();
        }
    }
    private async Task PublishAsync(List<RecoveryEntry> entries, SecurityRecoveryRuntime runtime, string generation,
        SecurityRecoveryBatchLimiter limiter, CancellationToken ct)
    {
        await limiter.WaitAsync(ct);
        var stage = $"dms:staging:recovery:{generation}:batch";
        if (await redis.ExecuteRecoveryAsync(runtime, "stage-change.lua", [stage], [Serialize(entries)], ct) != "staged") throw new SecurityUnavailableException();
        var result = await redis.ExecuteRecoveryAsync(runtime, "recover-security.lua", ["security:meta", stage],
            [generation, runtime.ServerRunId, "chunk"], ct);
        limiter.Complete();
        if (result != "chunk") throw new SecurityUnavailableException();
    }
    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
}

public sealed class MissingAuthSecurityRecoveryParticipant : IAuthSecurityRecoveryParticipant
{
    public Task<IAuthSecurityRecoveryLease> PrepareAsync(SecurityRecoveryRequest request, CancellationToken ct)
        => throw new SecurityUnavailableException();
    public Task<IAuthSecurityRecoveryLease> VerifyExistingAsync(SecurityRecoveryRequest request, string authWatermark, CancellationToken ct)
        => throw new SecurityUnavailableException();
}
