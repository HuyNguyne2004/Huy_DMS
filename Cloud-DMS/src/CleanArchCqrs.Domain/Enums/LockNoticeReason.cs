namespace CleanArchCqrs.Domain.Enums;

public enum LockNoticeReason
{
    TotalLocked = 0,
    EffectiveLocked = 1,
    ProviderShort = 2,
    ProviderFull = 3
}
