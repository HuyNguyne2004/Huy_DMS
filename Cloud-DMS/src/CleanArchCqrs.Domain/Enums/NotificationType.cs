namespace CleanArchCqrs.Domain.Enums;

public enum NotificationType
{
    General = 0,
    QuotaRequest = 1,
    QuotaLocked = 2,
    QuotaUnlocked = 3,
    StorageProviderAlert = 4
}
