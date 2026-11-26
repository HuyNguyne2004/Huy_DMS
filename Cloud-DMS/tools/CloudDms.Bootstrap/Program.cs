using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Services;
using CloudDms.Bootstrap;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

// ─────────────────────────────────────────────────────────────────────────────
// CloudDms.Bootstrap — bootstrap a SystemAdmin test account.
//
// Usage:
//   dotnet run --project tools/CloudDms.Bootstrap -- --system-admin
//
// Required environment variables (exit 1 when any is missing):
//   BOOTSTRAP_ADMIN_EMAIL          e-mail for the admin account
//   BOOTSTRAP_ADMIN_PASSWORD       password (never logged)
//   BOOTSTRAP_ADMIN_FIRST_NAME     first name
//   BOOTSTRAP_ADMIN_LAST_NAME      last name
//   ConnectionStrings__DMS         DMS MySQL connection string
//   ConnectionStrings__Auth        Auth MySQL connection string
//   PasswordHashOptions__WorkFactor BCrypt work factor (integer 10–16)
// ─────────────────────────────────────────────────────────────────────────────

if (args.Length == 0 || !args.Contains("--system-admin"))
{
    Console.Error.WriteLine("Usage: dotnet run --project tools/CloudDms.Bootstrap -- --system-admin");
    return 1;
}

// Collect required environment variables; exit if any are missing.
var required = new[]
{
    "BOOTSTRAP_ADMIN_EMAIL",
    "BOOTSTRAP_ADMIN_PASSWORD",
    "BOOTSTRAP_ADMIN_FIRST_NAME",
    "BOOTSTRAP_ADMIN_LAST_NAME",
    "ConnectionStrings__DMS",
    "ConnectionStrings__Auth",
    "PasswordHashOptions__WorkFactor"
};

var missing = required.Where(k => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k))).ToArray();
if (missing.Length > 0)
{
    foreach (var key in missing)
        Console.Error.WriteLine($"Missing required environment variable: {key}");
    return 1;
}

var email      = Environment.GetEnvironmentVariable("BOOTSTRAP_ADMIN_EMAIL")!;
var password   = Environment.GetEnvironmentVariable("BOOTSTRAP_ADMIN_PASSWORD")!;
var firstName  = Environment.GetEnvironmentVariable("BOOTSTRAP_ADMIN_FIRST_NAME")!;
var lastName   = Environment.GetEnvironmentVariable("BOOTSTRAP_ADMIN_LAST_NAME")!;
var dmsConn    = Environment.GetEnvironmentVariable("ConnectionStrings__DMS")!;
var authConn   = Environment.GetEnvironmentVariable("ConnectionStrings__Auth")!;
var workFactor = int.Parse(Environment.GetEnvironmentVariable("PasswordHashOptions__WorkFactor")!);

using var loggerFactory = LoggerFactory.Create(b => b.AddConsole().SetMinimumLevel(LogLevel.Information));
var logger = loggerFactory.CreateLogger<SystemAdminBootstrapper>();

// Build DMS DbContext.
var dmsOptions = new DbContextOptionsBuilder<AppDbContext>()
    .UseMySql(dmsConn, new MySqlServerVersion(new Version(8, 4, 0)))
    .Options;
await using var dmsDb = new AppDbContext(dmsOptions, new DateTimeProvider());

// Build Auth DbContext.
var authOptions = new DbContextOptionsBuilder<AuthDbContext>()
    .UseMySql(authConn, new MySqlServerVersion(new Version(8, 0, 36)))
    .Options;
await using var authDb = new AuthDbContext(authOptions);

// Password hasher using the same BCrypt work factor as the Auth service.
var passwordHasher = new BCryptPasswordHasher(workFactor);

var bootstrapper = new SystemAdminBootstrapper(dmsDb, authDb, passwordHasher, logger);

try
{
    using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
    var result = await bootstrapper.EnsureAsync(email, password, firstName, lastName, cts.Token);

    if (result.Created)
        Console.WriteLine($"SystemAdmin account created. UserId={result.UserId:D}");
    else
        Console.WriteLine($"SystemAdmin account already exists (idempotent). UserId={result.UserId:D}");

    return 0;
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine($"Bootstrap failed: {ex.Message}");
    return 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Unexpected error during bootstrap: {ex}");
    logger.LogError(ex, "Bootstrap failed with unexpected error.");
    return 3;
}
