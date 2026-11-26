namespace CleanArchCqrs.Application.Common.Exceptions;

/// <summary>
/// Ném ra khi phiên upload đã hết hạn (idle timeout, absolute lifetime, hoặc provider session hết hạn).
/// Controller ánh xạ sang HTTP 410 Gone.
/// </summary>
public sealed class UploadSessionExpiredException : Exception
{
    public UploadSessionExpiredException(string message) : base(message) { }
}
