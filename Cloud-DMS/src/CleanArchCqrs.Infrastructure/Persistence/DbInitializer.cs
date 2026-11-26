using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CleanArchCqrs.Infrastructure.Persistence
{
    public static class DbInitializer
    {
        /// <summary>
        /// Hạn mức seed cho tenant demo ACME. Giữ nhỏ có chủ đích: tài khoản lưu trữ Local
        /// khai dung lượng theo ổ đĩa thật và phần cấp cho ACME trừ trực tiếp vào phần còn
        /// cấp được cho các tenant tạo sau.
        /// </summary>
        private const long AcmeSeedQuotaBytes = 5L * 1024 * 1024 * 1024;

        public static async Task SeedDefaultDataAsync(
            AppDbContext context,
            ILogger logger,
            bool isDevelopment = false)
        {
            try
            {
                await SeedPermissionsAsync(context, logger);
                await SeedRolesAsync(context, logger);
                await SeedRolePermissionsAsync(context, logger);

                if (isDevelopment)
                {
                    await SeedTenantsAndUsersAsync(context, logger);
                    logger.LogInformation(
                        "Default RBAC data & demo accounts seeded successfully (Development mode).");
                }
                else
                {
                    logger.LogInformation(
                        "Default RBAC data seeded successfully (Production mode - demo accounts skipped).");
                }
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "An error occurred while seeding default database data.");
            }
        }

        private static async Task SeedPermissionsAsync(
            AppDbContext context,
            ILogger logger)
        {
            var permissions = new Dictionary<string, string>
            {
                ["tenant.read"] = "View tenant information",
                ["tenant.manage"] = "Manage tenant information",

                ["user.read"] = "View users",
                ["user.create"] = "Create users",
                ["user.update"] = "Update users",
                ["user.delete"] = "Delete users",
                ["user.manage"] = "Manage users",

                ["role.read"] = "View roles",
                ["role.manage"] = "Manage roles",

                ["department.read"] = "View departments",
                ["department.create"] = "Create departments",
                ["department.update"] = "Update departments",
                ["department.delete"] = "Delete departments",
                ["department.manage"] = "Manage departments",

                ["file.read"] = "View files",
                ["file.upload"] = "Upload files",
                ["file.update"] = "Update files",
                ["file.delete"] = "Delete files",
                ["file.share"] = "Share files",
                ["file.restore"] = "Restore deleted files",
                ["file.purge"] = "Permanently purge files",
                ["file.metadata.read"] = "Read file metadata",
                ["bin.purge"] = "Purge recycle bin",

                ["folder.read"] = "View folders",
                ["folder.create"] = "Create folders",
                ["folder.update"] = "Update folders",
                ["folder.delete"] = "Delete folders",

                ["storage.read"] = "View storage information",
                ["storage.manage"] = "Manage storage",

                ["audit.read"] = "View audit logs",

                ["system.manage"] = "Manage system",
                ["quota.department.allocate"] = "Allocate department quota",
                ["quota.user.allocate"] = "Allocate user quota"
            };

            foreach (var item in permissions)
            {
                var exists = await context.Permissions
                    .AnyAsync(x => x.Name == item.Key);

                if (exists)
                    continue;

                var permission = new Permission(
                    Guid.NewGuid(),
                    item.Key,
                    item.Value);

                await context.Permissions.AddAsync(permission);
            }

            await context.SaveChangesAsync();

            logger.LogInformation(
                "Default permissions seeded.");
        }

        private static async Task SeedRolesAsync(
            AppDbContext context,
            ILogger logger)
        {
            var roles = new Dictionary<string, string>
            {
                ["SystemAdmin"] =
                    "System administrator with full system access",

                ["TenantAdmin"] =
                    "Administrator of a tenant",

                ["DepartmentAdmin"] =
                    "Administrator of a department within a tenant",

                ["Manager"] =
                    "Manager within a tenant",

                ["Employee"] =
                    "Regular employee"
            };

            foreach (var item in roles)
            {
                var exists = await context.Roles
                    .AnyAsync(x => x.Name == item.Key);

                if (exists)
                    continue;

                var role = new Role(
                    Guid.NewGuid(),
                    item.Key,
                    item.Value);

                await context.Roles.AddAsync(role);
            }

            await context.SaveChangesAsync();

            logger.LogInformation(
                "Default roles seeded.");
        }

        private static async Task SeedRolePermissionsAsync(
            AppDbContext context,
            ILogger logger)
        {
            var systemAdmin = await context.Roles
                .FirstAsync(x => x.Name == "SystemAdmin");

            var tenantAdmin = await context.Roles
                .FirstAsync(x => x.Name == "TenantAdmin");

            var departmentAdmin = await context.Roles
                .FirstOrDefaultAsync(x => x.Name == "DepartmentAdmin");

            var manager = await context.Roles
                .FirstAsync(x => x.Name == "Manager");

            var employee = await context.Roles
                .FirstAsync(x => x.Name == "Employee");

            var permissions = await context.Permissions
                .ToDictionaryAsync(x => x.Name);

            var rolePermissions = new Dictionary<string, string[]>
            {
                ["SystemAdmin"] = permissions.Keys.ToArray(),

                ["TenantAdmin"] =
                [
                    "tenant.read",
                    "tenant.manage",

                    "user.read",
                    "user.create",
                    "user.update",
                    "user.delete",
                    "user.manage",

                    "role.read",
                    "role.manage",

                    "department.read",
                    "department.create",
                    "department.update",
                    "department.delete",
                    "department.manage",

                    "file.read",
                    "file.upload",
                    "file.update",
                    "file.delete",
                    "file.share",

                    "folder.read",
                    "folder.create",
                    "folder.update",
                    "folder.delete",

                    "storage.read",
                    "storage.manage",

                    "audit.read",

                    "quota.department.allocate",
                    "quota.user.allocate"
                ],

                ["DepartmentAdmin"] =
                [
                    "user.read",
                    "user.create",
                    "user.update",
                    "user.manage",

                    "department.read",
                    "department.manage",

                    "file.read",
                    "file.upload",
                    "file.update",
                    "file.delete",
                    "file.share",

                    "folder.read",
                    "folder.create",
                    "folder.update",
                    "folder.delete",

                    "storage.read",
                    "storage.manage",

                    "audit.read",

                    "quota.user.allocate"
                ],

                ["Manager"] =
                [
                    "user.read",

                    "department.read",

                    "file.read",
                    "file.upload",
                    "file.update",
                    "file.delete",
                    "file.share",

                    "folder.read",
                    "folder.create",
                    "folder.update",
                    "folder.delete",

                    "storage.read"
                ],

                ["Employee"] =
                [
                    "department.read",

                    "file.read",
                    "file.upload",
                    "file.update",
                    "file.delete",
                    "file.share",

                    "folder.read",
                    "folder.create",
                    "folder.update",
                    "folder.delete",

                    "storage.read"
                ]
            };

            var roleMap = new Dictionary<string, Role?>
            {
                ["SystemAdmin"] = systemAdmin,
                ["TenantAdmin"] = tenantAdmin,
                ["DepartmentAdmin"] = departmentAdmin,
                ["Manager"] = manager,
                ["Employee"] = employee
            };

            foreach (var rolePermission in rolePermissions)
            {
                if (!roleMap.TryGetValue(rolePermission.Key, out var role) || role == null)
                    continue;

                foreach (var permissionName in rolePermission.Value)
                {
                    if (!permissions.TryGetValue(permissionName, out var permission))
                        continue;

                    var exists = await context.RolePermissions
                        .AnyAsync(x =>
                            x.RoleId == role.Id &&
                            x.PermissionId == permission.Id);

                    if (exists)
                        continue;

                    await context.RolePermissions.AddAsync(
                        new RolePermission(
                            Guid.NewGuid(),
                            role.Id,
                            permission.Id));
                }
            }

            await context.SaveChangesAsync();

            logger.LogInformation(
                "Role permissions seeded.");
        }

        private static async Task SeedTenantsAndUsersAsync(
            AppDbContext context,
            ILogger logger)
        {
            // 0. Seed Default Storage Provider if none exists
            var defaultProvider = await context.StorageProviders.FirstOrDefaultAsync(p => p.Type == StorageProviderType.Local);
            if (defaultProvider == null)
            {
                defaultProvider = new StorageProvider(
                    name: "Default Local Storage",
                    type: StorageProviderType.Local,
                    configEncrypted: "{}",
                    totalCapacityBytes: 500L * 1024 * 1024 * 1024, // 500 GB
                    usedCapacityBytes: 0L,
                    rootFolderId: "App_Data/Storage");

                await context.StorageProviders.AddAsync(defaultProvider);
                await context.SaveChangesAsync();
            }

            // 1. Seed Demo Tenant if none exists
            var acmeTenant = await context.Tenants.FirstOrDefaultAsync(t => t.Code == "ACME");
            if (acmeTenant == null)
            {
                // 5 GiB, không phải 100 GiB: tenant demo này giữ chỗ trên cùng tài khoản lưu trữ
                // với mọi tenant tạo sau. ProviderCapacity.AvailableForGrant trừ cả phần đã cấp
                // cho các tenant khác, nên một khoản seed lớn làm mọi lần cấp quota sau đó
                // thất bại với "Tài khoản lưu trữ chỉ còn 0 để cấp".
                acmeTenant = new Tenant(
                    Guid.NewGuid(),
                    "Acme Corporation",
                    "ACME",
                    AcmeSeedQuotaBytes)
                {
                    Description = "Global Enterprise Demo Tenant"
                };
                await context.Tenants.AddAsync(acmeTenant);
                await context.SaveChangesAsync();
            }

            // Roles
            var sysAdminRole = await context.Roles.FirstOrDefaultAsync(r => r.Name == "SystemAdmin");
            var tenantAdminRole = await context.Roles.FirstOrDefaultAsync(r => r.Name == "TenantAdmin");

            // 3a. Seed dev sysadmin (sysadmin@local.com) — dùng fixed Id khớp với Auth dev seeder.
            var devSysAdminEmail = Environment.GetEnvironmentVariable("DEV_SYSADMIN_EMAIL")?.Trim() is { Length: > 0 } envEmail
                ? envEmail
                : "sysadmin@local.com";
            // Id cố định phải trùng với CloudDms.Auth.Infrastructure.Persistence.AuthDevSeeder.SysAdminUserId.
            // Tra theo Id trước vì đó là khóa duy nhất thật: tra theo email khiến việc đổi
            // DEV_SYSADMIN_EMAIL chèn lần hai với cùng khóa chính.
            var devSysAdminId = new Guid("a1b2c3d4-0000-0000-0000-000000000001");
            var devSysAdminUser = await context.Users
                .FirstOrDefaultAsync(u => u.Id == devSysAdminId || u.Email == devSysAdminEmail);
            if (devSysAdminUser == null)
            {
                devSysAdminUser = new User(
                    tenantId: null,
                    departmentId: null,
                    email: devSysAdminEmail,
                    firstName: "Sys",
                    lastName: "Admin",
                    phoneNumber: null
                );
                devSysAdminUser.Id = devSysAdminId;
                devSysAdminUser.EmailConfirmed = true;
                await context.Users.AddAsync(devSysAdminUser);
                await context.SaveChangesAsync();

                if (sysAdminRole != null)
                {
                    await context.UserRoles.AddAsync(new UserRole(Guid.NewGuid(), devSysAdminUser.Id, sysAdminRole.Id));
                    await context.SaveChangesAsync();
                }
            }

            // 3. Seed System Admin Account
            var sysAdminEmail = "admin@clouddms.com";
            var sysAdminUser = await context.Users.FirstOrDefaultAsync(u => u.Email == sysAdminEmail);
            if (sysAdminUser == null)
            {
                sysAdminUser = new User(
                    tenantId: null,
                    departmentId: null,
                    email: sysAdminEmail,
                    firstName: "System",
                    lastName: "Administrator",
                    phoneNumber: "+84 901 234 567"
                );
                // Tài khoản demo seed sẵn phải đăng nhập được ngay; LoginCommandHandler
                // chặn đăng nhập khi EmailConfirmed=false (mặc định của entity).
                sysAdminUser.EmailConfirmed = true;
                await context.Users.AddAsync(sysAdminUser);
                await context.SaveChangesAsync();

                if (sysAdminRole != null)
                {
                    await context.UserRoles.AddAsync(new UserRole(Guid.NewGuid(), sysAdminUser.Id, sysAdminRole.Id));
                    await context.SaveChangesAsync();
                }
            }

            // 4. Seed Tenant Admin Account (không gắn phòng ban ban đầu)
            var tenantAdminEmail = "tenant@acme.com";
            var tenantAdminUser = await context.Users.FirstOrDefaultAsync(u => u.Email == tenantAdminEmail);
            if (tenantAdminUser == null)
            {
                tenantAdminUser = new User(
                    tenantId: acmeTenant.Id,
                    departmentId: null,
                    email: tenantAdminEmail,
                    firstName: "Alice",
                    lastName: "Manager",
                    phoneNumber: "+84 988 765 432"
                );
                tenantAdminUser.EmailConfirmed = true;
                await context.Users.AddAsync(tenantAdminUser);
                await context.SaveChangesAsync();

                if (tenantAdminRole != null)
                {
                    await context.UserRoles.AddAsync(new UserRole(Guid.NewGuid(), tenantAdminUser.Id, tenantAdminRole.Id));
                    await context.SaveChangesAsync();
                }
            }

            // Seed QuotaAllocation cho tenant demo, khớp AcmeSeedQuotaBytes ở trên.
            var tenantAllocationExists = await context.QuotaAllocations
                .AnyAsync(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == acmeTenant.Id
                             && a.StorageProviderId == defaultProvider.Id);
            if (!tenantAllocationExists)
            {
                var tenantAllocId = Guid.NewGuid();
                await context.QuotaAllocations.AddAsync(new QuotaAllocation
                {
                    Id = tenantAllocId,
                    TenantId = acmeTenant.Id,
                    OwnerKind = QuotaOwnerKind.Tenant,
                    OwnerId = acmeTenant.Id,
                    StorageProviderId = defaultProvider.Id,
                    ParentAllocationId = null,
                    RootAllocationId = tenantAllocId,
                    GrantedBytes = AcmeSeedQuotaBytes,
                    AllocatedToChildrenBytes = 0L,
                    UsedBytes = 0L
                });
                await context.SaveChangesAsync();
                // Fix: set RootAllocationId = self after insert (Id was assigned above, so it's fine already)
            }

            logger.LogInformation("Demo StorageProvider, Tenants, Departments, Quotas, and 4 Role accounts seeded successfully.");
        }
    }
}
