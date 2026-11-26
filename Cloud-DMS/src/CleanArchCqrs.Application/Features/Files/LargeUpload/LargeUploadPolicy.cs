using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Files.LargeUpload;

/// <summary>
/// Chính sách phân luồng và kích thước phần cho upload file lớn (spec 5.8).
/// </summary>
public static class LargeUploadPolicy
{
    /// <summary>Ngưỡng phân luồng: file &gt; threshold → luồng lớn (không có archiveKind).</summary>
    public const long LargeFileThresholdBytes = 104_857_600L; // 100 MiB

    // ── Giới hạn theo nhà cung cấp ──────────────────────────────────────────
    private const long S3MaxBytes        = 5_497_558_138_880L; // 5 TiB
    private const long GoogleMaxBytes    = 5_497_558_138_880L; // 5 TiB
    private const long OneDriveMaxBytes  = 268_435_456_000L;   // 250 GiB

    // ── Kích thước phần cố định / tối thiểu ─────────────────────────────────
    private const int S3MinPartBytes     = 8_388_608;    // 8 MiB
    private const int GooglePartBytes    = 16_777_216;   // 16 MiB
    private const int OneDrivePartBytes  = 10_485_760;   // 10 MiB (bội số 320 KiB)
    private const int OneDriveAlignment  = 327_680;      // 320 KiB

    private const int S3MaxParts = 9_000;

    /// <summary>
    /// Kiểm tra xem kích thước file có đúng với archiveKind không.
    /// </summary>
    /// <exception cref="UploadRouteMismatchException">Khi không khớp.</exception>
    public static void ValidateRoute(long sizeBytes, string? archiveKind)
    {
        if (sizeBytes <= LargeFileThresholdBytes)
        {
            // ≤ 100 MiB → phải có archiveKind
            if (archiveKind is null)
                throw new UploadRouteMismatchException(
                    "Tệp nhỏ hơn hoặc bằng 100 MiB phải chỉ định archiveKind (file/folder/batch). " +
                    "Dùng endpoint /api/files/upload cho tệp nhỏ hoặc cung cấp archiveKind.");
        }
        else
        {
            // > 100 MiB → phải không có archiveKind (raw large file)
            if (archiveKind is not null)
                throw new UploadRouteMismatchException(
                    "Tệp lớn hơn 100 MiB phải upload ở dạng nguyên bản (không có archiveKind). " +
                    "Hãy bỏ trường archiveKind khi upload file lớn.");
        }
    }

    /// <summary>Giới hạn kích thước file tối đa theo nhà cung cấp.</summary>
    public static long MaxBytesFor(StorageProviderType type) => type switch
    {
        StorageProviderType.S3        => S3MaxBytes,
        StorageProviderType.GoogleDrive => GoogleMaxBytes,
        StorageProviderType.OneDrive  => OneDriveMaxBytes,
        _                             => long.MaxValue
    };

    /// <summary>
    /// Tính kích thước phần và số phần dựa trên nhà cung cấp và kích thước file.
    /// </summary>
    /// <returns>(PartSizeBytes, TotalParts): TotalParts = null khi nhà cung cấp không dùng multipart chính xác.</returns>
    public static (int PartSizeBytes, int? TotalParts) ComputePartSize(StorageProviderType type, long sizeBytes)
    {
        switch (type)
        {
            case StorageProviderType.S3:
            {
                // S3: max(8 MiB, ceilToMiB(ceil(size / 9000)))
                const long mib = 1_048_576L;
                long rawBytes = (sizeBytes + S3MaxParts - 1) / S3MaxParts;          // ceil(size / 9000)
                long ceilMiB  = ((rawBytes + mib - 1) / mib) * mib;                 // ceil to MiB boundary
                int partSize  = (int)Math.Max(S3MinPartBytes, ceilMiB);
                int parts     = (int)((sizeBytes + partSize - 1) / partSize);
                return (partSize, parts);
            }
            case StorageProviderType.GoogleDrive:
                return (GooglePartBytes, null);
            case StorageProviderType.OneDrive:
                // OneDrive: 10 MiB, bội số 320 KiB (đã thỏa mãn vì 10 MiB = 10485760 = 32 × 327680)
                return (OneDrivePartBytes, null);
            default:
                return (S3MinPartBytes, null);
        }
    }
}
