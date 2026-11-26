namespace CleanArchCqrs.Application.Common.Exceptions;

public sealed class BlockedExtensionException : Exception
{
    public BlockedExtensionException()
        : base("Loại tệp này không được phép tải lên.") { }
}
