namespace CloudDms.Auth.Application.Common.Interfaces;
public interface IIdentityPublication
{
    Task PublishAsync(Guid userId, CancellationToken ct);
}
