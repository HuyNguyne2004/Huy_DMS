using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CleanArchCqrs.Infrastructure.Security;

// Khóa cùng connection, thứ tự global rồi scope; bao phủ cả các scope chồng lấn.
internal sealed class AuthorizationPublicationLock(AppDbContext db) : IAsyncDisposable
{
    private readonly List<string> _held = [];
    private bool _opened;
    public static async Task<AuthorizationPublicationLock> AcquireAsync(AppDbContext db, string scope, CancellationToken ct)
    {
        var result = new AuthorizationPublicationLock(db);
        try
        {
            if (db.Database.GetDbConnection().State != ConnectionState.Open)
            { await db.Database.OpenConnectionAsync(ct); result._opened = true; }
            await result.AcquireOneAsync("dms:authorization:publication", ct);
            await result.AcquireOneAsync("dms:authorization:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..40], ct);
            return result;
        }
        catch { await result.DisposeAsync(); throw; }
    }
    private async Task AcquireOneAsync(string name, CancellationToken ct)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT GET_LOCK(@name, 5)";
        Add(command, "@name", name);
        if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) != 1) throw new TimeoutException("Authorization scope is busy.");
        _held.Add(name);
    }
    private static void Add(DbCommand command, string name, string value)
    { var parameter = command.CreateParameter(); parameter.ParameterName = name; parameter.Value = value; command.Parameters.Add(parameter); }
    public async ValueTask DisposeAsync()
    {
        try
        {
            foreach (var name in _held.AsEnumerable().Reverse())
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT RELEASE_LOCK(@name)"; Add(command, "@name", name);
                await command.ExecuteScalarAsync(CancellationToken.None);
            }
        }
        finally { if (_opened) await db.Database.CloseConnectionAsync(); }
    }
}

// Thiết lập ambient ExecutionStrategy để EF không retry các lệnh nằm trong transaction này.
internal sealed class AuthorizationExecutionStrategy(AppDbContext db) : ExecutionStrategy(db, 0, TimeSpan.Zero)
{
    protected override bool ShouldRetryOn(Exception exception) => false;
}
