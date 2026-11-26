using Microsoft.AspNetCore.Mvc;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Features.Drive.Services;

namespace CleanArchCqrs.API.Middleware;

/// <summary>
/// Global exception handling middleware with RFC 7807 ProblemDetails responses.
/// </summary>
public class GlobalExceptionHandlerMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionHandlerMiddleware> _logger;

    public GlobalExceptionHandlerMiddleware(RequestDelegate next, ILogger<GlobalExceptionHandlerMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (SecurityUnavailableException securityUnavailable)
        {
            // Ghi kèm stack trace: 503 này có nhiều điểm ném khác nhau (readiness, snapshot,
            // scope chưa hoàn tất), không có stack trace thì không thể xác định nguyên nhân.
            _logger.LogWarning(
                securityUnavailable,
                "Security dependency unavailable while processing {Path}",
                context.Request.Path);
            await WriteProblemDetailsAsync(context, new SecurityUnavailableException());
        }
        catch (AuthorizationChangedException ex)
        {
            _logger.LogWarning(
                "Authorization state changed before processing {Path}",
                context.Request.Path);
            await WriteProblemDetailsAsync(context, ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled {ExceptionType} while processing {Path}", ex.GetType().Name, context.Request.Path);
            await WriteProblemDetailsAsync(context, ex);
        }
    }

    private static async Task WriteProblemDetailsAsync(HttpContext context, Exception exception)
    {
        var statusCode = exception switch
        {
            AuthorizationChangedException or
                AuthorizationMutationConflictException or
                AuthorizationMutationPendingException => StatusCodes.Status409Conflict,
            DriveAccessDeniedException => StatusCodes.Status403Forbidden,
            UnauthorizedAccessException => StatusCodes.Status401Unauthorized,
            SecurityUnavailableException or ProviderUploadLimitedException => StatusCodes.Status503ServiceUnavailable,
            KeyNotFoundException => StatusCodes.Status404NotFound,
            UploadSessionExpiredException => StatusCodes.Status410Gone,
            BlockedFileSignatureException => StatusCodes.Status422UnprocessableEntity,
            FluentValidation.ValidationException or InvalidOperationException or BusinessRuleException => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status500InternalServerError
        };

        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = statusCode switch
            {
                StatusCodes.Status409Conflict => "Conflict",
                StatusCodes.Status400BadRequest => "Bad request",
                StatusCodes.Status401Unauthorized => "Unauthorized",
                StatusCodes.Status403Forbidden => "Forbidden",
                StatusCodes.Status404NotFound => "Resource not found",
                StatusCodes.Status410Gone => "Gone",
                StatusCodes.Status422UnprocessableEntity => "Unprocessable Entity",
                StatusCodes.Status503ServiceUnavailable => "Security dependency unavailable",
                _ => "Internal server error"
            },
            // Chỉ các exception được thiết kế để mang message an toàn (validation, đổi
            // trạng thái quyền, BusinessRuleException) mới được phản hồi message gốc ra
            // client. InvalidOperationException dùng chung cho cả lỗi cấu hình/hạ tầng
            // nội bộ nên vẫn trả message chung; chi tiết thật đã được log ở server phía trên.
            Detail = GetSafeDetail(exception, statusCode),
            Instance = context.Request.Path
        };

        if (statusCode == StatusCodes.Status500InternalServerError)
        {
            problem.Type = "https://httpstatuses.com/500";
        }
        else if (statusCode == StatusCodes.Status401Unauthorized)
        {
            problem.Type = "https://httpstatuses.com/401";
        }
        else if (statusCode == StatusCodes.Status403Forbidden)
        {
            problem.Type = "https://httpstatuses.com/403";
        }
        else if (statusCode == StatusCodes.Status404NotFound)
        {
            problem.Type = "https://httpstatuses.com/404";
        }
        else if (statusCode == StatusCodes.Status503ServiceUnavailable)
        {
            problem.Type = "https://httpstatuses.com/503";
        }
        else if (statusCode == StatusCodes.Status409Conflict)
        {
            problem.Type = "https://httpstatuses.com/409";
            problem.Detail = exception switch
            {
                AuthorizationChangedException => "Phiên làm việc hoặc trạng thái ủy quyền của bạn đã thay đổi trong khi tải tệp. Vui lòng thử lại thao tác.",
                AuthorizationMutationConflictException => "Thao tác cập nhật bảo mật bị xung đột với một yêu cầu song song khác.",
                AuthorizationMutationPendingException => "Hệ thống bảo mật đang bận xử lý, vui lòng thử lại sau vài giây.",
                _ => "Dữ liệu bị xung đột trạng thái trong quá trình xử lý."
            };
            problem.Extensions["code"] = exception switch
            {
                AuthorizationChangedException => "AUTHORIZATION_CHANGED",
                AuthorizationMutationConflictException => "AUTHORIZATION_CONFLICT",
                AuthorizationMutationPendingException => "AUTHORIZATION_PENDING",
                _ => "CONFLICT"
            };
        }
        else if (statusCode == StatusCodes.Status400BadRequest)
        {
            problem.Type = "https://httpstatuses.com/400";
        }
        else if (statusCode == StatusCodes.Status422UnprocessableEntity)
        {
            problem.Type = "https://httpstatuses.com/422";
            if (exception is BlockedFileSignatureException)
                problem.Extensions["code"] = "BLOCKED_FILE_TYPE";
        }

        if (exception is ProviderUploadLimitedException limitEx)
        {
            problem.Extensions["code"] = "PROVIDER_LIMITED";
            if (limitEx.RetryAfter.HasValue)
                problem.Extensions["retryAfterSeconds"] = (int)Math.Ceiling(limitEx.RetryAfter.Value.TotalSeconds);
        }

        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/problem+json";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        await context.Response.WriteAsJsonAsync(problem);
    }

    private static string GetSafeDetail(Exception exception, int statusCode)
    {
        if (statusCode >= 500)
        {
            return "Request could not be completed.";
        }

        return exception switch
        {
            DriveAccessDeniedException => exception.Message,
            BlockedFileSignatureException => exception.Message,
            FluentValidation.ValidationException or
                AuthorizationChangedException or
                AuthorizationMutationConflictException or
                AuthorizationMutationPendingException or
                SecurityUnavailableException or
                BusinessRuleException or
                UploadSessionExpiredException => exception.Message,
            UnauthorizedAccessException => "Bạn không có quyền thực hiện thao tác này.",
            KeyNotFoundException => "Không tìm thấy tài nguyên được yêu cầu.",
            _ => "Yêu cầu không hợp lệ."
        };
    }
}
