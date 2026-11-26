using System.Globalization;
using CloudDms.Auth.Application.Common.Exceptions;
using Microsoft.Extensions.Logging;

namespace CloudDms.Auth.API.Middleware;

public sealed class AuthExceptionHandler(RequestDelegate next, ILogger<AuthExceptionHandler> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try { await next(context); }
        catch (Exception error) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            context.Response.Clear();
            context.Response.StatusCode = error switch
            {
                LoginLockedException => StatusCodes.Status429TooManyRequests,
                InvalidLoginException or InvalidRefreshTokenException => StatusCodes.Status401Unauthorized,
                _ => StatusCodes.Status503ServiceUnavailable
            };

            // Response body chi la "authentication_failed" hoac "service_unavailable" — hai nhom
            // gop, trong do 503 la catch-all cho moi exception khong luong truoc. Khong ghi lai
            // exception thi khong the chan doan duoc gi. Chi ghi path va exception, khong ghi
            // body, token, hay query string.
            // Ghi ca exception cho 401: InvalidLoginException duoc nem tu khoang 10 cho khac
            // nhau trong luong Google (ConsumeStateAsync, ExchangeAndVerifyAsync, kiem
            // EmailVerified, allowlist domain, tra cuu Identity, EnsureNoOtherLink...), nen
            // chi ten exception thi khong dinh vi duoc. Stack trace moi chi ra noi nem.
            if (context.Response.StatusCode == StatusCodes.Status503ServiceUnavailable)
                logger.LogError(error, "Auth {Method} {Path} tra 503 service_unavailable.",
                    context.Request.Method, context.Request.Path);
            else
                logger.LogWarning(error, "Auth {Method} {Path} tra {Status} ({ErrorType}).",
                    context.Request.Method, context.Request.Path, context.Response.StatusCode, error.GetType().Name);
            if (error is LoginLockedException locked) context.Response.Headers.RetryAfter = locked.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsJsonAsync(new { error = context.Response.StatusCode == 503 ? "service_unavailable" : "authentication_failed" }, context.RequestAborted);
        }
        finally
        {
            if (context.Response.StatusCode == 503) Application.Common.Diagnostics.SecurityTelemetry.Unavailable.Add(1);
        }
    }
}
