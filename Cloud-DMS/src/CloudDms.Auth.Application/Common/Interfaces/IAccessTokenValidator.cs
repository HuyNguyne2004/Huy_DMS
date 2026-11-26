namespace CloudDms.Auth.Application.Common.Interfaces;
/// <summary>Validates an RS256 access token issued by this Auth service and returns the subject (UserId), or null if invalid.</summary>
public interface IAccessTokenValidator
{
    Guid? Validate(string token);
}
