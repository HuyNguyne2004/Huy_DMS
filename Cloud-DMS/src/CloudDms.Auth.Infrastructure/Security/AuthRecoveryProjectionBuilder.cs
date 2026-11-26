using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Infrastructure.Security;

internal sealed record AuthRecoveryEntry(string Key, string? Value);
internal sealed class AuthRecoveryProjectionBuilder(AuthDbContext db, AuthRecoveryBatchLimiter limiter, DateTimeOffset now)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public Dictionary<string, string> Entries { get; } = new(StringComparer.Ordinal);
    public Dictionary<Guid, AuthOutboxMessage> Ledger { get; } = [];
    public Dictionary<Guid, AuthSession> Sessions { get; } = [];
    public Dictionary<Guid, AuthIdentity> Identities { get; } = [];
    public string Watermark { get; private set; } = string.Empty;

    internal async IAsyncEnumerable<List<T>> PagesAsync<T>(string table, string key, [EnumeratorCancellation] CancellationToken ct) where T : class
    {
        if ((table, key) is not (("Identities", "UserId") or ("Sessions", "SessionId") or ("OutboxMessages", "OperationId")))
            throw new ArgumentException("Unknown recovery table.");
        Guid? cursor = null;
        while (true)
        {
            await limiter.WaitAsync(ct);
            // Only the three internal identifier pairs above; cursor remains a SQL parameter.
            var sql = cursor is null ? $"SELECT * FROM `{table}` ORDER BY `{key}` LIMIT 500"
                : $"SELECT * FROM `{table}` WHERE `{key}` > {{0}} ORDER BY `{key}` LIMIT 500";
            var query = cursor is null ? db.Set<T>().FromSqlRaw(sql) : db.Set<T>().FromSqlRaw(sql, cursor.Value);
            var page = await query.AsNoTracking().ToListAsync(ct); limiter.Complete();
            if (page.Count == 0) yield break;
            cursor = (Guid)typeof(T).GetProperty(key)!.GetValue(page[^1])!;
            yield return page;
            if (page.Count < 500) yield break;
        }
    }

    public async Task BuildAsync(CancellationToken ct)
    {
        Entries.Clear(); Ledger.Clear(); Sessions.Clear(); Identities.Clear();
        await foreach (var page in PagesAsync<AuthOutboxMessage>("OutboxMessages", "OperationId", ct))
            foreach (var message in page)
            {
                if (message.Version < 1 || message.ProjectionAppliedAt is null && message.PublishedAt is not null
                    && message.Kind == "SessionStateChanged") throw new SecurityUnavailableException();
                Ledger.Add(message.OperationId, message);
            }
        var identities = Identities;
        await foreach (var page in PagesAsync<AuthIdentity>("Identities", "UserId", ct))
            foreach (var identity in page)
            {
                if (identity.Version < 1 || identity.SessionGeneration < 0) throw new SecurityUnavailableException();
                if (identity.PendingOperationId is { } pending && (!Ledger.TryGetValue(pending, out var proof) || proof.Kind != "IdentityProvisioned"
                    || proof.UserId != identity.UserId || proof.Version != identity.Version || proof.PublishedAt is not null)) throw new SecurityUnavailableException();
                identities.Add(identity.UserId, identity);
                Entries.Add("auth:identity:" + identity.UserId.ToString("N"), Identity(identity));
            }
        var operations = new Dictionary<Guid, SessionState>();
        var versioned = new HashSet<Guid>(); var mirrored = new HashSet<Guid>();
        foreach (var message in Ledger.Values)
        {
            if (message.Kind == "IdentityProvisioned")
            {
                using var wire = JsonDocument.Parse(message.Payload); var value = wire.RootElement;
                var wireUserId = value.GetProperty("userId").GetString();
                if (wireUserId != message.UserId.ToString() && wireUserId != message.UserId.ToString("N")) throw new SecurityUnavailableException();
                if (value.GetProperty("identityVersion").GetInt64() != message.Version) throw new SecurityUnavailableException();
                // Bản ghi mồ côi: Identity đã bị xóa sau khi message đã được publish xong.
                // Nếu PublishedAt != null thì operation đã hoàn thành, Identity không còn tồn tại là hợp lệ → bỏ qua.
                // Nếu PublishedAt == null thì đây là lỗi toàn vẹn thực sự → throw.
                if (!identities.TryGetValue(message.UserId, out var identity))
                {
                    if (message.PublishedAt is null) throw new SecurityUnavailableException();
                    continue; // orphaned published message — skip safely
                }
                if (identity.Version < message.Version) throw new SecurityUnavailableException();
                var counter = value.TryGetProperty("sessionGeneration", out var generation) ? generation.GetInt64() : 0;
                if (counter < 0 || counter > identity.SessionGeneration) throw new SecurityUnavailableException();
                if (identity.Version == message.Version)
                {
                    versioned.Add(identity.UserId);
                    if (value.GetProperty("active").GetBoolean() == identity.IsActive && value.GetProperty("ready").GetBoolean() == identity.Ready
                        && counter == identity.SessionGeneration) mirrored.Add(identity.UserId);
                }
            }
            else if (message.Kind == "SessionStateChanged")
            {
                if (Hash(message.Payload) != message.PayloadHash) throw new SecurityUnavailableException();
                var state = JsonSerializer.Deserialize<SessionState>(message.Payload) ?? throw new SecurityUnavailableException();
                if (state.UserId != message.UserId || state.Version != message.Version || state.OperationId != message.OperationId || state.SessionId == Guid.Empty)
                    throw new SecurityUnavailableException();
                operations.Add(state.OperationId, state);
            }
            else throw new SecurityUnavailableException();
        }
        // Nhận lời mời/đặt lại mật khẩu ghi message mới ở cùng Version do DMS cấp, nên message cũ cùng Version
        // là ảnh chụp lịch sử và được phép lệch; chỉ cần một message ở Version hiện hành phản chiếu đúng identity.
        if (versioned.Count != mirrored.Count) throw new SecurityUnavailableException();
        await foreach (var page in PagesAsync<AuthSession>("Sessions", "SessionId", ct))
            foreach (var session in page)
            {
                if (!identities.TryGetValue(session.UserId, out var identity) || session.Version < 1 || session.SessionGeneration < 0 || session.SessionGeneration > identity.SessionGeneration) throw new SecurityUnavailableException();
                var current = operations.Values.Where(x => x.SessionId == session.SessionId && x.Version == session.Version).ToArray();
                if (current.Length > 1) throw new SecurityUnavailableException();
                var state = current.SingleOrDefault();
                if (state is not null && (state.UserId != session.UserId || state.IsActive != session.IsActive || AuthSessionService.NormalizeTimestamp(state.ExpiresAt) != session.AbsoluteExpiresAt || state.SessionGeneration != session.SessionGeneration))
                    throw new SecurityUnavailableException();
                if (session.PendingOperationId is { } pending && (state is null || pending != state.OperationId || Ledger[pending].PublishedAt is not null))
                    throw new SecurityUnavailableException();
                Sessions.Add(session.SessionId, session);
                var snapshot = new SessionState(session.UserId, session.SessionId, session.IsActive && identity.IsActive && session.SessionGeneration == identity.SessionGeneration && session.AbsoluteExpiresAt > now,
                    session.AbsoluteExpiresAt, session.Version) { OperationId = state?.OperationId ?? Guid.Empty, SessionGeneration = session.SessionGeneration };
                Entries.Add(RedisSessionStateStore.Key(session.SessionId), RedisSessionStateStore.Serialize(snapshot));
            }
        foreach (var state in operations.Values)
            if (!Sessions.TryGetValue(state.SessionId, out var session) || session.Version < state.Version
                || Ledger[state.OperationId].PublishedAt is null && session.PendingOperationId != state.OperationId) throw new SecurityUnavailableException();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var pair in Entries.OrderBy(x => x.Key, StringComparer.Ordinal))
            hash.AppendData(Encoding.UTF8.GetBytes(pair.Key + "\n" + pair.Value + "\n"));
        Watermark = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
    internal static string Identity(AuthIdentity identity) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1, userId = identity.UserId.ToString("N"), active = identity.IsActive, ready = identity.Ready,
        identityVersion = identity.Version, sessionGeneration = identity.SessionGeneration, complete = true
    }, Json);
    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
