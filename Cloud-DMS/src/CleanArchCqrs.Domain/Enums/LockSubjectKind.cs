namespace CleanArchCqrs.Domain.Enums;

public enum LockSubjectKind
{
    Tenant = 0,
    Department = 1,
    DepartmentShared = 2,
    User = 3,
    StorageProvider = 4
}
