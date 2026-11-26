using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Quota.Services;

/// <inheritdoc cref="IAccountFolderProvisioningService"/>
public class AccountFolderProvisioningService : IAccountFolderProvisioningService
{
    private readonly IApplicationDbContext _context;
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IExternalFolderService _externalFolderService;
    private readonly ILogger<AccountFolderProvisioningService> _logger;

    public AccountFolderProvisioningService(
        IApplicationDbContext context,
        IStorageServiceFactory storageServiceFactory,
        IExternalFolderService externalFolderService,
        ILogger<AccountFolderProvisioningService> logger)
    {
        _context = context;
        _storageServiceFactory = storageServiceFactory;
        _externalFolderService = externalFolderService;
        _logger = logger;
    }

    // ── Folder naming helpers (retained for backward-compat / tests) ──────────

    /// <summary>Tên folder vật lý cấp Tenant — dùng Code bất biến.</summary>
    public static string TenantFolderName(Tenant tenant) => tenant.Code;

    /// <summary>Tên folder vật lý cấp Department — Code tenant + Code phòng ban.</summary>
    public static string DepartmentFolderName(Tenant tenant, Department department) =>
        $"{tenant.Code}-{department.Code}";

    /// <summary>Tên folder vật lý cấp Employee — Code + User.Id (GUID) bảo đảm không trùng.</summary>
    [Obsolete("Use ExternalFolderService naming ({userId:N}). Drop in T12 cleanup.")]
    public static string UserFolderName(Tenant tenant, Department department, User user) =>
        $"{tenant.Code}-{department.Code}-{user.Id}";

