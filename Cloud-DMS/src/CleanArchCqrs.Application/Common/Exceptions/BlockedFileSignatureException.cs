namespace CleanArchCqrs.Application.Common.Exceptions;

/// <summary>
/// Thrown when an uploaded file is rejected because its byte-level signature matches a blocked executable type.
/// Maps to HTTP 422 Unprocessable Entity with code "BLOCKED_FILE_TYPE".
/// </summary>
public sealed class BlockedFileSignatureException : Exception
{
    public string SignatureGroup { get; }

    public BlockedFileSignatureException(string signatureGroup)
        : base($"Tệp bị chặn do chứa chữ ký loại tệp không được phép: {signatureGroup}.")
    {
        SignatureGroup = signatureGroup;
    }
}
