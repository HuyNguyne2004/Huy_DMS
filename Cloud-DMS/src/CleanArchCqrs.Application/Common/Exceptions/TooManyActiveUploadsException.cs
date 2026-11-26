namespace CleanArchCqrs.Application.Common.Exceptions;

/// <summary>
/// Ném ra khi người dùng đã có quá nhiều phiên upload file lớn đang hoạt động.
/// </summary>
public sealed class TooManyActiveUploadsException : Exception
{
    public TooManyActiveUploadsException(string message) : base(message) { }
}
