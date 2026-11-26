namespace CleanArchCqrs.Application.Common.Exceptions;

/// <summary>
/// Ném ra khi kích thước file không khớp với loại upload yêu cầu (archiveKind).
/// File ≤ 100 MiB phải có archiveKind; file > 100 MiB phải không có archiveKind.
/// </summary>
public sealed class UploadRouteMismatchException : Exception
{
    public UploadRouteMismatchException(string message) : base(message) { }
}
