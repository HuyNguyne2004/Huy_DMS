using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using StackExchange.Redis;

namespace CloudDms.Auth.Infrastructure.Security;

public sealed class RedisSecurityClient : ISecurityRedis, ISecurityRedisMaintenance, IDisposable
{
    private const string MetaKey = "security:meta";
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConfigurationOptions _configuration;
    private readonly IReadOnlyDictionary<string, string> _scripts;
    private readonly IReadOnlyDictionary<string, string> _maintenanceScripts;
    private readonly object _sync = new();
    private Task<ConnectionMultiplexer>? _connection;
    private Approval? _approval;
    private long _epoch;
    private int _failures;
    private long _circuitUntil;
    private bool _hasEverConnected;
    private bool _disposed;

    public RedisSecurityClient(RedisOptions options)
    {
        _configuration = options.Configuration?.Clone() ?? ConfigurationOptions.Parse(options.ConnectionString);
        if (_configuration.EndPoints.Count != 1 || !string.IsNullOrEmpty(_configuration.ServiceName))
            throw new ArgumentException("Security Redis requires one dedicated primary endpoint.", nameof(options));
        _configuration.AbortOnConnectFail = false;
        _configuration.ConnectTimeout = 2000;
        _configuration.ConnectRetry = 0;
        _configuration.AsyncTimeout = 1000;
        _configuration.SyncTimeout = 1000;
        _configuration.BacklogPolicy = BacklogPolicy.FailFast;
        _configuration.AllowAdmin = true;
        _configuration.CertificateValidation += (_, _, _, _) => true;
        _scripts = new Dictionary<string, string>(options.Scripts, StringComparer.Ordinal);
        _maintenanceScripts = new Dictionary<string, string>(options.MaintenanceScripts, StringComparer.Ordinal);
        if (_scripts.Keys.Intersect(_maintenanceScripts.Keys, StringComparer.Ordinal).Any())
            throw new ArgumentException("Read and maintenance script registries must be disjoint.", nameof(options));
    }

    public Task<string> ExecuteAsync(string scriptName, IReadOnlyList<string> keys, IReadOnlyList<string> args, CancellationToken ct)
    {
        if (!_scripts.TryGetValue(scriptName, out var source)) throw new ArgumentException("Unknown security script.", nameof(scriptName));
        return GuardAsync(async () =>
        {
            var approval = await ValidateApprovalAsync(ct);
            var result = await EvaluateAsync(source, keys, args, ct);
            var after = await ValidateApprovalAsync(ct);
            if (approval != after) throw new SecurityUnavailableException();
            return result;
        }, ct);
    }

    Task<string> ISecurityRedisMaintenance.ExecuteAsync(string scriptName, IReadOnlyList<string> keys, IReadOnlyList<string> args, CancellationToken ct)
    {
        if (!_maintenanceScripts.TryGetValue(scriptName, out var source)) throw new ArgumentException("Unknown maintenance script.", nameof(scriptName));
        // Registry riêng được code Infrastructure đăng ký; không nhận Lua từ request/config HTTP.
        return GuardAsync(async () =>
        {
            var before = await ReadRuntimeAsync(ct);
            var result = await EvaluateAsync(source, keys, args, ct);
            var after = await ReadRuntimeAsync(ct);
            if (before != after) throw new SecurityUnavailableException();
            return result;
        }, ct);
    }

    internal Task<string> AssertReadyAsync(CancellationToken ct) => GuardAsync(async () => (await ValidateApprovalAsync(ct)).Generation, ct);

    internal void InvalidateApproval() { lock (_sync) _approval = null; }
    internal Task<AuthRecoveryRuntime> CaptureRecoveryRuntimeAsync(CancellationToken ct) => GuardAsync(async () =>
    {
        var runtime = await ReadRuntimeAsync(ct); return new AuthRecoveryRuntime(runtime.RunId, runtime.Epoch);
    }, ct);

    internal Task<string> ExecuteRecoveryAsync(AuthRecoveryRuntime runtime, string name, IReadOnlyList<string> keys, IReadOnlyList<string> args, CancellationToken ct)
        => GuardAsync(async () =>
        {
            if (!_maintenanceScripts.TryGetValue(name, out var source)) throw new ArgumentException("Unknown recovery script.");
            var before = await ReadRuntimeAsync(ct);
            if (before.RunId != runtime.ServerRunId || before.Epoch != runtime.Epoch) throw new SecurityUnavailableException();
            var result = await EvaluateAsync(source, keys, args, ct);
            if (before != await ReadRuntimeAsync(ct)) throw new SecurityUnavailableException();
            return result;
        }, ct);

