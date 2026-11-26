using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
namespace CleanArchCqrs.Infrastructure.Security;

public static class ProjectionManifest
{
    public const int ShardSize = 256;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static Dictionary<string, string> Build(string key, IEnumerable<string> source)
    {
        var keys = source.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (keys.Any(x => x.Length > 512 || !x.StartsWith("dms:", StringComparison.Ordinal))) throw new SecurityUnavailableException();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', keys)))).ToLowerInvariant();
        var shards = keys.Chunk(ShardSize).ToArray(); var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < shards.Length; i++) result.Add($"{key}:shard:{hash}:{i}", JsonSerializer.Serialize(shards[i], Json));
        result.Add(key, JsonSerializer.Serialize(new { schemaVersion = 1, count = keys.Length, shardCount = shards.Length, hash }, Json));
        return result;
    }
    // Manifest cũ chỉ dùng để so sánh và dọn key thừa, và sắp bị ghi đè ngay sau đó. Nếu nội dung hỏng
    // (vd: header còn nhưng shard đã mất) mà coi là lỗi chí tử thì recovery chết trước khi kịp ghi lại
    // manifest mới → khóa chết vĩnh viễn. RemoveUnexpectedKeysAsync vẫn quét toàn bộ nên không mất dọn dẹp.
    public static async Task<string[]?> TryReadAsync(ISecurityRedisMaintenance redis, string key, CancellationToken ct)
    {
        try { return await ReadAsync(redis, key, ct); }
        catch (SecurityUnavailableException) { return null; }
    }

    public static async Task<string[]> ReadAsync(ISecurityRedisMaintenance redis, string key, CancellationToken ct)
    {
        var result = new List<string>(); var offset = 0; string? hash = null;
        while (true)
        {
            var raw = await redis.ExecuteAsync("read-projection-manifest.lua", [key], [offset.ToString(System.Globalization.CultureInfo.InvariantCulture), hash ?? ""], ct);
            try
            {
                using var doc = JsonDocument.Parse(raw); var root = doc.RootElement;
                if (root.GetProperty("invalid").GetBoolean()) throw new SecurityUnavailableException();
                var current = root.GetProperty("hash").GetString();
                if (hash is not null && hash != current) throw new SecurityUnavailableException(); hash = current;
                var ids = root.GetProperty("keys");
                if (ids.ValueKind == JsonValueKind.Array) result.AddRange(ids.EnumerateArray().Select(x => x.GetString() ?? throw new SecurityUnavailableException()));
                var next = root.GetProperty("nextOffset").GetInt32();
                if (next < offset || next - offset > ShardSize) throw new SecurityUnavailableException();
                if (next >= root.GetProperty("count").GetInt32()) return result.ToArray();
                if (next == offset) throw new SecurityUnavailableException(); offset = next;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or OverflowException) { throw new SecurityUnavailableException(); }
        }
    }
    internal static async Task WriteAsync(ISecurityRedisMaintenance redis, string key, IEnumerable<string> keys, CancellationToken ct)
    {
        foreach (var entry in Build(key, keys))
            if (await redis.ExecuteAsync("stage-manifest.lua", [entry.Key], [entry.Value, "persistent"], ct) != "staged") throw new SecurityUnavailableException();
    }
}
