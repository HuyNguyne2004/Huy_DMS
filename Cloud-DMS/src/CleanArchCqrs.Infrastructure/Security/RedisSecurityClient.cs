using System.Text.Json;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace CleanArchCqrs.Infrastructure.Security;

public sealed class RedisSecurityClient : ISecurityRedis, ISecurityRedisMaintenance, IDisposable
{
    private static readonly IReadOnlyDictionary<string, string> ScriptResourceNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["set-readiness"] = "CleanArchCqrs.Infrastructure.Security.Scripts.set-readiness.lua",
            ["get-readiness"] = "CleanArchCqrs.Infrastructure.Security.Scripts.get-readiness.lua",
            ["evaluate-access"] = "CleanArchCqrs.Infrastructure.Security.Scripts.evaluate-access.lua",
            ["begin-change"] = "CleanArchCqrs.Infrastructure.Security.Scripts.begin-change.lua",
            ["cancel-change"] = "CleanArchCqrs.Infrastructure.Security.Scripts.cancel-change.lua",
            ["publish-change"] = "CleanArchCqrs.Infrastructure.Security.Scripts.publish-change.lua",
            ["list-scope-projections"] = "CleanArchCqrs.Infrastructure.Security.Scripts.list-scope-projections.lua",
            ["set-scope-projection"] = "CleanArchCqrs.Infrastructure.Security.Scripts.set-scope-projection.lua",
            ["remove-scope-projection"] = "CleanArchCqrs.Infrastructure.Security.Scripts.remove-scope-projection.lua"
        };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConnectionMultiplexer _multiplexer;
    private readonly IDatabase _database;
    private readonly RedisOptions _options;
    private readonly IReadOnlyDictionary<string, string> _scripts;
    private readonly IReadOnlyDictionary<string, string> _maintenanceScripts;
    private readonly ILogger<RedisSecurityClient> _logger;
    private readonly object _circuitLock = new();
    private int _consecutiveFailures;
    private DateTimeOffset _circuitOpenUntil = DateTimeOffset.MinValue;
    private long _epoch;

    public RedisSecurityClient(
        IOptions<RedisOptions> options,
        ILogger<RedisSecurityClient> logger)
    {
        _options = options.Value;
        _options.Validate();
        _logger = logger;
        _scripts = ScriptResourceNames.ToDictionary(
            entry => entry.Key,
            entry => ReadEmbeddedScript(entry.Value),
            StringComparer.Ordinal);

        // Maintenance scripts come from SecurityRebuilder registration in DI PostConfigure.
        _maintenanceScripts = (IReadOnlyDictionary<string, string>)_options.MaintenanceScripts;

        var configuration = ConfigurationOptions.Parse(_options.ConnectionString!);
        configuration.AbortOnConnectFail = false;
        configuration.AllowAdmin = true;
        configuration.AsyncTimeout = _options.CommandTimeoutMilliseconds;
        configuration.SyncTimeout = _options.CommandTimeoutMilliseconds;
        configuration.ConnectTimeout = _options.ConnectTimeoutMilliseconds;
        configuration.ConnectRetry = 0;
        configuration.BacklogPolicy = BacklogPolicy.FailFast;
        configuration.CertificateValidation += (_, _, _, _) => true;

        _multiplexer = ConnectionMultiplexer.Connect(configuration);
        var endpoints = _multiplexer.GetEndPoints();
        if (endpoints.Length != 1)
        {
            _multiplexer.Dispose();
            throw new InvalidOperationException("Security Redis must use one standalone primary endpoint.");
        }

        _database = _multiplexer.GetDatabase();
        _multiplexer.ConnectionFailed += (_, _) => { lock (_circuitLock) _epoch++; };
        _multiplexer.ConnectionRestored += (_, _) => { lock (_circuitLock) _epoch++; };
    }

    public async Task<string> ExecuteAsync(
        string scriptName,
        IReadOnlyList<string> keys,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken)
    {
        if (!_scripts.TryGetValue(scriptName, out var script))
        {
            throw new ArgumentOutOfRangeException(nameof(scriptName), "The Redis security script is not allow-listed.");
        }

        var redisKeys = keys.Select(key => (RedisKey)key).ToArray();
        var redisArgs = args.Select(value => (RedisValue)value).ToArray();

        return await RunRedisCommandAsync(
            async () =>
            {
                var result = await _database.ScriptEvaluateAsync(script, redisKeys, redisArgs);
                if (result.IsNull)
                {
                    throw new RedisException("The security Redis script returned no result.");
                }

                return result.ToString();
            },
            cancellationToken);
    }

    // ISecurityRedisMaintenance: runs maintenance scripts, validates runtime has not changed.
    Task<string> ISecurityRedisMaintenance.ExecuteAsync(string scriptName, IReadOnlyList<string> keys, IReadOnlyList<string> args, CancellationToken ct)
    {
        if (!_maintenanceScripts.TryGetValue(scriptName, out var source))
            throw new ArgumentException("Unknown maintenance script.", nameof(scriptName));
        return RunRedisCommandAsync(async () =>
        {
            var before = GetCurrentEpoch();
            var result = await EvaluateRawAsync(source, keys, args, ct);
            if (GetCurrentEpoch() != before) throw new SecurityUnavailableException();
            return result;
        }, ct);
    }

    internal Task<string> GetServerRunIdAsync(CancellationToken cancellationToken)
    {
        return RunRedisCommandAsync(async () =>
        {
            var endpoint = _multiplexer.GetEndPoints().Single();
            var sections = await _multiplexer.GetServer(endpoint).InfoAsync("server");
            foreach (var section in sections)
            {
                foreach (var entry in section)
                {
                    if (string.Equals(entry.Key, "run_id", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(entry.Value))
                    {
                        return entry.Value;
                    }
                }
            }

            throw new RedisException("Redis INFO server did not include a run_id.");
        }, cancellationToken);
    }

    internal async Task<SecurityRecoveryRuntime> CaptureRecoveryRuntimeAsync(CancellationToken ct)
    {
        var runId = await GetServerRunIdAsync(ct);
        long epoch;
        lock (_circuitLock) epoch = _epoch;
        return new SecurityRecoveryRuntime(runId, epoch);
    }

    internal async Task<SecurityRecoveryRuntime> CloseForRecoveryAsync(string generation, CancellationToken ct)
    {
        return await RunRedisCommandAsync(async () =>
        {
            var runId = await GetServerRunIdAsync(ct);
            long epochBefore;
            lock (_circuitLock) epochBefore = _epoch;
            var metaJson = JsonSerializer.Serialize(new { schemaVersion = 1, generation, state = "closed", serverRunId = runId }, Json);
            await _database.StringSetAsync("security:meta", metaJson, flags: CommandFlags.DemandMaster);
            long epochAfter;
            lock (_circuitLock) epochAfter = _epoch;
            if (epochBefore != epochAfter) throw new SecurityUnavailableException();
            return new SecurityRecoveryRuntime(runId, epochBefore);
        }, ct);
    }

    internal async Task<string> ExecuteRecoveryAsync(SecurityRecoveryRuntime runtime, string script, IReadOnlyList<string> keys,
        IReadOnlyList<string> args, CancellationToken ct)
    {
        if (!_maintenanceScripts.TryGetValue(script, out var source)) throw new ArgumentException($"Unknown recovery script: {script}");
        return await RunRedisCommandAsync(async () =>
        {
            long epochBefore;
            lock (_circuitLock) epochBefore = _epoch;
            if (epochBefore != runtime.Epoch) throw new SecurityUnavailableException();
            var currentRunId = await GetServerRunIdAsync(ct);
            if (currentRunId != runtime.ServerRunId) throw new SecurityUnavailableException();
            var result = await EvaluateRawAsync(source, keys, args, ct);
            long epochAfter;
            lock (_circuitLock) epochAfter = _epoch;
            if (epochBefore != epochAfter) throw new SecurityUnavailableException();
            return result;
        }, ct);
    }

    internal async Task OpenRecoveredAsync(SecurityRecoveryRequest request, AuthSecurityRecoveryAcknowledgement auth, CancellationToken ct)
    {
        if (auth.Generation != request.Generation || auth.ServerRunId != request.Runtime.ServerRunId
            || string.IsNullOrWhiteSpace(auth.DurableWatermark) || string.IsNullOrWhiteSpace(request.DmsWatermark)
            || !Guid.TryParseExact(auth.LeaseId, "N", out var lease) || lease.ToString("N") != auth.LeaseId) throw new SecurityUnavailableException();
        var result = await ExecuteRecoveryAsync(request.Runtime, "recover-security.lua", ["security:meta", "auth:recovery:lease"],
            [request.Generation, request.Runtime.ServerRunId, "open", request.DmsWatermark, auth.DurableWatermark, auth.LeaseId], ct);
        if (result != "ready") throw new SecurityUnavailableException();
    }

    internal async Task ApproveExistingRecoveredAsync(SecurityRecoveryRequest request, AuthSecurityRecoveryAcknowledgement auth, CancellationToken ct)
    {
        if (auth.Generation != request.Generation || auth.ServerRunId != request.Runtime.ServerRunId
            || string.IsNullOrWhiteSpace(auth.DurableWatermark) || string.IsNullOrWhiteSpace(request.DmsWatermark)) throw new SecurityUnavailableException();
        var raw = await ExecuteRecoveryAsync(request.Runtime, "read-recovery-meta.lua", ["security:meta"], [], ct);
        using var document = JsonDocument.Parse(raw);
        var meta = document.RootElement;
        if (meta.GetProperty("schemaVersion").GetInt32() != 1 || meta.GetProperty("state").GetString() != "ready"
            || meta.GetProperty("generation").GetString() != request.Generation || meta.GetProperty("serverRunId").GetString() != request.Runtime.ServerRunId
            || meta.GetProperty("dmsWatermark").GetString() != request.DmsWatermark || meta.GetProperty("authWatermark").GetString() != auth.DurableWatermark)
            throw new SecurityUnavailableException();
    }

    // Scan dms:* keys; COUNT 500 is a soft hint; caller batches <= 32.
    internal async Task<RecoveryScanPage> ScanOwnedKeysAsync(SecurityRecoveryRuntime runtime, string cursor, CancellationToken ct)
    {
        return await RunRedisCommandAsync(async () =>
        {
            long epochBefore;
            lock (_circuitLock) epochBefore = _epoch;
            if (epochBefore != runtime.Epoch) throw new SecurityUnavailableException();
            var currentRunId = await GetServerRunIdAsync(ct);
            if (currentRunId != runtime.ServerRunId) throw new SecurityUnavailableException();
            var result = (RedisResult[])(await _database.ExecuteAsync("SCAN",
                [cursor, "MATCH", "dms:*", "COUNT", 500], CommandFlags.DemandMaster))!;
            long epochAfter;
            lock (_circuitLock) epochAfter = _epoch;
            if (epochBefore != epochAfter || result.Length != 2) throw new SecurityUnavailableException();
            var keys = (RedisResult[])result[1]!;
            return new RecoveryScanPage(result[0].ToString(), keys.Select(x => x.ToString()).ToArray());
        }, ct);
    }

    // For test fixtures: writes meta as JSON string and validates runId.
    internal async Task ApproveFixtureAsync(string generation, string serverRunId, CancellationToken ct)
    {
        var currentRunId = await GetServerRunIdAsync(ct);
        if (currentRunId != serverRunId) throw new SecurityUnavailableException();
        var dmsWatermark = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("fixture-dms:" + generation))).ToLowerInvariant();
        var authWatermark = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("fixture-auth:" + generation))).ToLowerInvariant();
        var metaJson = JsonSerializer.Serialize(new { schemaVersion = 1, generation, state = "ready", serverRunId, dmsWatermark, authWatermark }, Json);
        await RunRedisCommandAsync(async () =>
        {
            await _database.StringSetAsync("security:meta", metaJson, flags: CommandFlags.DemandMaster);
            return true;
        }, ct);
    }

    public void Dispose() => _multiplexer.Dispose();

    internal Task SetSearchSessionAsync(Guid id, string value, TimeSpan ttl, CancellationToken ct) =>
        RunRedisCommandAsync(async () =>
        {
            if (!await _database.StringSetAsync($"clouddms:search:session:v1:{id:N}", value, ttl, When.NotExists))
                throw new RedisException("Search session could not be stored.");
            return true;
        }, ct);

    internal Task<string?> GetSearchSessionAsync(Guid id, CancellationToken ct) =>
        RunRedisCommandAsync(async () =>
        {
            var value = await _database.StringGetAsync($"clouddms:search:session:v1:{id:N}");
            return value.IsNull ? null : value.ToString();
        }, ct);

    private long GetCurrentEpoch() { lock (_circuitLock) return _epoch; }

    private async Task<T> RunRedisCommandAsync<T>(
        Func<Task<T>> operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfCircuitOpen();

        try
        {
            var result = await operation().WaitAsync(cancellationToken);
            RegisterSuccess();
            return result;
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            RegisterFailure();
            throw new SecurityUnavailableException(exception);
        }
    }

    private async Task<string> EvaluateRawAsync(string script, IReadOnlyList<string> keys, IReadOnlyList<string> args, CancellationToken ct)
    {
        var parameters = new List<object>(2 + keys.Count + args.Count) { script, keys.Count };
        parameters.AddRange(keys.Cast<object>());
        parameters.AddRange(args.Cast<object>());
        var result = await _database.ExecuteAsync("EVAL", parameters, CommandFlags.DemandMaster).WaitAsync(TimeSpan.FromSeconds(1), ct);
        if (result.IsNull) throw new SecurityUnavailableException();
        return result.ToString();
    }

    private void ThrowIfCircuitOpen()
    {
        lock (_circuitLock)
        {
            if (DateTimeOffset.UtcNow < _circuitOpenUntil)
            {
                throw new SecurityUnavailableException();
            }
        }
    }

    private void RegisterSuccess()
    {
        lock (_circuitLock)
        {
            _consecutiveFailures = 0;
            _circuitOpenUntil = DateTimeOffset.MinValue;
        }
    }

    private void RegisterFailure()
    {
        lock (_circuitLock)
        {
            _consecutiveFailures++;
            if (_consecutiveFailures >= _options.CircuitFailureThreshold)
            {
                _circuitOpenUntil = DateTimeOffset.UtcNow.AddMilliseconds(_options.CircuitOpenMilliseconds);
                _logger.LogWarning("Security Redis circuit opened; authorization stays fail-closed.");
            }
        }
    }

    private static string ReadEmbeddedScript(string resourceName)
    {
        using var stream = typeof(RedisSecurityClient).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded Redis script '{resourceName}' was not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

internal sealed record RecoveryScanPage(string Cursor, string[] Keys);
