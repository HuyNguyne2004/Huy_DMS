using CleanArchCqrs.Application.Common.Authorization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using FileShare = CleanArchCqrs.Domain.Entities.FileShare;

namespace CleanArchCqrs.Infrastructure.Security;

// Không materialize toàn DB: cursor GUID theo collation MySQL, mỗi query tối đa 500 entity.
internal sealed class SecurityRecoveryProjectionBuilder(AppDbContext db, SecurityRecoveryBatchLimiter limiter)
{
    public const int DatabaseBatchSize = 500;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string _projectionFingerprint = string.Empty;
    public Dictionary<string, AuthorizationScope> Scopes { get; } = new(StringComparer.Ordinal);
    public HashSet<string> RetainedPendingScopes { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, HashSet<string>> Manifests { get; } = new(StringComparer.Ordinal);
    public HashSet<string> OwnedKeys => (Manifests.GetValueOrDefault("global") ?? []).Concat(Scopes.Keys.Select(x => $"dms:scope:{x}"))
        .Concat(ManifestEntries().Select(x => x.Key)).ToHashSet(StringComparer.Ordinal);
    public IEnumerable<RecoveryEntry> ManifestEntries()
    {
        foreach (var manifest in Manifests)
            foreach (var entry in ProjectionManifest.Build($"dms:projection:manifest:{manifest.Key}", manifest.Value)) yield return new(entry.Key, entry.Value);
        if (!Manifests.ContainsKey("global"))
            foreach (var entry in ProjectionManifest.Build("dms:projection:manifest:global", [])) yield return new(entry.Key, entry.Value);
    }
    public string Watermark => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(string.Join('|', Scopes.OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => $"{x.Key}:{x.Value.Version}:{x.Value.ActiveOperationId:N}")) + ":" + _projectionFingerprint))).ToLowerInvariant();

    public async Task ReadScopesAsync(CancellationToken ct)
    {
        await foreach (var page in PagesAsync<AuthorizationScope>("AuthorizationScopes", q => q, ct))
            foreach (var scope in page) Scopes.Add(scope.ScopeKey, scope);
        Scopes.TryAdd("global", new AuthorizationScope { ScopeKey = "global" });
    }

    public async IAsyncEnumerable<RecoveryEntry> BuildAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var page in PagesAsync<Tenant>("Tenants", q => q, ct))
            foreach (var tenant in page) EnsureScope($"tenant:{tenant.Id:N}");
        await foreach (var page in PagesAsync<Department>("Departments", q => q, ct))
            foreach (var department in page)
            {
                EnsureScope($"tenant:{department.TenantId:N}"); EnsureScope($"department:{department.Id:N}");
                yield return Entry($"dms:department:{department.Id:N}", new { schemaVersion = 1, complete = true,
                    tenantId = department.TenantId.ToString("N"), departmentId = department.Id.ToString("N"),
                    version = Math.Max(Version("global"), Math.Max(Version($"tenant:{department.TenantId:N}"), Version($"department:{department.Id:N}"))) }, department.TenantId, department.Id);
            }

        // Delegate user/file/grant projection to AuthorizationProjectionBuilder for the correct DMS format
        // (the format must match what evaluate-access.lua expects: userId, isActive, etc.).
        await limiter.WaitAsync(ct);
        var scopeProjections = await new AuthorizationProjectionBuilder(db).BuildScopeProjectionsAsync("global", ct);
        limiter.Complete();

        // Build a fileId → (tenantId, deptId) map so grants can be assigned to the correct manifests.
        var fileOwner = new Dictionary<string, (Guid? Tenant, Guid? Dept)>(StringComparer.OrdinalIgnoreCase);
        foreach (var proj in scopeProjections)
        {
            Guid? projTenant = null; Guid? projDept = null;
            if (proj.Key.StartsWith("dms:user:", StringComparison.OrdinalIgnoreCase)
                || proj.Key.StartsWith("dms:file:", StringComparison.OrdinalIgnoreCase))
            {
                var parsed = JsonSerializer.Deserialize<ProjectionOwnerWire>(proj.Json, Json);
                if (parsed?.TenantId is { } t && t != Guid.Empty) projTenant = t;
                if (parsed?.DepartmentId is { } d && d != Guid.Empty) projDept = d;
                if (proj.Key.StartsWith("dms:file:", StringComparison.OrdinalIgnoreCase))
                    fileOwner[proj.Key[9..]] = (projTenant, projDept);
            }
            else if (proj.Key.StartsWith("dms:grant:", StringComparison.OrdinalIgnoreCase))
            {
                // dms:grant:{fileId}:{userId}
                var grantPrefix = "dms:grant:".Length;
                var sep = proj.Key.IndexOf(':', grantPrefix);
                if (sep > 0 && fileOwner.TryGetValue(proj.Key[grantPrefix..sep], out var owner))
                    (projTenant, projDept) = owner;
            }
            yield return Entry(proj.Key, JsonSerializer.Deserialize<JsonElement>(proj.Json, Json), projTenant, projDept);
        }

        // dms:index:* entries (supplementary — not covered by AuthorizationProjectionBuilder).
        var indexVersion = Scopes.Values.Sum(x => x.Version);
        await foreach (var page in PagesAsync<User>("Users", q => q.Include(x => x.UserRoles).ThenInclude(x => x.Role)
            .ThenInclude(x => x.RolePermissions).ThenInclude(x => x.Permission), ct))
            foreach (var user in page)
            {
                if (user.ProvisioningState != UserProvisioningState.Ready) continue;
                var roles = user.UserRoles.Select(x => EffectivePersonnelRole.Name(x.Role.Name)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                var permissions = user.UserRoles.SelectMany(x => x.Role.RolePermissions).Select(x => x.Permission.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                foreach (var action in new[] { "file.read", "file.update", "file.delete" })
                {
                    var ids = new List<string>();
                    if (user.IsActive && user.TenantId != null && (roles.Contains("User") || roles.Contains("DepartmentAdmin"))
                        && !roles.Contains("TenantAdmin") && !roles.Contains("SystemAdmin") && permissions.Contains(action))
                    {
                        var now = DateTime.UtcNow;
                        await foreach (var files in PagesAsync<FileEntry>("FileEntries", q => q.Where(file => file.TenantId == user.TenantId
                            && file.OwningDepartmentId != null && file.Lifecycle == FileLifecycle.Active
                            && (file.OwnerId == user.Id || db.FileShares.Any(share => share.FileEntryId == file.Id && share.SharedWithUserId == user.Id
                                && (share.ExpiresAt == null || share.ExpiresAt > now)
                                && (action == "file.read" ? share.CanRead : action == "file.update" ? share.CanWrite : share.CanDelete)))), ct))
                            ids.AddRange(files.Select(x => x.Id.ToString("N")));
                    }
                    foreach (var entry in AuthorizedFileIndexProjection.Build(user.Id, action, ids.Order(StringComparer.Ordinal).ToArray(), indexVersion))
                        yield return Entry(entry.Key, JsonSerializer.Deserialize<JsonElement>(entry.Value, Json), user.TenantId, user.DepartmentId);
                }
            }
    }

    // Minimal wire type to extract tenantId/departmentId from a projection JSON for manifest routing.
    private sealed record ProjectionOwnerWire(Guid? TenantId, Guid? DepartmentId);

    internal async IAsyncEnumerable<List<T>> PagesAsync<T>(string table, Func<IQueryable<T>, IQueryable<T>> filter,
        [EnumeratorCancellation] CancellationToken ct) where T : BaseEntity
    {
        if (table != typeof(T).Name switch { nameof(AuthorizationScope) => "AuthorizationScopes", nameof(OutboxMessage) => "OutboxMessages",
            nameof(AuthorizationOperation) => "AuthorizationOperations", nameof(Tenant) => "Tenants", nameof(Department) => "Departments",
            nameof(User) => "Users", nameof(FileEntry) => "FileEntries", nameof(FileShare) => "FileShares",
            _ => throw new InvalidOperationException("Unsupported recovery table.") })
            throw new InvalidOperationException("Unsupported recovery table.");
        var sql = $"SELECT * FROM `{table}` WHERE Id > {{0}}";
        var cursor = string.Empty;
        while (true)
        {
            await limiter.WaitAsync(ct);
            var page = await filter(db.Set<T>().FromSqlRaw(sql, cursor).AsNoTracking())
                .OrderBy(x => x.Id).Take(DatabaseBatchSize).ToListAsync(ct);
            limiter.Complete();
            if (page.Count == 0) yield break;
            cursor = page[^1].Id.ToString(); yield return page;
            if (page.Count < DatabaseBatchSize) yield break;
        }
    }
    internal Task WaitBatchAsync(CancellationToken ct) => limiter.WaitAsync(ct);
    internal void CompleteBatch() => limiter.Complete();
    private long Version(string key) => Scopes.TryGetValue(key, out var scope) ? scope.Version : 0;
    private void EnsureScope(string key) => Scopes.TryAdd(key, new AuthorizationScope { ScopeKey = key });
    private RecoveryEntry Entry(string key, object value, Guid? tenant, Guid? department)
    {
        foreach (var owner in new[] { "global", tenant is null ? null : $"tenant:{tenant:N}", department is null ? null : $"department:{department:N}" }.Where(x => x != null))
        {
            EnsureScope(owner!);
            if (!Manifests.TryGetValue(owner!, out var keys)) Manifests[owner!] = keys = new(StringComparer.Ordinal);
            keys.Add(key);
        }
        var serialized = JsonSerializer.Serialize(value, Json);
        _projectionFingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(_projectionFingerprint + "\n" + key + "\n" + serialized)));
        return new(key, serialized);
    }
}

internal sealed record RecoveryEntry(string Key, string? Value);
