namespace CleanArchCqrs.Application.Common.Authorization;

public static class PermissionNames
{
    public const string FileUpload = "file.upload";
    public const string FileRestore = "file.restore";
    public const string FilePurge = "file.purge";
    public const string FileRead = "file.read";
    public const string FileUpdate = "file.update";
    public const string FileDelete = "file.delete";
    public const string FileShare = "file.share";
    public const string FileMetadataRead = "file.metadata.read";
    public const string BinPurge = "bin.purge";
    public const string UserRead = "user.read";
    public const string UserCreate = "user.create";
    public const string UserUpdate = "user.update";
    public const string UserDelete = "user.delete";
    public const string UserManage = "user.manage";
    public const string DepartmentRead = "department.read";
    public const string DepartmentManage = "department.manage";
    public const string StorageManage = "storage.manage";
    public const string DepartmentQuotaAllocate = "quota.department.allocate";
    public const string UserQuotaAllocate = "quota.user.allocate";
    public const string AuditRead = "audit.read";
    public const string SystemManage = "system.manage";

    public static HashSet<string> GetAllPermissions() =>
    [
        FileUpload, FileRestore, FilePurge, FileRead, FileUpdate, FileDelete, FileShare, FileMetadataRead,
        BinPurge, UserRead, UserCreate, UserUpdate, UserDelete, UserManage,
        DepartmentRead, DepartmentManage, StorageManage,
        DepartmentQuotaAllocate, UserQuotaAllocate, AuditRead, SystemManage
    ];

    public static HashSet<string> GetPermissionsForRoles(IEnumerable<string> roles)
    {
        var roleSet = roles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (roleSet.Contains("SystemAdmin"))
        {
            return GetAllPermissions();
        }

        var permissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Base permissions for all authenticated users (Employee / User / Member)
        permissions.Add(FileRead);
        permissions.Add(FileUpload);
        permissions.Add(FileUpdate);
        permissions.Add(FileDelete);
        permissions.Add(FileShare);
        permissions.Add(FileRestore);
        permissions.Add(UserRead);
        permissions.Add(DepartmentRead);

        if (roleSet.Contains("TenantAdmin"))
        {
            permissions.Add(DepartmentManage);
            permissions.Add(UserManage);
            permissions.Add(UserCreate);
            permissions.Add(UserUpdate);
            permissions.Add(UserDelete);
            permissions.Add(DepartmentQuotaAllocate);
            permissions.Add(UserQuotaAllocate);
            permissions.Add(FileMetadataRead);
            permissions.Add(FilePurge);
            permissions.Add(BinPurge);
            permissions.Add(StorageManage);
            permissions.Add(AuditRead);
        }

        if (roleSet.Contains("DepartmentAdmin") || roleSet.Contains("Manager"))
        {
            permissions.Add(DepartmentManage);
            permissions.Add(UserManage);
            permissions.Add(UserCreate);
            permissions.Add(UserUpdate);
            permissions.Add(UserDelete);
            permissions.Add(UserQuotaAllocate);
            permissions.Add(StorageManage);
            permissions.Add(FileMetadataRead);
            permissions.Add(FilePurge);
            permissions.Add(BinPurge);
            permissions.Add(AuditRead);
        }

        return permissions;
    }
}
