using System.Net;
using CleanArchCqrs.Infrastructure.Workers;
using Google;
using Google.Apis.Auth.OAuth2.Responses;

namespace CleanArchCqrs.Tests.Files;

/// <summary>
/// Xoá vật lý that bai vi ba ly do hoan toan khac nhau: credential cua provider sai, provider tu
/// choi quyen, hay loi index tam thoi. Gop ca ba vao INDEX_DEPENDENCY_OR_PROCESSING_FAILURE thi
/// nguoi van hanh khong biet phai sua gi — hai truong hop dau khong bao gio tu khoi phuc.
/// </summary>
public sealed class PurgeFailureCodeTests
{
    [Fact]
    public void ClientSecretSai_ThiLaStorageCredentialInvalid()
    {
        // Day la loi that quan sat duoc tren stack dev: refresh token cua provider Google Drive
        // bi tu choi vi client secret da bi rotate.
        var error = new TokenResponseException(new TokenErrorResponse
        {
            Error = "invalid_client",
            ErrorDescription = "The provided client secret is invalid."
        });

        Assert.Equal("STORAGE_CREDENTIAL_INVALID", DocumentIndexWorker.FailureCode(error));
    }

    [Fact]
    public void Google403_ThiLaStorageDeleteForbidden()
    {
        var error = new GoogleApiException("drive", "insufficientFilePermissions")
        {
            HttpStatusCode = HttpStatusCode.Forbidden
        };

        Assert.Equal("STORAGE_DELETE_FORBIDDEN", DocumentIndexWorker.FailureCode(error));
    }

    [Fact]
    public void GoogleLoiKhac_ThiLaStorageProviderRejected()
    {
        var error = new GoogleApiException("drive", "backendError")
        {
            HttpStatusCode = HttpStatusCode.InternalServerError
        };

        Assert.Equal("STORAGE_PROVIDER_REJECTED", DocumentIndexWorker.FailureCode(error));
    }

    [Fact]
    public void ObjectVanConSauKhiXoa_ThiLaPhysicalDeleteUnconfirmed()
    {
        Assert.Equal("PHYSICAL_DELETE_UNCONFIRMED",
            DocumentIndexWorker.FailureCode(new IOException("PHYSICAL_DELETE_UNCONFIRMED")));
    }

    [Fact]
    public void LoiKhongBietThiVanLaCatchAll()
    {
        Assert.Equal("INDEX_DEPENDENCY_OR_PROCESSING_FAILURE",
            DocumentIndexWorker.FailureCode(new InvalidOperationException("dieu gi khac")));
    }

    [Theory]
    [InlineData("STORAGE_CREDENTIAL_INVALID")]
    [InlineData("STORAGE_DELETE_FORBIDDEN")]
    [InlineData("STORAGE_PROVIDER_REJECTED")]
    [InlineData("PHYSICAL_DELETE_UNCONFIRMED")]
    [InlineData("INDEX_DEPENDENCY_OR_PROCESSING_FAILURE")]
    public void MaKhongTuChanDoanDuocThiPhaiInCaException(string code)
        => Assert.True(DocumentIndexWorker.NeedsFullException(code));

    [Theory]
    [InlineData("SCAN_AWAITING_VERIFICATION")]
    [InlineData("CANCELLED_OR_TIMEOUT")]
    [InlineData("READ_URL_RETENTION")]
    public void MaTuKhoiPhucThiChiCanMotDongWarning(string code)
        => Assert.False(DocumentIndexWorker.NeedsFullException(code));
}
