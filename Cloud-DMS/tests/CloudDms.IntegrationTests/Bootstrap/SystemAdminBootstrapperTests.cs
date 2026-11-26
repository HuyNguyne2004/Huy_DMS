using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Services;
using CloudDms.Bootstrap;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace CloudDms.IntegrationTests.Bootstrap;

// ─────────────────────────────────────────────────────────────────────────────
// Fixtures
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Spins up a fresh MySQL container for the DMS database (all migrations, no legacy seed).
/// </summary>
public sealed class BootstrapDmsMySqlFixture : IAsyncLifetime
{
    private readonly string _containerName = $"cloud-dms-bootstrap-dms-{Guid.NewGuid():N}";
    private string? _connectionString;
    private bool _containerStarted;

    public async Task InitializeAsync()
    {
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var envFile = Path.Combine(Path.GetTempPath(), $"cloud-dms-bootstrap-dms-{Guid.NewGuid():N}.env");
        try
        {
            await File.WriteAllTextAsync(envFile,
                $"MYSQL_ROOT_PASSWORD={password}{Environment.NewLine}MYSQL_DATABASE=cloud_dms_bootstrap_test{Environment.NewLine}",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            await RunDockerAsync("run", "--detach", "--rm", "--name", _containerName,
                "--publish", "127.0.0.1::3306", "--env-file", envFile, "mysql:8.4");
            _containerStarted = true;
        }
        finally
        {
            if (File.Exists(envFile)) File.Delete(envFile);
        }

        var port = await WaitForPublishedPortAsync();
        _connectionString = new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1",
            Port = (uint)port,
            UserID = "root",
            Password = password,
            Database = "cloud_dms_bootstrap_test",
            ConnectionTimeout = 3,
            DefaultCommandTimeout = 15
        }.ConnectionString;

        await WaitForMySqlAsync();

        // Run all DMS migrations on a fresh empty database.
        await using var context = CreateDbContext();
        await context.Database.MigrateAsync();
    }

    public AppDbContext CreateDbContext()
    {
        if (_connectionString is null)
            throw new InvalidOperationException("DMS MySQL fixture has not been initialized.");
        return new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(_connectionString, new MySqlServerVersion(new Version(8, 4, 0)))
                .Options,
            new DateTimeProvider());
    }

    public async Task DisposeAsync()
    {
        if (_containerStarted)
            await RunDockerAsync("rm", "--force", _containerName);
    }

    private async Task<int> WaitForPublishedPortAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var text = await RunDockerAsync("port", _containerName, "3306/tcp");
            if (int.TryParse(text.Trim().Split(':').Last(), out var port) && port > 0)
                return port;
            await Task.Delay(250, timeout.Token);
        }
    }

    private async Task WaitForMySqlAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync(timeout.Token);
                await new MySqlCommand("SELECT 1", conn).ExecuteScalarAsync(timeout.Token);
                return;
            }
            catch (MySqlException) when (!timeout.IsCancellationRequested)
            {
                await Task.Delay(500, timeout.Token);
            }
        }
    }

    private static async Task<string> RunDockerAsync(params string[] arguments)
    {
        var info = new ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("Could not start Docker CLI.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Docker command failed: {(await stderr).Trim()}");
        return (await stdout).Trim();
    }
}

/// <summary>
/// Spins up a fresh MySQL container for the Auth database (all migrations).
/// </summary>
public sealed class BootstrapAuthMySqlFixture : IAsyncLifetime
{
    private readonly string _containerName = $"cloud-dms-bootstrap-auth-{Guid.NewGuid():N}";
    private string? _connectionString;
    private bool _containerStarted;

    public async Task InitializeAsync()
    {
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var envFile = Path.Combine(Path.GetTempPath(), $"cloud-dms-bootstrap-auth-{Guid.NewGuid():N}.env");
        try
        {
            await File.WriteAllTextAsync(envFile,
                $"MYSQL_ROOT_PASSWORD={password}{Environment.NewLine}MYSQL_DATABASE=cloud_dms_auth_bootstrap_test{Environment.NewLine}",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            await RunDockerAsync("run", "--detach", "--rm", "--name", _containerName,
                "--publish", "127.0.0.1::3306", "--env-file", envFile, "mysql:8.4");
            _containerStarted = true;
        }
        finally
        {
            if (File.Exists(envFile)) File.Delete(envFile);
        }

        var port = await WaitForPublishedPortAsync();
        _connectionString = new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1",
            Port = (uint)port,
            UserID = "root",
            Password = password,
            Database = "cloud_dms_auth_bootstrap_test",
            ConnectionTimeout = 3,
            DefaultCommandTimeout = 15
        }.ConnectionString;

        await WaitForMySqlAsync();

        // Run all Auth migrations.
        await using var context = CreateDbContext();
        await context.Database.MigrateAsync();
    }

