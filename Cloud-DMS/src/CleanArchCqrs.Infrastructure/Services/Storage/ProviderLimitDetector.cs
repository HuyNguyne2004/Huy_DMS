using System.Net;
using CleanArchCqrs.Application.Common.Interfaces;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

/// <summary>
/// Phát hiện lỗi giới hạn từ nhà cung cấp lưu trữ (Google Drive, OneDrive).
/// </summary>
public sealed class ProviderLimitDetector : IProviderLimitDetector
{
    private static readonly HashSet<string> GoogleLimitReasons = new(StringComparer.OrdinalIgnoreCase)
    {
        "userRateLimitExceeded",
        "rateLimitExceeded",
        "storageQuotaExceeded",
        "uploadLimitExceeded"
    };

    public (bool IsLimit, TimeSpan? RetryAfter) TryDetect(Exception exception)
    {
        // Google.GoogleApiException
        if (exception is Google.GoogleApiException googleEx)
        {
            var statusCode = (int)googleEx.HttpStatusCode;
            if (statusCode is 403 or 429)
            {
                bool hasLimitReason = googleEx.Error?.Errors
                    ?.Any(e => GoogleLimitReasons.Contains(e.Reason ?? string.Empty)) == true;
                if (hasLimitReason)
                {
                    return (true, null);
                }
            }
        }

        // HttpRequestException (thrown by EnsureSuccessStatusCode for Google resumable sessions
        // or by OneDrive SDK)
        if (exception is HttpRequestException httpEx)
        {
            var statusCode = (int?)httpEx.StatusCode;
            if (statusCode is 429)
            {
                // Could be Google or OneDrive — treat as limit
                return (true, null);
            }

            if (statusCode is 507)
            {
                // OneDrive insufficient storage
                return (true, null);
            }

            if (statusCode is 403)
            {
                // For Google: check if the message contains one of the limit reason strings
                var msg = exception.Message + (exception.InnerException?.Message ?? string.Empty);
                if (GoogleLimitReasons.Any(r => msg.Contains(r, StringComparison.OrdinalIgnoreCase)))
                    return (true, null);
            }
        }

        // Microsoft Graph ServiceException (OneDrive SDK)
        // We check by type name to avoid a hard reference to the Microsoft Graph assembly here.
        if (exception.GetType().FullName?.Contains("ServiceException") == true)
        {
            // Extract status code via reflection
            var statusCodeProp = exception.GetType().GetProperty("StatusCode");
            if (statusCodeProp?.GetValue(exception) is HttpStatusCode sc)
            {
                var code = (int)sc;
                if (code is 429 or 507)
                    return (true, null);
            }
        }

        return (false, null);
    }

}
