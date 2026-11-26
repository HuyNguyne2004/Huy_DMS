using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Quota.Services;

public enum FolderProvisioningOutcome
{
    /// <summary>Folder (và các folder cha cần thiết) đã sẵn sàng; tài khoản ở trạng thái Ready.</summary>
    Ready,

    /// <summary>
    /// Không cần/chưa thể tạo folder ở thời điểm này (SystemAdmin, Tenant chưa gán provider, DepartmentAdmin
    /// self-setup chưa có phòng ban...). Không phải lỗi, không đổi trạng thái tài khoản.
    /// </summary>
    Skipped,

    /// <summary>Gọi provider lỗi; tài khoản bị đánh dấu ProvisioningState = Failed để worker/admin thử lại.</summary>
    Failed
}

/// <summary>
/// T-34/T-35 (US-08, mục 9, Q-9): dịch vụ DÙNG CHUNG tạo folder vật lý trên Drive/OneDrive cho một tài khoản —
/// gọi từ 3 handler tạo account, <c>SetupDepartmentCommandHandler</c>, worker retry và endpoint retry thủ công.
/// <para>
/// Folder lưu vào đúng entity theo cấp: TenantAdmin → <c>Tenant</c> (<c>{Tenant.Code}</c>, ở thư mục gốc);
/// DepartmentAdmin → <c>Department</c> (<c>{Tenant.Code}-{Department.Code}</c>, trong folder Tenant);
/// Employee → <c>User</c> (<c>{Tenant.Code}-{Department.Code}-{User.Id}</c>, trong folder Department).
/// Folder cha còn thiếu được tạo bổ sung theo chuỗi.
/// </para>
/// <para>
/// Tên folder CHỈ dùng Code/Id bất biến, không dùng Name/FirstName/LastName — nên đổi tên tài khoản/tổ chức
/// KHÔNG cần đồng bộ xuống provider (T-36, Q-9). Xoá tài khoản (soft-delete) giữ nguyên folder (T-36).
/// </para>
/// Không bao giờ ném exception ra ngoài: lỗi provider chỉ đánh dấu <c>User.ProvisioningState = Failed</c>.
/// </summary>
public interface IAccountFolderProvisioningService
{
    Task<FolderProvisioningOutcome> ProvisionAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gọi SAU KHI commit một lần cấp/đổi quota: đảm bảo folder gốc của chủ sở hữu tồn tại trên mọi tài khoản
    /// lưu trữ mà chủ sở hữu đang có phần quota (ví dụ phần tăng thêm vừa lấy từ OneDrive).
    /// <c>User</c> → như <see cref="ProvisionAsync"/>; <c>Department</c> → folder phòng ban;
    /// <c>DepartmentShared</c> → folder kho chung; <c>Tenant</c> → folder Tenant.
    /// Best-effort: không ném exception, lỗi chỉ ghi log (upload sau vẫn tạo bù khi cần).
    /// </summary>
    Task EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind ownerKind, Guid ownerId, CancellationToken cancellationToken = default);
}
