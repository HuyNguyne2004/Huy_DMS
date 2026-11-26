using StackExchange.Redis;

namespace CloudDms.Auth.Infrastructure.Security;

public sealed class RedisOptions
{
    public const string SectionName = "SecurityRedis";
    public string ConnectionString { get; set; } = string.Empty;
    public ConfigurationOptions? Configuration { get; set; }
    public IDictionary<string, string> Scripts { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public IDictionary<string, string> MaintenanceScripts { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
}
