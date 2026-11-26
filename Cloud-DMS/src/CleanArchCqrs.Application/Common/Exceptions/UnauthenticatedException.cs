namespace CleanArchCqrs.Application.Common.Exceptions;

public sealed class UnauthenticatedException : Exception
{
    public UnauthenticatedException()
        : base("The request is not authenticated.")
    {
    }
}
