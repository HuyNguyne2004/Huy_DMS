namespace CleanArchCqrs.Application.Common.Authorization;

public enum FileScanGate
{
    CleanOnly,
    CleanOrTooLargeToScan,
    TooLargeToScanOnly
}
