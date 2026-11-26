using System.Runtime.CompilerServices;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Infrastructure.Security;

internal sealed class SecurityRecoveryKeyReconciler(AppDbContext db, RedisSecurityClient redis, SecurityRecoveryBatchLimiter limiter)
{
    private static readonly string[] OwnedPrefixes = ["dms:user:", "dms:file:", "dms:grant:", "dms:department:", "dms:index:",
        "dms:scope:", "dms:projection:manifest:"];
    internal static bool IsOwnedKey(string? key) => key is not null && OwnedPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal));

    public async Task ValidateUpdatingMarkersAsync(SecurityRecoveryProjectionBuilder builder, SecurityRecoveryRuntime runtime, CancellationToken ct)
    {
        try
        {
            await foreach (var page in ScanAsync(runtime, ct))
                foreach (var keys in page.Where(x => x.StartsWith("dms:scope:", StringComparison.Ordinal)).Chunk(32))
                {
                    await limiter.WaitAsync(ct);
                    var values = JsonSerializer.Deserialize<string?[]>(await redis.ExecuteRecoveryAsync(runtime,
                        "read-recovery-markers.lua", keys, [], ct)) ?? throw new SecurityUnavailableException();
                    limiter.Complete();
                    if (values.Length != keys.Length) throw new SecurityUnavailableException();
                    var pending = new List<(string Scope, Guid Operation, long Version)>();
                    for (var index = 0; index < keys.Length; index++)
                    {
                        if (values[index] is not { } raw) continue;
                        using var document = JsonDocument.Parse(raw); var marker = document.RootElement;
                        if (marker.ValueKind != JsonValueKind.Object || marker.GetProperty("schemaVersion").GetInt32() != 1
                            || !marker.GetProperty("complete").GetBoolean() || marker.GetProperty("version").GetInt64() < 0)
                            throw new SecurityUnavailableException();
                        if (!marker.GetProperty("updating").GetBoolean()) continue;
                        if (!Guid.TryParseExact(marker.GetProperty("operationId").GetString(), "N", out var operation)) throw new SecurityUnavailableException();
                        pending.Add((keys[index][10..], operation, marker.GetProperty("version").GetInt64()));
                    }
                    if (pending.Count == 0) continue;
                    var ids = pending.Select(x => x.Operation).ToArray();
                    await limiter.WaitAsync(ct);
                    var operations = await db.AuthorizationOperations.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
                    limiter.Complete(); await limiter.WaitAsync(ct);
                    var messages = await db.OutboxMessages.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
                    limiter.Complete();
                    foreach (var marker in pending)
                        if (!builder.Scopes.TryGetValue(marker.Scope, out var scope) || scope.Version < marker.Version
                            || !operations.TryGetValue(marker.Operation, out var operation) || operation.ScopeKey != marker.Scope || operation.Version != marker.Version
                            || !messages.TryGetValue(marker.Operation, out var message) || message.AggregateKey != marker.Scope || message.Version != marker.Version)
                            throw new SecurityUnavailableException();
                }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { throw new SecurityUnavailableException(); }
    }

    public async Task<bool> HasUnexpectedOwnedKeysAsync(HashSet<string> expected, SecurityRecoveryRuntime runtime, CancellationToken ct)
    {
        await foreach (var page in ScanAsync(runtime, ct))
            if (page.Any(x => !expected.Contains(x))) return true;
        return false;
    }

    public async Task RemoveUnexpectedKeysAsync(HashSet<string> expected, SecurityRecoveryRuntime runtime,
        Func<List<RecoveryEntry>, Task> publish, CancellationToken ct)
    {
        await foreach (var page in ScanAsync(runtime, ct))
            foreach (var keys in page.Where(x => !expected.Contains(x)).Distinct(StringComparer.Ordinal).Chunk(32))
                await publish(keys.Select(x => new RecoveryEntry(x, null)).ToList());
    }

    private async IAsyncEnumerable<string[]> ScanAsync(SecurityRecoveryRuntime runtime, [EnumeratorCancellation] CancellationToken ct)
    {
        var cursor = "0";
        do
        {
            await limiter.WaitAsync(ct);
            var page = await redis.ScanOwnedKeysAsync(runtime, cursor, ct); limiter.Complete();
            cursor = page.Cursor;
            yield return page.Keys.Where(IsOwnedKey).ToArray();
        } while (cursor != "0");
    }
}
