using System.Data;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace CloudDms.Auth.Infrastructure.Security;

// X-lock spans enumeration through coordinated open. Committed fence protects connection loss
// and the short commit/reacquire interval needed for a durable renewal.
internal sealed class AuthMutationGuard : IAsyncDisposable
{
    private readonly MySqlConnection _connection;
    private MySqlTransaction _transaction;
    private string? _sessionLock;
    private string? _leaseId;
    private bool _disposed;
    public long ConnectionId => _connection.ServerThread;
    public DateTimeOffset ExpiresAt { get; private set; }
    public TimeSpan Remaining { get; private set; }
    private AuthMutationGuard(MySqlConnection connection, MySqlTransaction transaction)
    { _connection = connection; _transaction = transaction; }

    public static async Task<AuthMutationGuard> AcquireAsync(AuthDbContext db, bool exclusive, CancellationToken ct)
    {
        var connection = new MySqlConnection(db.Database.GetConnectionString());
        MySqlTransaction? transaction = null;
        try
        {
            await connection.OpenAsync(ct);
            await using (var timeout = new MySqlCommand("SET SESSION innodb_lock_wait_timeout=5", connection))
                await timeout.ExecuteNonQueryAsync(ct);
            transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var sql = "SELECT Id, LeaseId FROM AuthSecurityGuard WHERE Id=1 " + (exclusive ? "FOR UPDATE" : "LOCK IN SHARE MODE");
            await using var command = new MySqlCommand(sql, connection, transaction) { CommandTimeout = 6 };
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct) || reader.GetInt32(0) != 1 || (!exclusive && !reader.IsDBNull(1))) throw new SecurityUnavailableException();
            return new AuthMutationGuard(connection, transaction);
        }
        catch (OperationCanceledException)
        { if (transaction is not null) await transaction.DisposeAsync(); await connection.DisposeAsync(); throw; }
        catch
        { if (transaction is not null) await transaction.DisposeAsync(); await connection.DisposeAsync(); throw new SecurityUnavailableException(); }
    }

    public static async Task<AuthMutationGuard> AcquireRecoveryAsync(AuthDbContext db, string leaseId, string owner,
        string generation, string runId, TimeSpan duration, CancellationToken ct)
    {
        var guard = await AcquireAsync(db, true, ct);
        try
        {
            await using var command = new MySqlCommand("""
                UPDATE AuthSecurityGuard SET LeaseId=@lease, LeaseOwner=@owner, LeaseGeneration=@generation,
                  LeaseRunId=@run, LeaseExpiresAt=TIMESTAMPADD(MICROSECOND,@duration,UTC_TIMESTAMP(6))
                WHERE Id=1 AND (LeaseId IS NULL OR LeaseExpiresAt<=UTC_TIMESTAMP(6))
                """, guard._connection, guard._transaction);
            command.Parameters.AddWithValue("@lease", leaseId); command.Parameters.AddWithValue("@owner", owner);
            command.Parameters.AddWithValue("@generation", generation); command.Parameters.AddWithValue("@run", runId);
            command.Parameters.AddWithValue("@duration", (long)(duration.TotalMilliseconds * 1000));
            if (await command.ExecuteNonQueryAsync(ct) != 1) throw new SecurityUnavailableException();
            guard._leaseId = leaseId;
            await guard.CommitAndRelockAsync(ct);
            return guard;
        }
        catch { await guard.DisposeAsync(); throw; }
    }

    public async Task ValidateRecoveryAsync(CancellationToken ct)
    {
        try
        {
            await using var command = new MySqlCommand("SELECT LeaseExpiresAt,TIMESTAMPDIFF(MICROSECOND,UTC_TIMESTAMP(6),LeaseExpiresAt) FROM AuthSecurityGuard WHERE Id=1 AND LeaseId=@lease AND LeaseExpiresAt>UTC_TIMESTAMP(6) FOR UPDATE", _connection, _transaction) { CommandTimeout = 2 };
            command.Parameters.AddWithValue("@lease", _leaseId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) throw new SecurityUnavailableException();
            var date = reader.GetDateTime(0);
            ExpiresAt = new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc));
            Remaining = TimeSpan.FromTicks(reader.GetInt64(1) * 10);
        }
        catch (OperationCanceledException) { throw; }
        catch { throw new SecurityUnavailableException(); }
    }

    public async Task RenewRecoveryAsync(TimeSpan duration, CancellationToken ct)
    {
        await ValidateRecoveryAsync(ct);
        await using var command = new MySqlCommand("UPDATE AuthSecurityGuard SET LeaseExpiresAt=TIMESTAMPADD(MICROSECOND,@duration,UTC_TIMESTAMP(6)) WHERE Id=1 AND LeaseId=@lease AND LeaseExpiresAt>UTC_TIMESTAMP(6)", _connection, _transaction);
        command.Parameters.AddWithValue("@lease", _leaseId); command.Parameters.AddWithValue("@duration", (long)(duration.TotalMilliseconds * 1000));
        if (await command.ExecuteNonQueryAsync(ct) != 1) throw new SecurityUnavailableException();
        await CommitAndRelockAsync(ct);
    }

    private async Task CommitAndRelockAsync(CancellationToken ct)
    {
        await _transaction.CommitAsync(ct); await _transaction.DisposeAsync();
        _transaction = await _connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await ValidateRecoveryAsync(ct);
    }

    public async Task LockSessionAsync(Guid sessionId, CancellationToken ct)
        => await LockNamedAsync("auth:session:" + sessionId.ToString("N"), ct);
    public async Task LockIdentityAsync(Guid userId, CancellationToken ct)
        => await LockNamedAsync("auth:identity:" + userId.ToString("N"), ct);
    private async Task LockNamedAsync(string name, CancellationToken ct)
    {
        if (_sessionLock is not null) throw new InvalidOperationException("Session lock is already held.");
        await using var command = new MySqlCommand("SELECT GET_LOCK(@name, 1)", _connection, _transaction) { CommandTimeout = 2 };
        command.Parameters.AddWithValue("@name", name);
        if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) != 1) throw new SecurityUnavailableException();
        _sessionLock = name;
    }

    internal async ValueTask AbandonRecoveryAsync()
    { _leaseId = null; await DisposeAsync(); } // retain committed fence when Redis invalidation ACK is unknown

    internal async Task<(string Id, string Generation, string RunId)?> ReadExpiredFenceAsync(CancellationToken ct)
    {
        await using var command = new MySqlCommand("SELECT LeaseId,LeaseGeneration,LeaseRunId FROM AuthSecurityGuard WHERE Id=1 AND LeaseId IS NOT NULL AND LeaseExpiresAt<=UTC_TIMESTAMP(6) FOR UPDATE", _connection, _transaction);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return (reader.GetString(0), reader.GetString(1), reader.GetString(2));
    }
    internal void OwnExpiredFence(string id) => _leaseId = id;

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return; _disposed = true;
        try
        {
            if (_sessionLock is not null)
            {
                await using var command = new MySqlCommand("SELECT RELEASE_LOCK(@name)", _connection, _transaction);
                command.Parameters.AddWithValue("@name", _sessionLock); await command.ExecuteScalarAsync(CancellationToken.None);
            }
            if (_leaseId is not null)
            {
                await using var release = new MySqlCommand("UPDATE AuthSecurityGuard SET LeaseId=NULL,LeaseOwner=NULL,LeaseGeneration=NULL,LeaseRunId=NULL,LeaseExpiresAt=NULL WHERE Id=1 AND LeaseId=@lease", _connection, _transaction);
                release.Parameters.AddWithValue("@lease", _leaseId); await release.ExecuteNonQueryAsync(CancellationToken.None);
                await _transaction.CommitAsync(CancellationToken.None);
            }
            else await _transaction.RollbackAsync(CancellationToken.None);
        }
        finally { await _transaction.DisposeAsync(); await _connection.DisposeAsync(); }
    }
}
