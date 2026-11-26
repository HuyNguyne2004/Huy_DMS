namespace CloudDms.Auth.Application.Common.Exceptions;
public sealed class InvalidLoginException : Exception
{
    public InvalidLoginException() : base("Authentication failed.") { }
}
