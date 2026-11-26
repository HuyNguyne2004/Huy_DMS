using CleanArchCqrs.API.Authentication;
using CleanArchCqrs.API.Authorization;
using CleanArchCqrs.Application.DependencyInjection;
using CleanArchCqrs.Infrastructure.DependencyInjection;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Models;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.RateLimiting;

namespace CleanArchCqrs.API;

/// <summary>
/// Application startup - wires up all layers, middleware, Swagger, and seeds default data.
/// </summary>
public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        // Chặn HTTP thuần không được phép: DMS phải chạy HTTPS với mTLS (xem ConfigureKestrel bên dưới).
        // Nếu ASPNETCORE_HTTP_PORTS hoặc ASPNETCORE_URLS chứa http://, hệ thống sẽ từ chối khởi động.
        var httpPorts = builder.Configuration["ASPNETCORE_HTTP_PORTS"];
        var aspUrls   = builder.Configuration["ASPNETCORE_URLS"];
        if (!string.IsNullOrWhiteSpace(httpPorts))
            throw new InvalidOperationException(
                $"DMS không được phục vụ HTTP thuần. Xóa ASPNETCORE_HTTP_PORTS hoặc đặt ASPNETCORE_HTTP_PORTS=\"\". Giá trị hiện tại: '{httpPorts}'");
        if (!string.IsNullOrWhiteSpace(aspUrls) &&
            aspUrls.Split(';').Any(u => u.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                $"DMS không được phục vụ HTTP thuần. ASPNETCORE_URLS chứa URL http://: '{aspUrls}'");

        builder.Host.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = true;
            options.ValidateOnBuild = true;
        });

        // Hosting's information-level request-start log includes raw GET query strings.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

        builder.Services.AddProductionSecurity(builder.Configuration, builder.Environment);

        // Add services
        builder.Services.AddControllers();
        builder.Services.AddSignalR();
        builder.Services.AddMemoryCache();
        var searchRate = builder.Configuration.GetValue<int?>("RateLimiting:SearchPerMinute") ?? 30;
        var authRate = builder.Configuration.GetValue<int?>("RateLimiting:AuthPerMinute") ?? 10;
        var uploadRate = builder.Configuration.GetValue<int?>("RateLimiting:UploadPerMinute") ?? 10;
        if (new[] { searchRate, authRate, uploadRate }.Any(value => value is < 1 or > 10000))
            throw new InvalidOperationException("Rate limits must be between 1 and 10000 per minute.");
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, _) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return ValueTask.CompletedTask;
            };
            options.AddPolicy("file-search", context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = searchRate, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy("share-candidates", context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            // Existing controllers already reference these policies; register them when enabling the middleware.
            options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = authRate, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy("upload", context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = uploadRate, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });

        // CORS: restrict to configured frontend origins instead of trusting every origin.
        var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
            ?? Array.Empty<string>();

        builder.Services.AddCors(options =>
        {
            options.AddPolicy("AllowFrontend", policy =>
            {
                policy.WithOrigins(allowedOrigins)
                      .AllowAnyMethod()
                      .AllowAnyHeader()
                      .AllowCredentials();
            });
        });


        // Kong RS256 gateway authentication
        var gatewayConfig = builder.Configuration.GetSection("GatewayIdentity").Get<GatewayIdentityOptions>()
            ?? throw new ArgumentException("Gateway identity configuration is required.");
        if (gatewayConfig.Algorithm != "RS256"
            || string.IsNullOrWhiteSpace(gatewayConfig.Issuer)
            || string.IsNullOrWhiteSpace(gatewayConfig.Audience))
            throw new ArgumentException("Kong RS256 token constraints are required.");
        builder.Services.Configure<GatewayIdentityOptions>(builder.Configuration.GetSection("GatewayIdentity"));
        builder.Services.AddSingleton<GatewayCertificateValidator>();
        // M1: cache RS256 public keys once at startup; throws if any key file is missing.
        // Resolve relative paths from ContentRootPath so the server can be started from any
        // working directory (e.g. via dotnet run from the project dir or repo root).
        builder.Services.AddSingleton(sp =>
            new Rs256KeyCache(sp.GetRequiredService<IOptions<GatewayIdentityOptions>>().Value));

        // Configure Kestrel for mTLS: require client certificate from Kong gateway
        {
            var serverCertPath = builder.Configuration["UpstreamTls:CertificatePath"];
            if (string.IsNullOrWhiteSpace(serverCertPath))
                throw new ArgumentException("DMS upstream TLS certificate is required.");
            var serverCert = new X509Certificate2(
                serverCertPath,
                builder.Configuration["UpstreamTls:CertificatePassword"]);
            if (!serverCert.HasPrivateKey
                || serverCert.NotBefore.ToUniversalTime() > DateTime.UtcNow
                || serverCert.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
                throw new ArgumentException("DMS upstream TLS certificate must have a valid private key and lifetime.");
            var transport = new GatewayCertificateValidator(Options.Create(gatewayConfig));
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureHttpsDefaults(https =>
            {
                https.ServerCertificate = serverCert;
                https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
                https.ClientCertificateValidation = (cert, _, _) => transport.Validate(cert);
            }));
        }

        builder.Services
            .AddAuthentication(KongTokenAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, KongTokenAuthenticationHandler>(
                KongTokenAuthenticationHandler.SchemeName, _ => { });

        builder.Services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
        });
        builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddEndpointsApiExplorer();

        builder.Services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "Cloud DMS API",
                Version = "v1",
                Description = "Enterprise Multi-Tenant Document Management System with Clean Architecture & CQRS"
            });

            // Prevent schema ID collisions across namespaces
            c.CustomSchemaIds(type => type.FullName?.Replace("+", "."));
            c.ResolveConflictingActions(apiDescriptions => apiDescriptions.First());

            // Add JWT Bearer Auth definition to Swagger
            c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Description = "JWT Authorization header using the Bearer scheme. Example: \"Authorization: Bearer {token}\"",
                Name = "Authorization",
                In = ParameterLocation.Header,
                Type = SecuritySchemeType.ApiKey,
                Scheme = "Bearer"
            });

            c.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                {
                    new OpenApiSecurityScheme
                    {
                        Reference = new OpenApiReference
                        {
                            Type = ReferenceType.SecurityScheme,
                            Id = "Bearer"
                        }
                    },
                    Array.Empty<string>()
                }
            });
        });

        // Register application and infrastructure services
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddHttpClient();
        builder.Services.AddScoped<CleanArchCqrs.Application.Common.Interfaces.ICurrentUserService, CleanArchCqrs.API.Services.CurrentUserService>();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddApplicationServices();

        var app = builder.Build();
        if (builder.Configuration.GetValue<bool>("Database:InitializeOnStartup"))
        {
            using var scope = app.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await context.Database.MigrateAsync();
            await using var migrationStartupLease = await scope.ServiceProvider.GetRequiredService<CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate>()
                .EnterAsync(null, true, CancellationToken.None);
            if (!await context.StorageMigrationJobs.AnyAsync(j => j.Maintenance))
            {
            // SeedDemoData mặc định false — tuân thủ spec 7.6 (không có tài khoản demo mặc định).
            // Đặt "Database:SeedDemoData": "true" trong appsettings.Development.json NẾU muốn seed demo.
            var seedDemo = builder.Configuration.GetValue<bool>("Database:SeedDemoData", defaultValue: false);
            await DbInitializer.SeedDefaultDataAsync(context,
                scope.ServiceProvider.GetRequiredService<ILogger<Program>>(),
                isDevelopment: seedDemo);

            var recalculator = scope.ServiceProvider
                .GetRequiredService<CleanArchCqrs.Application.Features.Quota.Allocation.IQuotaAggregateRecalculator>();
            await recalculator.RecalculateAsync(CancellationToken.None);
            }

        }

        // Security readiness is managed by SecurityRecoveryWorker (IHostedService).
        // Configure pipeline
        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI(c =>
            {
                c.SwaggerEndpoint("/swagger/v1/swagger.json", "Cloud DMS API v1");
                c.RoutePrefix = string.Empty; // Swagger at root
            });
        }

        app.UseMiddleware<CleanArchCqrs.API.Middleware.GlobalExceptionHandlerMiddleware>();
        app.UseForwardedHeaders();
        app.Use(async (context, next) =>
        {
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            await next();
        });
        app.UseCors("AllowFrontend");
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<CleanArchCqrs.API.Middleware.StorageMigrationMaintenanceMiddleware>();
        app.MapControllers();
        app.MapHub<CleanArchCqrs.Infrastructure.Hubs.NotificationHub>("/api/hubs/notifications");
        app.MapHub<CleanArchCqrs.Infrastructure.Hubs.NotificationHub>("/hubs/notifications");

        await app.RunAsync();
    }

}