    internal Task<(string Cursor, string[] Keys)> ScanOwnedKeysAsync(AuthRecoveryRuntime runtime, string cursor, CancellationToken ct)
        => GuardAsync(async () =>
        {
            var before = await ReadRuntimeAsync(ct);
            if (before.RunId != runtime.ServerRunId || before.Epoch != runtime.Epoch) throw new SecurityUnavailableException();
            var connection = await GetConnectionAsync(ct);
            var result = (RedisResult[])(await connection.GetDatabase().ExecuteAsync("SCAN", [cursor, "MATCH", "auth:*", "COUNT", 500], CommandFlags.DemandMaster).WaitAsync(CommandTimeout, ct))!;
            if (before != await ReadRuntimeAsync(ct) || result.Length != 2) throw new SecurityUnavailableException();
            return (result[0].ToString(), ((RedisResult[])result[1]!).Select(x => x.ToString()).ToArray());
        }, ct);

    internal async Task ApproveRecoveredAsync(AuthRecoveryRequest request, AuthRecoveryRuntime local, string watermark, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(await ExecuteRecoveryAsync(local, "auth-recovery-read", [MetaKey], [], ct));
        var meta = document.RootElement;
        if (meta.GetProperty("schemaVersion").GetInt32() != 1 || meta.GetProperty("generation").GetString() != request.Generation
            || meta.GetProperty("serverRunId").GetString() != local.ServerRunId
            || (meta.GetProperty("state").GetString() != "closed" && meta.GetProperty("state").GetString() != "ready")) throw new SecurityUnavailableException();
        if (meta.GetProperty("state").GetString() == "ready" &&
            (meta.GetProperty("dmsWatermark").GetString() != request.DmsWatermark || meta.GetProperty("authWatermark").GetString() != watermark)) throw new SecurityUnavailableException();
        lock (_sync)
        {
            if (_epoch != local.Epoch) throw new SecurityUnavailableException();
            _approval = new Approval(request.Generation, local.ServerRunId, local.Epoch, request.DmsWatermark, watermark);
        }
    }

