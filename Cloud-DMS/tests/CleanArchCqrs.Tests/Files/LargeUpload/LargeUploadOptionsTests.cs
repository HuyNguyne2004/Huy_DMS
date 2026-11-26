using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

public class LargeUploadOptionsTests
{
    [Fact]
    public void Defaults_MatchSpec()
    {
        var opts = new LargeUploadOptions();

        // Upload section
        opts.Upload.MaxStorageBytes.Should().Be(268435456000L);
        opts.Upload.MaxStagingBytesPerProvider.Should().Be(1099511627776L);
        opts.Upload.SessionIdleTimeout.Should().Be(TimeSpan.FromHours(24));
        opts.Upload.SessionMaxLifetime.Should().Be(TimeSpan.FromDays(7));
        opts.Upload.MaxActiveLargeSessionsPerUser.Should().Be(3);
        opts.Upload.S3PartConcurrency.Should().Be(4);

        // Download section
        opts.Download.LargeFileLinkLifetime.Should().Be(TimeSpan.FromHours(1));
        opts.Download.MaxProxiedPerUser.Should().Be(2);
        opts.Download.MaxProxiedPerTenant.Should().Be(10);
    }

    [Fact]
    public void Validation_RejectsStagingBelowMaxFile()
    {
        var opts = new LargeUploadOptions();
        opts.Upload.MaxStagingBytesPerProvider = opts.Upload.MaxStorageBytes - 1;

        var valid = LargeUploadOptions.Validate(opts);

        valid.Should().BeFalse();
    }

    [Fact]
    public void ScanStatus_TooLargeToScan_IsValue4()
    {
        ((int)FileScanStatus.TooLargeToScan).Should().Be(4);
    }
}
