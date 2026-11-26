using CleanArchCqrs.Application.Common.Behaviors;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Application.Features.UserLifecycle.Services;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace CleanArchCqrs.Application.DependencyInjection;

/// <summary>
/// Extension methods for registering Application layer services.
/// </summary>
public static class ApplicationServiceExtensions
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        var assembly = typeof(ApplicationServiceExtensions).Assembly;

        // MediatR
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        });

        // FluentValidation
        services.AddValidatorsFromAssembly(assembly);

        // Quota request/approve: nguồn cấp quota theo người yêu cầu (spec §4.1, §4.3)
        services.AddScoped<IQuotaSourceResolver, QuotaSourceResolver>();

        // Tạo folder Drive/OneDrive khi tạo account + retry (US-08, T-34/T-35)
        services.AddScoped<IExternalFolderService, ExternalFolderService>();
        services.AddScoped<IAccountFolderProvisioningService, AccountFolderProvisioningService>();

        // Định tuyến người duyệt yêu cầu quota theo cơ cấu tổ chức
        services.AddScoped<IQuotaApproverRouting, QuotaApproverRouting>();
        services.AddScoped<IDepartmentAuthority, DepartmentAuthority>();
        services.AddScoped<IPendingQuotaRequestCanceller, PendingQuotaRequestCanceller>();

        // Phân bổ hạn mức đa tài khoản lưu trữ (Task 3)
        services.AddScoped<IQuotaAllocationService, QuotaAllocationService>();

        // Drive access control (Task 6)
        services.AddScoped<IDriveAccessService, DriveAccessService>();
        services.AddScoped<DriveChildrenReader>();

        // Physical move service (Task 9)
        services.AddScoped<IPhysicalMoveService, PhysicalMoveService>();
        services.AddScoped<IHandoverPhysicalRelocator, HandoverPhysicalRelocator>();

        // Drive trash service (Task 10)
        services.AddScoped<IDriveTrashService, DriveTrashService>();

        // Handover lock guard (Task 8)
        services.AddScoped<IHandoverLockGuard, HandoverLockGuard>();

        // Chuyển quota sang kho lưu trữ khác khi kho hiện tại hết chỗ (Task 10 spec 2.4)
        services.AddScoped<IQuotaRehomeService, QuotaRehomeService>();

        // Quota placement: pick allocation part for upload (Task 7)
        services.AddScoped<IQuotaPlacementService, QuotaPlacementService>();

        // Tính lại bộ đếm tổng hợp sau seed hoặc khi phát hiện lệch
        services.AddScoped<IQuotaAggregateRecalculator, QuotaAggregateRecalculator>();

        // Cảnh báo SystemAdmin khi tài khoản lưu trữ thiếu hoặc đầy dung lượng (Task 8)
        services.AddScoped<IStorageProviderAlertMonitor, StorageProviderAlertMonitor>();

        // Phát hiện khoá/mở khoá upload và gửi thông báo (Task 11)
        services.AddScoped<IQuotaLockMonitor, QuotaLockMonitor>();

        // Tự gỡ liên kết Kho chung khi xoá tệp hoặc thư mục (Task 4)
        services.AddScoped<IDepartmentSharedLinkCleaner, DepartmentSharedLinkCleaner>();

        // Chuyển thật tệp liên kết vào Kho chung khi chủ nghỉ việc (Task 5)
        services.AddScoped<IDepartmentSharedLinkMaterializer, DepartmentSharedLinkMaterializer>();

        // Đổi phòng cho nhân viên kèm bàn giao tệp (Task 6)
        services.AddScoped<IEmployeeDepartmentTransferService, EmployeeDepartmentTransferService>();

        // Application Services
        services.AddScoped<CleanArchCqrs.Application.Common.Interfaces.IQuotaBudgetService, CleanArchCqrs.Application.Common.Services.QuotaBudgetService>();
        services.AddScoped<IInvitationIssuer, InvitationIssuer>();

        return services;
    }
}
