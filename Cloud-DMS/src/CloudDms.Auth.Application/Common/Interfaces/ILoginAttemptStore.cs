using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Application.Common.Interfaces;
public interface ILoginAttemptStore
{
    Task<LoginAttemptState> GetAsync(string emailKey, CancellationToken ct);
    Task<LoginAttemptState> CompleteAsync(string emailKey, bool passwordValid, CancellationToken ct);
}
