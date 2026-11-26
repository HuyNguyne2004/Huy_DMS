using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Files.LargeUpload;

/// <summary>
/// Tính toán thời điểm hết hạn hiệu dụng của phiên upload file lớn.
/// </summary>
public static class UploadSessionLifecycle
{
    /// <summary>
    /// Trả về <c>min(LastActivityAt + idle, AbsoluteExpiresAt, ProviderSessionExpiresAt ?? DateTimeOffset.MaxValue)</c>.
    /// </summary>
    public static DateTimeOffset ComputeExpiresAt(FileUploadSession s, LargeUploadOptions o)
    {
        var idleExpiry = s.LastActivityAt + o.Upload.SessionIdleTimeout;
        var absolute = s.AbsoluteExpiresAt;
        var provider = s.ProviderSessionExpiresAt ?? DateTimeOffset.MaxValue;

        // Return the minimum of the three expiry candidates
        var result = idleExpiry;
        if (absolute < result) result = absolute;
        if (provider < result) result = provider;
        return result;
    }
}
