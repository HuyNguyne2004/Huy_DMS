using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Domain.Entities;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

public sealed class LargeUploadPolicyTests
{
    // ── Route validation ──────────────────────────────────────────────────────

    [Fact]
    public void Route_ExactThreshold_RequiresArchive()
    {
        // 104857600 bytes (exactly 100 MiB) + null archiveKind → phải ném
        var ex = Assert.Throws<UploadRouteMismatchException>(() =>
            LargeUploadPolicy.ValidateRoute(104_857_600L, null));
        Assert.NotNull(ex);
    }

    [Fact]
    public void Route_ThresholdPlusOne_RequiresRaw()
    {
        // 104857601 bytes + archiveKind="file" → phải ném (file lớn không được có archiveKind)
        var ex = Assert.Throws<UploadRouteMismatchException>(() =>
            LargeUploadPolicy.ValidateRoute(104_857_601L, "file"));
        Assert.NotNull(ex);
    }

    [Fact]
    public void Route_SmallFile_WithArchive_OK()
    {
        // Không ném
        LargeUploadPolicy.ValidateRoute(1024, "file");
    }

    [Fact]
    public void Route_LargeFile_WithoutArchive_OK()
    {
        // Không ném
        LargeUploadPolicy.ValidateRoute(104_857_601L, null);
    }

    // ── Part size: S3 ─────────────────────────────────────────────────────────

    [Fact]
    public void PartSize_S3_100GiB()
    {
        long size = 100L * 1024 * 1024 * 1024; // 100 GiB
        var (partSize, totalParts) = LargeUploadPolicy.ComputePartSize(StorageProviderType.S3, size);
        Assert.Equal(12_582_912, partSize);
        Assert.Equal(8534, totalParts);
    }

    [Theory]
    [InlineData(104_857_601L)]          // 100 MiB + 1
    [InlineData(1L * 1024 * 1024 * 1024)]       // 1 GiB
    [InlineData(50L * 1024 * 1024 * 1024)]      // 50 GiB
    [InlineData(250L * 1024 * 1024 * 1024)]     // 250 GiB
    [InlineData(5L * 1024 * 1024 * 1024 * 1024)] // 5 TiB
    public void PartSize_S3_NeverExceeds9000Parts(long size)
    {
        var (partSize, totalParts) = LargeUploadPolicy.ComputePartSize(StorageProviderType.S3, size);
        Assert.True(totalParts <= 9000, $"size={size}: parts={totalParts} exceeds 9000");
    }

    [Fact]
    public void PartSize_S3_Minimum8MiB()
    {
        // 200 MB → phần phải đúng 8 MiB (8388608) vì 200MB/9000 < 8 MiB
        long size = 200L * 1024 * 1024;
        var (partSize, _) = LargeUploadPolicy.ComputePartSize(StorageProviderType.S3, size);
        Assert.Equal(8_388_608, partSize);
    }

    // ── Part size: Google Drive ───────────────────────────────────────────────

    [Fact]
    public void PartSize_Google_16MiB()
    {
        var (partSize, totalParts) = LargeUploadPolicy.ComputePartSize(StorageProviderType.GoogleDrive, 500_000_000L);
        Assert.Equal(16_777_216, partSize);
        Assert.Null(totalParts);
    }

    // ── Part size: OneDrive ───────────────────────────────────────────────────

    [Fact]
    public void PartSize_OneDrive_10MiB()
    {
        var (partSize, _) = LargeUploadPolicy.ComputePartSize(StorageProviderType.OneDrive, 500_000_000L);
        Assert.Equal(10_485_760, partSize);
        Assert.Equal(0, partSize % 327_680); // phải là bội số của 320 KiB
    }
}
