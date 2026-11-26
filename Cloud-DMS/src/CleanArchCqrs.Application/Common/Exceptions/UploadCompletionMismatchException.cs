namespace CleanArchCqrs.Application.Common.Exceptions;

/// <summary>
/// Thrown when the object resolved by the server after a multipart upload
/// does not match the cloud file ID hint provided by the client.
/// </summary>
public sealed class UploadCompletionMismatchException : Exception
{
    public UploadCompletionMismatchException(string message) : base(message)
    {
    }
}
