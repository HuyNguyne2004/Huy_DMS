namespace CloudDms.Auth.Application.Common.Exceptions;
public sealed class InvalidRefreshTokenException : Exception
{
    public InvalidRefreshTokenException() : base("Refresh credential is invalid.") { }
}
