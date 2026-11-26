using System.Text.Json;
namespace CleanArchCqrs.Infrastructure.Security;

public static class AuthorizedFileIndexProjection
{
    public const int ShardSize = 256;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static Dictionary<string, string> Build(Guid user, string action, IReadOnlyList<string> ids, long version)
    {
        var key = $"dms:index:{user:N}:{action}";
        var shards = ids.Chunk(ShardSize).ToArray();
        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        { [key] = JsonSerializer.Serialize(new { schemaVersion = 1, complete = true, count = ids.Count, shardCount = shards.Length, indexVersion = version }, Json) };
        for (var i = 0; i < shards.Length; i++)
            result.Add($"{key}:{i}", JsonSerializer.Serialize(new { schemaVersion = 1, indexVersion = version, ids = shards[i] }, Json));
        return result;
    }
}
