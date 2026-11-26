using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace CleanArchCqrs.Infrastructure.StorageMigrations;

// Cross-process writer fencing. Hold the lease around the WHOLE mutating request/worker unit,
// including its remote side effects, not merely SaveChanges (ExecuteUpdate bypasses SaveChanges).
public sealed class MigrationOperationGate(IConfiguration configuration)
{
    private readonly SemaphoreSlim slots = new(Math.Clamp((int)new MySqlConnectionStringBuilder(
        configuration.GetConnectionString("DefaultConnection") ?? "").MaximumPoolSize / 4, 1, 16));
    public async Task<IAsyncDisposable?> EnterAsync(Guid? tenant, bool migrationOperator, CancellationToken ct)
    {
        await slots.WaitAsync(ct);
        var connection = new MySqlConnection(configuration.GetConnectionString("DefaultConnection"));
        try
        {
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "SET SESSION innodb_lock_wait_timeout=5";
            await command.ExecuteNonQueryAsync(ct);
            var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            command.Transaction = transaction;
            // Normal writers share the fence; migration transitions wait for all in-flight writers.
            command.CommandText = migrationOperator ? "SELECT Id FROM StorageMigrationGate WHERE Id=1 FOR UPDATE"
                : "SELECT Id FROM StorageMigrationGate WHERE Id=1 LOCK IN SHARE MODE";
            if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) != 1) throw new StorageMigrationException("MIGRATION_FENCE_MISSING");
            if (!migrationOperator)
            {
                command.CommandText = tenant.HasValue
                    ? "SELECT EXISTS(SELECT 1 FROM StorageMigrationJobs j JOIN StorageMigrationTenants t ON t.JobId=j.Id WHERE j.Maintenance=1 AND t.CutOver=0 AND t.TenantId=@tenant)"
                    : "SELECT EXISTS(SELECT 1 FROM StorageMigrationJobs WHERE Maintenance=1)";
                command.Parameters.AddWithValue("@tenant", tenant?.ToString());
                if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) != 0)
                { await transaction.RollbackAsync(ct); await connection.DisposeAsync(); slots.Release(); return null; }
            }
            return new Lease(connection, transaction, slots, ct);
        }
        catch (MySqlException e) when (e.Number == 1205) { await connection.DisposeAsync(); slots.Release(); throw new StorageMigrationException("MIGRATION_WRITER_BUSY"); }
        catch { await connection.DisposeAsync(); slots.Release(); throw; }
    }
    // Unit fixtures without this infrastructure service keep their existing behavior.
    public static async Task<IAsyncDisposable?> WorkerAsync(IServiceProvider services, CancellationToken ct)
        => services.GetService<MigrationOperationGate>() is { } gate ? await gate.EnterAsync(null, false, ct) : new EmptyLease();
    private sealed class EmptyLease : IAsyncDisposable { public ValueTask DisposeAsync() => ValueTask.CompletedTask; }
    public static CancellationToken Cancellation(IAsyncDisposable? lease, CancellationToken fallback) => lease is Lease active ? active.Token : fallback;
    private sealed class Lease : IAsyncDisposable
    {
        private readonly MySqlConnection connection;
        private readonly MySqlTransaction transaction;
        private readonly SemaphoreSlim slots;
        private readonly CancellationTokenSource stop;
        private readonly Task heartbeat;
        private int disposed;
        public CancellationToken Token => stop.Token;
        public Lease(MySqlConnection connection, MySqlTransaction transaction, SemaphoreSlim slots, CancellationToken ct = default)
        {
            this.connection = connection; this.transaction = transaction; this.slots = slots;
            stop = CancellationTokenSource.CreateLinkedTokenSource(ct); heartbeat = CheckAsync();
        }
        private async Task CheckAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await Task.Delay(2000, stop.Token);
                    await using var query = connection.CreateCommand();
                    query.Transaction = transaction; query.CommandText = "SELECT 1";
                    if (Convert.ToInt32(await query.ExecuteScalarAsync(stop.Token)) != 1) { stop.Cancel(); return; }
                }
            }
            catch { stop.Cancel(); }
        }
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            stop.Cancel(); await heartbeat;
            try
            {
                await transaction.RollbackAsync();
            }
            finally { await connection.DisposeAsync(); stop.Dispose(); slots.Release(); }
        }
    }
}
