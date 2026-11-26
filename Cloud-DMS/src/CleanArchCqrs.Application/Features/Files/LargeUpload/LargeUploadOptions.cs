namespace CleanArchCqrs.Application.Features.Files.LargeUpload;

/// <summary>
/// Cấu hình cho luồng truyền file lớn (spec 5.8).
/// Bind từ section "Upload" và "Download".
/// </summary>
public sealed class LargeUploadOptions
{
    public UploadSettings Upload { get; set; } = new();
    public DownloadSettings Download { get; set; } = new();

    /// <summary>
    /// Kiểm tra tính hợp lệ: MaxStagingBytesPerProvider >= MaxStorageBytes, mọi giá trị > 0.
    /// </summary>
    public static bool Validate(LargeUploadOptions opts)
    {
        if (opts.Upload.MaxStorageBytes <= 0) return false;
        if (opts.Upload.MaxStagingBytesPerProvider <= 0) return false;
        if (opts.Upload.SessionIdleTimeout <= TimeSpan.Zero) return false;
        if (opts.Upload.SessionMaxLifetime <= TimeSpan.Zero) return false;
        if (opts.Upload.MaxActiveLargeSessionsPerUser <= 0) return false;
        if (opts.Upload.S3PartConcurrency <= 0) return false;
        if (opts.Download.LargeFileLinkLifetime <= TimeSpan.Zero) return false;
        if (opts.Download.MaxProxiedPerUser <= 0) return false;
        if (opts.Download.MaxProxiedPerTenant <= 0) return false;
        if (opts.Upload.MaxStagingBytesPerProvider < opts.Upload.MaxStorageBytes) return false;
        return true;
    }

    public sealed class UploadSettings
    {
        /// <summary>Dung lượng lưu trữ tối đa cho một file (bytes). Mặc định 250 GiB.</summary>
        public long MaxStorageBytes { get; set; } = 268435456000L;

        /// <summary>Dung lượng staging tối đa trên mỗi nhà cung cấp (bytes). Mặc định 1 TiB.</summary>
        public long MaxStagingBytesPerProvider { get; set; } = 1099511627776L;

        /// <summary>Thời gian chờ không hoạt động của phiên upload. Mặc định 24 giờ.</summary>
        public TimeSpan SessionIdleTimeout { get; set; } = TimeSpan.FromHours(24);

        /// <summary>Thời gian sống tối đa của phiên upload. Mặc định 7 ngày.</summary>
        public TimeSpan SessionMaxLifetime { get; set; } = TimeSpan.FromDays(7);

        /// <summary>Số phiên upload file lớn tối đa đồng thời mỗi người dùng. Mặc định 3.</summary>
        public int MaxActiveLargeSessionsPerUser { get; set; } = 3;

        /// <summary>Số luồng song song cho upload S3 multipart. Mặc định 4.</summary>
        public int S3PartConcurrency { get; set; } = 4;
    }

    public sealed class DownloadSettings
    {
        /// <summary>Thời gian sống của link tải file lớn. Mặc định 1 giờ.</summary>
        public TimeSpan LargeFileLinkLifetime { get; set; } = TimeSpan.FromHours(1);

        /// <summary>Số tải xuống qua proxy tối đa mỗi người dùng. Mặc định 2.</summary>
        public int MaxProxiedPerUser { get; set; } = 2;

        /// <summary>Số tải xuống qua proxy tối đa mỗi tenant. Mặc định 10.</summary>
        public int MaxProxiedPerTenant { get; set; } = 10;
    }
}
