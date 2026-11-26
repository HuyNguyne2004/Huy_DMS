namespace CloudDms.Auth.Application.Common.Interfaces;
public interface IProvisioningReadiness
{
    Task AssertReadyAsync(Guid userId, long identityVersion, CancellationToken ct);
}
