using System.Diagnostics;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Infrastructure.Security;

internal sealed class SecurityRecoveryJoinVerifier(AppDbContext db, RedisSecurityClient redis, IAuthSecurityRecoveryParticipant auth)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task<string?> TryJoinAsync(CancellationToken ct)
    {
        var joined = await new AuthorizationExecutionStrategy(db).ExecuteAsync(async () =>
        {
            await using var publication = await AuthorizationPublicationLock.AcquireAsync(db, "global", ct);
            IAuthSecurityRecoveryLease? lease = null;
            try
            {
                var runtime = await redis.CaptureRecoveryRuntimeAsync(ct);
                using var document = JsonDocument.Parse(await redis.ExecuteRecoveryAsync(runtime, "read-recovery-meta.lua", ["security:meta"], [], ct));
                var meta = document.RootElement;
                if (!meta.TryGetProperty("schemaVersion", out var schema) || schema.GetInt32() != 1
                    || !meta.TryGetProperty("state", out var state) || state.GetString() != "ready"
                    || meta.GetProperty("serverRunId").GetString() != runtime.ServerRunId) return null;
                var generation = meta.GetProperty("generation").GetString()!;
                if (string.IsNullOrWhiteSpace(generation) || await db.OutboxMessages.AnyAsync(x => x.PublishedAt == null, ct)
                    || await db.AuthorizationScopes.AnyAsync(x => x.IsUpdating, ct)) return null;
                var limiter = new SecurityRecoveryBatchLimiter(); var builder = new SecurityRecoveryProjectionBuilder(db, limiter);
                await builder.ReadScopesAsync(ct);
                var entries = new List<RecoveryEntry>(32);
                async Task<bool> VerifyAsync()
                {
                    await limiter.WaitAsync(ct);
                    var result = await redis.ExecuteRecoveryAsync(runtime, "verify-recovery.lua", ["security:meta"],
                        [generation, runtime.ServerRunId, Serialize(entries)], ct);
                    limiter.Complete();
                    entries.Clear(); return result == "verified";
                }
                await foreach (var entry in builder.BuildAsync(ct))
                { entries.Add(entry); if (entries.Count == 32 && !await VerifyAsync()) return null; }
                if (entries.Count > 0 && !await VerifyAsync()) return null;
                if (meta.GetProperty("dmsWatermark").GetString() != builder.Watermark) return null;
                var keys = await ProjectionManifest.TryReadAsync((ISecurityRedisMaintenance)redis, "dms:projection:manifest:global", ct);
                if (keys is null || !(builder.Manifests.GetValueOrDefault("global") ?? []).SetEquals(keys)) return null;
                foreach (var scope in builder.Scopes.Values)
                {
                    entries.Add(new($"dms:scope:{scope.ScopeKey}", Serialize(new { schemaVersion = 1, complete = true, updating = false,
                        version = scope.Version, operationId = scope.ActiveOperationId?.ToString("N") })));
                    if (entries.Count == 32 && !await VerifyAsync()) return null;
                }
                if (entries.Count > 0 && !await VerifyAsync()) return null;
                foreach (var manifest in builder.ManifestEntries())
                {
                    entries.Add(manifest);
                    if (entries.Count == 32 && !await VerifyAsync()) return null;
                }
                if (entries.Count > 0 && !await VerifyAsync()) return null;
                if (await new SecurityRecoveryKeyReconciler(db, redis, limiter).HasUnexpectedOwnedKeysAsync(builder.OwnedKeys, runtime, ct)) return null;
                var request = new SecurityRecoveryRequest(generation, runtime, builder.Watermark);
                lease = await auth.VerifyExistingAsync(request, meta.GetProperty("authWatermark").GetString()!, ct);
                await lease.ApproveAsync(ct);
                await redis.ApproveExistingRecoveredAsync(request, lease.Acknowledgement, ct);
                return generation;
            }
            catch (Exception error) when (error is SecurityUnavailableException or JsonException or KeyNotFoundException)
            {
                if (lease is not null) await lease.AbortAsync(CancellationToken.None);
                return null;
            }
            finally { if (lease is not null) await lease.DisposeAsync(); }
        });
        return joined;
    }

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
}