    public AuthDbContext CreateDbContext()
    {
        if (_connectionString is null)
            throw new InvalidOperationException("Auth MySQL fixture has not been initialized.");
        return new AuthDbContext(
            new DbContextOptionsBuilder<AuthDbContext>()
                .UseMySql(_connectionString, new MySqlServerVersion(new Version(8, 4, 0)))
                .Options);
    }

    public async Task DisposeAsync()
    {
        if (_containerStarted)
            await RunDockerAsync("rm", "--force", _containerName);
    }

    private async Task<int> WaitForPublishedPortAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var text = await RunDockerAsync("port", _containerName, "3306/tcp");
            if (int.TryParse(text.Trim().Split(':').Last(), out var port) && port > 0)
                return port;
            await Task.Delay(250, timeout.Token);
        }
    }

    private async Task WaitForMySqlAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            try
            {
                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync(timeout.Token);
                await new MySqlCommand("SELECT 1", conn).ExecuteScalarAsync(timeout.Token);
                return;
            }
            catch (MySqlException) when (!timeout.IsCancellationRequested)
            {
                await Task.Delay(500, timeout.Token);
            }
        }
    }

    private static async Task<string> RunDockerAsync(params string[] arguments)
    {
        var info = new ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("Could not start Docker CLI.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Docker command failed: {(await stderr).Trim()}");
        return (await stdout).Trim();
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// Collection + Tests
// ─────────────────────────────────────────────────────────────────────────────

[CollectionDefinition("Bootstrap integration", DisableParallelization = true)]
public sealed class BootstrapCollection
    : ICollectionFixture<BootstrapDmsMySqlFixture>,
      ICollectionFixture<BootstrapAuthMySqlFixture> { }

[Collection("Bootstrap integration")]
public sealed class SystemAdminBootstrapperTests(
    BootstrapDmsMySqlFixture dmsFixture,
    BootstrapAuthMySqlFixture authFixture)
{
    // BCrypt work factor for tests (10 is minimum and fastest for CI).
    private const int TestWorkFactor = 10;
    private const string TestPassword = "BootstrapP@ssw0rd!SecureEnough";
    private const string TestFirstName = "Bootstrap";
    private const string TestLastName = "Admin";

    // Each test method that creates a user must use its own unique email to avoid
    // cross-test state pollution (all tests share the same DB fixture instance).
    private static string UniqueEmail() => $"{Guid.NewGuid():N}@example.test";

    private SystemAdminBootstrapper CreateBootstrapper(AppDbContext dms, AuthDbContext auth)
        => new(dms, auth, new BCryptPasswordHasher(TestWorkFactor),
               NullLogger<SystemAdminBootstrapper>.Instance);

    // ─────────────────────────────────────────────────────────────────────────
    // Test 1: First-time bootstrap creates admin who can log in.
    // ─────────────────────────────────────────────────────────────────────────
    [Fact]
    public async Task Ensure_OnEmptyDatabases_CreatesAdminWhoCanLogIn()
    {
        var testEmail = UniqueEmail();

        await using var dms  = dmsFixture.CreateDbContext();
        await using var auth = authFixture.CreateDbContext();

        var bootstrapper = CreateBootstrapper(dms, auth);
        var result = await bootstrapper.EnsureAsync(
            testEmail, TestPassword, TestFirstName, TestLastName,
            CancellationToken.None);

        // ── DMS assertions ────────────────────────────────────────────────
        Assert.True(result.Created,  "Expected Created=true on first run.");
        Assert.NotEqual(Guid.Empty,   result.UserId);

        await using var dmsVerify = dmsFixture.CreateDbContext();
        var user = await dmsVerify.Users
            .Include(u => u.UserRoles)
            .FirstOrDefaultAsync(u => u.Id == result.UserId);
        Assert.NotNull(user);
        Assert.Equal(testEmail,     user.Email);
        Assert.Equal(TestFirstName, user.FirstName);
        Assert.Equal(TestLastName,  user.LastName);
        Assert.True(user.IsActive);
        Assert.True(user.EmailConfirmed);
        Assert.Null(user.TenantId);
        Assert.Null(user.DepartmentId);

        // Must have exactly one UserRole pointing at SystemAdmin.
        var roleId   = user.UserRoles.Single().RoleId;
        var roleName = await dmsVerify.Roles.Where(r => r.Id == roleId).Select(r => r.Name).SingleAsync();
        Assert.Equal("SystemAdmin", roleName);

        // ── Auth assertions ───────────────────────────────────────────────
        await using var authVerify = authFixture.CreateDbContext();
        var identity = await authVerify.Identities
            .FirstOrDefaultAsync(i => i.UserId == result.UserId);
        Assert.NotNull(identity);
        Assert.Equal(testEmail.Trim().ToUpperInvariant(), identity.NormalizedEmail);
        Assert.True(identity.IsActive);
        Assert.True(identity.Ready);
        Assert.Null(identity.PendingOperationId);
        Assert.Equal(1L, identity.Version);
        Assert.NotNull(identity.PasswordHash);

        // BCrypt verification: the stored hash must match the password.
        Assert.True(
            BCrypt.Net.BCrypt.Verify(TestPassword, identity.PasswordHash),
            "Stored BCrypt hash does not match the bootstrap password.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Test 2: Running EnsureAsync a second time is idempotent.
    // ─────────────────────────────────────────────────────────────────────────
    [Fact]
    public async Task Ensure_RunTwice_SecondReturnsCreatedFalse_NoDuplicate()
    {
        var testEmail = UniqueEmail();

        await using var dms  = dmsFixture.CreateDbContext();
        await using var auth = authFixture.CreateDbContext();
        var bootstrapper = CreateBootstrapper(dms, auth);

        // First run.
        var first = await bootstrapper.EnsureAsync(
            testEmail, TestPassword, TestFirstName, TestLastName,
            CancellationToken.None);
        Assert.True(first.Created);

        // Second run on fresh contexts.
        await using var dms2  = dmsFixture.CreateDbContext();
        await using var auth2 = authFixture.CreateDbContext();
        var bootstrapper2 = CreateBootstrapper(dms2, auth2);
        var second = await bootstrapper2.EnsureAsync(
            testEmail, TestPassword, TestFirstName, TestLastName,
            CancellationToken.None);

        Assert.False(second.Created,         "Second run must return Created=false.");
        Assert.Equal(first.UserId, second.UserId);

        // Exactly one user and one Auth identity must exist.
        await using var dmsVerify = dmsFixture.CreateDbContext();
        var userCount = await dmsVerify.Users.CountAsync(u => u.Email == testEmail);
        Assert.Equal(1, userCount);

        await using var authVerify = authFixture.CreateDbContext();
        var identityCount = await authVerify.Identities.CountAsync(i => i.UserId == first.UserId);
        Assert.Equal(1, identityCount);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Test 3: Existing email without SystemAdmin role must fail without changes.
    // ─────────────────────────────────────────────────────────────────────────
    [Fact]
    public async Task Ensure_ExistingEmailWithoutSystemAdminRole_FailsWithoutChanges()
    {
        // Arrange: create a DMS user with the SAME email but Employee role.
        await using var dmsSetup = dmsFixture.CreateDbContext();
        await DbInitializer.SeedDefaultDataAsync(
            dmsSetup,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        var employeeEmail = $"employee-conflict-{Guid.NewGuid():N}@example.test";
        var existingUser = new CleanArchCqrs.Domain.Entities.User(
            null, null, employeeEmail, "Existing", "User", null);
        existingUser.EmailConfirmed = true;
        dmsSetup.Users.Add(existingUser);

        var employeeRole = await dmsSetup.Roles.FirstAsync(r => r.Name == "Employee");
        dmsSetup.UserRoles.Add(new CleanArchCqrs.Domain.Entities.UserRole(
            Guid.NewGuid(), existingUser.Id, employeeRole.Id));
        await dmsSetup.SaveChangesAsync();

        // Act: bootstrap with the same email.
        await using var dms  = dmsFixture.CreateDbContext();
        await using var auth = authFixture.CreateDbContext();
        var bootstrapper = CreateBootstrapper(dms, auth);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => bootstrapper.EnsureAsync(
                employeeEmail, TestPassword, TestFirstName, TestLastName,
                CancellationToken.None));

        Assert.Contains("does not have the SystemAdmin role", ex.Message);

        // State must be unchanged: no Auth identity created for this user.
        await using var authVerify = authFixture.CreateDbContext();
        var identityExists = await authVerify.Identities
            .AnyAsync(i => i.UserId == existingUser.Id);
        Assert.False(identityExists,
            "No Auth identity should have been created after the bootstrap conflict.");

        // The DMS user must still exist with its original role (Employee), not modified.
        await using var dmsVerify = dmsFixture.CreateDbContext();
        var roleIds = await dmsVerify.UserRoles
            .Where(ur => ur.UserId == existingUser.Id)
            .Select(ur => ur.RoleId)
            .ToListAsync();
        Assert.Single(roleIds);
        var roleName = await dmsVerify.Roles
            .Where(r => r.Id == roleIds[0])
            .Select(r => r.Name)
            .SingleAsync();
        Assert.Equal("Employee", roleName);
    }
}
