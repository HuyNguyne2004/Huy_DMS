using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.StorageMigrations;

namespace CleanArchCqrs.API.Middleware;

public sealed class StorageMigrationMaintenanceMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, MigrationOperationGate gate, ICurrentUserService user)
    {
        var path = http.Request.Path.Value?.ToLowerInvariant() ?? "";
        var mutation = !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method)
            && !HttpMethods.IsOptions(http.Request.Method);
        if (!mutation || path.StartsWith("/api/admin/storage-migrations") || path is "/api/auth/login" or "/api/auth/refresh" or "/api/auth/logout")
        { await next(http); return; }
        try
        {
            // Credential rotation is validated against the same account/root by its handler.
            var credentialRotation = HttpMethods.IsPut(http.Request.Method) && path.StartsWith("/api/admin/storage-providers/")
                && string.Equals(user.Role, "SystemAdmin", StringComparison.OrdinalIgnoreCase);
            await using var lease = await gate.EnterAsync(user.TenantId, credentialRotation, http.RequestAborted);
            if (lease is null) { await Conflict(http, "MIGRATION_MAINTENANCE"); return; }
            http.RequestAborted = MigrationOperationGate.Cancellation(lease, http.RequestAborted);
            await next(http);
        }
        catch (StorageMigrationException e) when (!http.Response.HasStarted) { await Conflict(http, e.Message); }
    }
    private static Task Conflict(HttpContext http, string code)
    {
        http.Response.StatusCode = 409;
        return http.Response.WriteAsJsonAsync(new { title = "Storage migration maintenance", status = 409, detail = code });
    }
}