    public async Task<FolderProvisioningOutcome> ProvisionAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        User? user = null;
        try
        {
            user = await _context.Users
                .Include(u => u.UserRoles).ThenInclude(ur => ur.Role)
                .Include(u => u.Tenant)
                .Include(u => u.Department)
                .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

            if (user == null)
            {
                _logger.LogWarning("Folder provisioning skipped: account {UserId} not found.", userId);
                return FolderProvisioningOutcome.Skipped;
            }

            var tenant = user.Tenant;
            if (tenant == null)
                return await SkipAsync(user, "account has no tenant", cancellationToken);

            // Folder được tạo trên đúng tài khoản lưu trữ mà chủ sở hữu THỰC SỰ nhận quota
            // (phần quota của Department/User/Kho chung), không theo phần Tenant cấp sớm nhất.
            // Quota bị chia trên nhiều tài khoản → tạo cây trên mọi tài khoản đó.
            var targets = new List<(StorageProvider Provider, StorageNode Node)>();
            void Add(IEnumerable<StorageProvider> providers, StorageNode node) =>
                targets.AddRange(providers.Select(p => (p, node)));

            switch (QuotaAccountRoles.Resolve(user))
            {
                case QuotaAccountRoles.TenantAdmin:
                    Add(await ProvidersOfAsync(QuotaOwnerKind.Tenant, tenant.Id, cancellationToken),
                        new StorageNode(ExternalFolderNodeKind.Tenant, tenant.Id));
                    break;

                case QuotaAccountRoles.DepartmentAdmin when user.Department != null:
                case QuotaAccountRoles.Employee when user.Department != null:
                {
                    var departmentId = user.Department.Id;
                    var deptProviders = await ProvidersOfAsync(QuotaOwnerKind.Department, departmentId, cancellationToken);
                    Add(deptProviders, new StorageNode(ExternalFolderNodeKind.Department, departmentId));

                    // Chưa có quota riêng → dùng tài khoản của phòng ban để cây vẫn nằm trong folder phòng ban.
                    var personal = await ProvidersOfAsync(QuotaOwnerKind.User, user.Id, cancellationToken);
                    Add(personal.Count > 0 ? personal : deptProviders,
                        StorageNode.DriveRoot(DriveKind.Personal, user.Id));

                    if (QuotaAccountRoles.Resolve(user) == QuotaAccountRoles.DepartmentAdmin)
                    {
                        var shared = await ProvidersOfAsync(QuotaOwnerKind.DepartmentShared, departmentId, cancellationToken);
                        Add(shared.Count > 0 ? shared : deptProviders,
                            StorageNode.DriveRoot(DriveKind.DepartmentShared, departmentId));
                    }
                    break;
                }

                default:
                    // SystemAdmin, DepartmentAdmin without dept, etc.
                    return await SkipAsync(user, "account role does not require folder provisioning at this time", cancellationToken);
            }

            if (targets.Count == 0)
                return await SkipAsync(user, "no active quota allocation for this account or its department", cancellationToken);

            var firstError = await EnsureTargetsAsync(targets, $"account {userId}", cancellationToken);
            if (firstError != null)
                throw new InvalidOperationException("Folder provisioning failed on at least one storage provider.", firstError);

            user.ProvisioningState = UserProvisioningState.Ready;
            await _context.SaveChangesAsync(cancellationToken);
            return FolderProvisioningOutcome.Ready;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Folder provisioning failed for account {UserId}; marked Failed for retry.", userId);
            if (user != null)
            {
                user.ProvisioningState = UserProvisioningState.Failed;
                user.SetUpdatedAt();
                try
                {
                    await _context.SaveChangesAsync(CancellationToken.None);
                }
                catch (Exception saveEx)
                {
                    _logger.LogError(saveEx, "Could not persist Failed provisioning state for account {UserId}.", userId);
                }
            }
            return FolderProvisioningOutcome.Failed;
        }
    }

    public async Task EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind ownerKind, Guid ownerId, CancellationToken cancellationToken = default)
    {
        try
        {
            switch (ownerKind)
            {
                case QuotaOwnerKind.User:
                    await ProvisionAsync(ownerId, cancellationToken);
                    return;

                case QuotaOwnerKind.Tenant:
                    await EnsureOnProvidersAsync(await ProvidersOfAsync(QuotaOwnerKind.Tenant, ownerId, cancellationToken),
                        new StorageNode(ExternalFolderNodeKind.Tenant, ownerId), ownerKind, ownerId, cancellationToken);
                    return;

                case QuotaOwnerKind.Department:
                    await EnsureOnProvidersAsync(await ProvidersOfAsync(QuotaOwnerKind.Department, ownerId, cancellationToken),
                        new StorageNode(ExternalFolderNodeKind.Department, ownerId), ownerKind, ownerId, cancellationToken);
                    return;

                case QuotaOwnerKind.DepartmentShared:
                {
                    var shared = await ProvidersOfAsync(QuotaOwnerKind.DepartmentShared, ownerId, cancellationToken);
                    if (shared.Count == 0)
                        shared = await ProvidersOfAsync(QuotaOwnerKind.Department, ownerId, cancellationToken);
                    await EnsureOnProvidersAsync(shared,
                        StorageNode.DriveRoot(DriveKind.DepartmentShared, ownerId), ownerKind, ownerId, cancellationToken);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Best-effort folder provisioning failed for {OwnerKind} {OwnerId}.", ownerKind, ownerId);
        }
    }

    private async Task EnsureOnProvidersAsync(List<StorageProvider> providers, StorageNode node,
        QuotaOwnerKind ownerKind, Guid ownerId, CancellationToken ct)
    {
        await EnsureTargetsAsync(providers.Select(p => (p, node)).ToList(), $"{ownerKind} {ownerId}", ct);
    }

    /// <summary>
    /// Tạo các folder đích, gom theo tài khoản lưu trữ. Lỗi trên một tài khoản không chặn tài khoản khác
    /// (EnsureFolderAsync idempotent nên retry an toàn). Trả về lỗi đầu tiên, hoặc null nếu tất cả thành công.
    /// </summary>
    private async Task<Exception?> EnsureTargetsAsync(
        List<(StorageProvider Provider, StorageNode Node)> targets, string subject, CancellationToken ct)
    {
        Exception? firstError = null;
        foreach (var group in targets.GroupBy(t => t.Provider.Id))
        {
            var provider = group.First().Provider;
            try
            {
                var storage = _storageServiceFactory.CreateService(provider);
                using var storageLease = storage as IDisposable;
                foreach (var (_, node) in group)
                    await _externalFolderService.EnsureFolderAsync(provider, storage, node, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Folder provisioning failed on storage provider {ProviderId} for {Subject}.",
                    provider.Id, subject);
                // Bỏ dòng ExternalFolder chưa lưu được để lần SaveChanges sau không ghi lại nó.
                foreach (var entry in _context.ChangeTracker.Entries<ExternalFolder>()
                             .Where(e => e.State == EntityState.Added).ToList())
                    entry.State = EntityState.Detached;
                firstError ??= ex;
            }
        }
        return firstError;
    }

    /// <summary>
    /// Các tài khoản lưu trữ đang hoạt động mà chủ sở hữu có phần quota, theo thứ tự "cấp trước dùng trước".
    /// </summary>
    private async Task<List<StorageProvider>> ProvidersOfAsync(QuotaOwnerKind kind, Guid ownerId, CancellationToken ct)
    {
        var allocations = await _context.QuotaAllocations
            .AsNoTracking()
            .Include(a => a.StorageProvider)
            .Where(a => a.OwnerKind == kind && a.OwnerId == ownerId && a.StorageProvider.IsActive)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(ct);

        return allocations
            .Select(a => a.StorageProvider)
            .DistinctBy(p => p.Id)
            .ToList();
    }

    private async Task<FolderProvisioningOutcome> SkipAsync(User user, string reason, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Folder provisioning skipped for account {UserId}: {Reason}.", user.Id, reason);
        if (user.ProvisioningState == UserProvisioningState.Failed)
        {
            user.SetUpdatedAt();
            await _context.SaveChangesAsync(CancellationToken.None);
        }
        return FolderProvisioningOutcome.Skipped;
    }
}
