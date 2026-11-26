namespace CloudDms.Auth.Application.Common.Exceptions;
public sealed class SecurityUnavailableException : Exception
{
    public SecurityUnavailableException() : base("Security state is unavailable.") { }
}