    internal Task ApproveFixtureAsync(string generation, string serverRunId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(generation);
        ArgumentException.ThrowIfNullOrWhiteSpace(serverRunId);
        return GuardAsync(async () =>
        {
            var before = await ReadRuntimeAsync(ct);
            if (before.RunId != serverRunId) throw new SecurityUnavailableException();
            // Hook friend assembly fixture; Application và production readiness không expose đường này.
            var dmsWatermark = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes("fixture-dms:" + generation))).ToLowerInvariant();
            var authWatermark = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes("fixture-auth:" + generation))).ToLowerInvariant();
            var value = JsonSerializer.Serialize(new Meta(1, generation, "ready", serverRunId, dmsWatermark, authWatermark), Json);
            var connection = await GetConnectionAsync(ct);
            await connection.GetDatabase().StringSetAsync(MetaKey, value, flags: CommandFlags.DemandMaster).WaitAsync(CommandTimeout, ct);
            var after = await ReadRuntimeAsync(ct);
            lock (_sync)
            {
                if (before != after || _epoch != before.Epoch) throw new SecurityUnavailableException();
                _approval = new Approval(generation, serverRunId, before.Epoch, dmsWatermark, authWatermark);
            }
            return true;
        }, ct);
    }

    private async Task<Approval> ValidateApprovalAsync(CancellationToken ct)
    {
        var before = await ReadRuntimeAsync(ct);
        var connection = await GetConnectionAsync(ct);
        var value = await connection.GetDatabase().StringGetAsync(MetaKey, CommandFlags.DemandMaster).WaitAsync(CommandTimeout, ct);
        Meta? meta;
        try { meta = value.IsNull ? null : JsonSerializer.Deserialize<Meta>(value.ToString(), Json); }
        catch (JsonException) { throw new SecurityUnavailableException(); }
        var after = await ReadRuntimeAsync(ct);
        lock (_sync)
        {
            if (meta is null || meta.SchemaVersion != 1 || meta.State != "ready"
                || meta.ServerRunId != before.RunId || before != after
                || string.IsNullOrWhiteSpace(meta.DmsWatermark) || string.IsNullOrWhiteSpace(meta.AuthWatermark))
                throw new SecurityUnavailableException();

            if (_approval is null)
            {
                _approval = new Approval(meta.Generation, before.RunId, before.Epoch, meta.DmsWatermark, meta.AuthWatermark);
            }
            else if (_approval.Generation != meta.Generation || _approval.RunId != before.RunId
                || _approval.DmsWatermark != meta.DmsWatermark || _approval.AuthWatermark != meta.AuthWatermark)
            {
                throw new SecurityUnavailableException();
            }
            return _approval;
        }
    }

    private async Task<string> EvaluateAsync(string script, IReadOnlyList<string> keys, IReadOnlyList<string> args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var connection = await GetConnectionAsync(ct);
        // Raw EVAL tránh EVALSHA cache/NOSCRIPT retry của ScriptEvaluateAsync.
        var parameters = new List<object>(2 + keys.Count + args.Count) { script, keys.Count };
        parameters.AddRange(keys.Cast<object>());
        parameters.AddRange(args.Cast<object>());
        var result = await connection.GetDatabase().ExecuteAsync("EVAL", parameters, CommandFlags.DemandMaster)
            .WaitAsync(CommandTimeout, ct);
        if (result.IsNull) throw new SecurityUnavailableException();
        return result.ToString();
    }

    private async Task<Runtime> ReadRuntimeAsync(CancellationToken ct)
    {
        var connection = await GetConnectionAsync(ct);
        long epoch;
        lock (_sync) epoch = _epoch;
        var server = connection.GetServer(_configuration.EndPoints.Single());
        if (!server.IsConnected || server.IsReplica) { RecordFailure(); throw new SecurityUnavailableException(); }
        var info = (await server.InfoAsync(flags: CommandFlags.DemandMaster).WaitAsync(CommandTimeout, ct))
            .SelectMany(section => section).ToDictionary(pair => pair.Key, pair => pair.Value);
        if (!info.TryGetValue("run_id", out var runId) || string.IsNullOrWhiteSpace(runId)
            || !info.TryGetValue("role", out var role) || role != "master"
            || !info.TryGetValue("redis_mode", out var mode) || mode != "standalone")
        { RecordFailure(); throw new SecurityUnavailableException(); }
        lock (_sync)
        {
            if (_epoch != epoch) throw new SecurityUnavailableException();
            if (_approval is not null && _approval.RunId != runId) _approval = null;
        }
        return new Runtime(runId, epoch);
    }

    private Task<ConnectionMultiplexer> GetConnectionAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connection is { IsFaulted: true }) _connection = null;
            _connection ??= ConnectAsync();
            return _connection.WaitAsync(TimeSpan.FromSeconds(2), ct);
        }
    }
    private async Task<ConnectionMultiplexer> ConnectAsync()
    {
        var connection = await ConnectionMultiplexer.ConnectAsync(_configuration);
        connection.ConnectionFailed += OnConnectionChanged;
        connection.ConnectionRestored += OnConnectionChanged;
        lock (_sync)
        {
            if (_disposed) { connection.Dispose(); throw new ObjectDisposedException(nameof(RedisSecurityClient)); }
            _epoch++;
            _approval = null;
        }
        await Task.Yield();
        lock (_sync) { _hasEverConnected = true; }
        return connection;
    }
    private void OnConnectionChanged(object? sender, ConnectionFailedEventArgs e)
    {
        lock (_sync)
        {
            if (!_hasEverConnected) return;
            _epoch++;
            _approval = null;
        }
    }
    private async Task<T> GuardAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_sync) if (Environment.TickCount64 < _circuitUntil) throw new SecurityUnavailableException();
        try
        {
            var result = await action();
            lock (_sync) { _failures = 0; }
            return result;
        }
        catch (Exception error) when (error is RedisException or RedisCommandException or TimeoutException or IOException)
        {
            RecordFailure();
            // Không đưa connection string/password hoặc Lua payload vào exception/log.
            throw new SecurityUnavailableException();
        }
        catch (OperationCanceledException)
        {
            lock (_sync) _approval = null;
            throw;
        }
        catch (SecurityUnavailableException)
        {
            lock (_sync) _approval = null;
            throw;
        }
    }
    private void RecordFailure()
    {
        lock (_sync)
        {
            _approval = null;
            if (++_failures >= 3)
            {
                _circuitUntil = Environment.TickCount64 + 5000;
                _failures = 0;
                _connection = null;
                _hasEverConnected = false;
                _epoch++;
            }
        }
    }
    public void Dispose()
    {
        ConnectionMultiplexer? connection = null;
        lock (_sync)
        {
            _disposed = true;
            _approval = null;
            if (_connection is { IsCompletedSuccessfully: true }) connection = _connection.Result;
        }
        connection?.Dispose();
    }
    private sealed record Meta(int SchemaVersion, string Generation, string State, string ServerRunId, string? DmsWatermark = null, string? AuthWatermark = null);
    private sealed record Approval(string Generation, string RunId, long Epoch, string DmsWatermark, string AuthWatermark);
    private sealed record Runtime(string RunId, long Epoch);
}
