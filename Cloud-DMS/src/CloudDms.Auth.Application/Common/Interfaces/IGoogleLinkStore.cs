using CloudDms.Auth.Application.Common.Models;
namespace CloudDms.Auth.Application.Common.Interfaces;
public interface IGoogleLinkStore
{
    Task SaveStateAsync(string state, GoogleLoginState value, CancellationToken ct);
    Task<GoogleLoginState> ConsumeStateAsync(string state, string correlation, CancellationToken ct);
}
