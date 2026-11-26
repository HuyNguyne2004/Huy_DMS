using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.AuditLogs.DTOs;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetSystemAuditLogs;

/// <summary>
/// Query dành riêng cho SystemAdmin tra cứu nhật ký kiểm toán toàn hệ thống.
/// Mặc định chỉ hiển thị các sự kiện cấp Platform, Tenant Lifecycle, Storage Providers, Quota và Security.
/// Tự động loại trừ các thao tác file cá nhân vụn vặt của nhân viên (Upload, Download thông thường) để tránh log pollution và bảo vệ quyền riêng tư dữ liệu.
/// </summary>
public record GetSystemAuditLogsQuery : IRequest<Result<PaginatedList<AuditLogDto>>>
{
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? SearchTerm { get; init; }
    public string? Action { get; init; }
    public Guid? TenantId { get; init; }
}

public class GetSystemAuditLogsQueryHandler : IRequestHandler<GetSystemAuditLogsQuery, Result<PaginatedList<AuditLogDto>>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetSystemAuditLogsQueryHandler(IApplicationDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result<PaginatedList<AuditLogDto>>> Handle(GetSystemAuditLogsQuery request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        // Chỉ SystemAdmin có quyền truy cập nhật ký hệ thống
        if (_currentUserService.Role != "SystemAdmin")
        {
            return Result<PaginatedList<AuditLogDto>>.Failure("Chỉ Quản trị viên hệ thống (SystemAdmin) mới có quyền truy cập nhật ký kiểm toán hệ thống.");
        }

        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = Math.Clamp(request.PageSize, 1, 100);

        if ((long)(pageNumber - 1) * pageSize > int.MaxValue || request.SearchTerm?.Length > 1000)
        {
            return Result<PaginatedList<AuditLogDto>>.Failure("Yêu cầu tra cứu không hợp lệ.");
        }

        var query = _context.AuditLogs
            .AsNoTracking()
            .Include(a => a.User)
            .Include(a => a.Tenant)
            .AsSplitQuery()
            .AsQueryable();

        // 1. Lọc theo TenantId nếu SystemAdmin chỉ định cụ thể
        if (request.TenantId.HasValue && request.TenantId.Value != Guid.Empty)
        {
            query = query.Where(a => a.TenantId == request.TenantId.Value);
        }

        // 2. BẢO MẬT & RANH GIỚI HỆ THỐNG (SYSTEM ADMIN SCOPE):
        // a. Loại trừ dứt điểm mọi thao tác tệp tin của người dùng (kể cả tải file, quét virus file, vòng đời file cá nhân).
        //    Thao tác tệp tin nội bộ thuộc về quyền riêng tư của khách hàng và chỉ hiển thị ở Tenant/Department Admin.
        query = query.Where(a =>
            a.EntityName != "FileEntry" &&
            a.Action != "VirusScanFailed" &&
            a.Action != "Upload" &&
            a.Action != "UploadFile" &&
            a.Action != "Download" &&
            a.Action != "DownloadFile" &&
            a.Action != "ReadFile" &&
            a.Action != "FileLifecycle" &&
            !EF.Functions.Like(a.Action, "%Upload%") &&
            !EF.Functions.Like(a.Action, "%Download%") &&
            !EF.Functions.Like(a.Action, "%File%") &&
            !EF.Functions.Like(a.Action, "%Virus%") &&
            !EF.Functions.Like(a.Action, "%Share%") &&
            !EF.Functions.Like(a.Action, "%Handover%"));

        // b. Loại trừ dứt điểm mọi sự kiện cấp phòng ban và nhân sự nội bộ (thuộc thẩm quyền của TenantAdmin / DepartmentAdmin)
        query = query.Where(a => a.DepartmentId == null);
        query = query.Where(a =>
            !EF.Functions.Like(a.Action, "%DEPARTMENT%") &&
            !EF.Functions.Like(a.Action, "%EMPLOYEE%") &&
            !EF.Functions.Like(a.Action, "%MEMBER%") &&
            !EF.Functions.Like(a.Action, "%UserQuota%"));

        // c. Chỉ hiển thị các sự kiện do Quản trị viên hệ thống (SystemAdmin) hoặc tiến trình tự động thực hiện (User == null).
        //    Loại trừ dứt điểm các thao tác do Quản trị viên Doanh nghiệp (TenantAdmin) hoặc Nhân sự (Employee) thực hiện nội bộ.
        query = query.Where(a =>
            a.User == null ||
            a.User.UserRoles.Any(ur => ur.Role.Name == "SystemAdmin") ||
            (a.User.TenantId == null && !a.User.DepartmentId.HasValue &&
             !a.User.UserRoles.Any(ur => ur.Role.Name == "TenantAdmin" || ur.Role.Name == "DepartmentAdmin" || ur.Role.Name == "Employee")));

        // 3. Lọc theo Action nếu có yêu cầu
        if (!string.IsNullOrWhiteSpace(request.Action))
        {
            var act = request.Action.Trim();
            if (!act.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (act.Equals("tenant", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Tenant%"));
                }
                else if (act.Equals("storage", StringComparison.OrdinalIgnoreCase) || act.Equals("provider", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Storage%") || EF.Functions.Like(a.Action, "%Provider%") || EF.Functions.Like(a.Action, "%Migration%"));
                }
                else if (act.Equals("quota", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Quota%"));
                }
                else if (act.Equals("security", StringComparison.OrdinalIgnoreCase) || act.Equals("virus", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Virus%") || EF.Functions.Like(a.Action, "%Scan%") || EF.Functions.Like(a.Action, "%Security%"));
                }
                else
                {
                    query = query.Where(a => a.Action == act || EF.Functions.Like(a.Action, $"%{act}%"));
                }
            }
        }

        // 4. Lọc theo từ khóa tìm kiếm (SearchTerm)
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var searchPattern = "%" + request.SearchTerm.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(a =>
                EF.Functions.Like(a.Action, searchPattern, "\\") ||
                (a.Details != null && EF.Functions.Like(a.Details, searchPattern, "\\")) ||
                (a.Tenant != null && EF.Functions.Like(a.Tenant.Name, searchPattern, "\\")) ||
                (a.User != null && ((a.User.FirstName != null && EF.Functions.Like(a.User.FirstName, searchPattern, "\\")) ||
                                    (a.User.LastName != null && EF.Functions.Like(a.User.LastName, searchPattern, "\\")))) ||
                (a.User != null && EF.Functions.Like(a.User.Email, searchPattern, "\\")) ||
                (a.IpAddress != null && EF.Functions.Like(a.IpAddress, searchPattern, "\\")));
        }

        var totalCount = await query.CountAsync(ct);

        var rawItems = await query
            .OrderByDescending(a => a.CreatedAt)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(a => new
            {
                a.Id,
                Timestamp = a.CreatedAt,
                a.Action,
                UserFirstName = a.User != null ? a.User.FirstName : null,
                UserLastName = a.User != null ? a.User.LastName : null,
                UserEmail = a.User != null ? a.User.Email : null,
                a.IpAddress,
                a.Details,
                a.TenantId,
                TenantName = a.Tenant != null ? a.Tenant.Name : null
            })
            .ToListAsync(ct);

        var items = rawItems.Select(a =>
        {
            var fullName = (!string.IsNullOrWhiteSpace(a.UserFirstName) || !string.IsNullOrWhiteSpace(a.UserLastName))
                ? $"{a.UserFirstName} {a.UserLastName}".Trim()
                : null;

            var actor = !string.IsNullOrEmpty(fullName)
                ? fullName
                : (!string.IsNullOrEmpty(a.UserEmail) ? a.UserEmail : "Hệ thống");

            var status = "SUCCESS";
            if (a.Action.Contains("Failed", StringComparison.OrdinalIgnoreCase) ||
                (a.Details != null && (a.Details.Contains("thất bại", StringComparison.OrdinalIgnoreCase) || a.Details.Contains("fail", StringComparison.OrdinalIgnoreCase))))
            {
                status = "FAILED";
            }
            else if (a.Action.Contains("Warning", StringComparison.OrdinalIgnoreCase) ||
                     (a.Details != null && (a.Details.Contains("cảnh báo", StringComparison.OrdinalIgnoreCase) || a.Details.Contains("warn", StringComparison.OrdinalIgnoreCase))))
            {
                status = "WARNING";
            }

            return new AuditLogDto
            {
                Id = a.Id,
                Timestamp = a.Timestamp,
                Action = a.Action,
                Actor = actor,
                ActorEmail = a.UserEmail,
                IpAddress = a.IpAddress ?? "Unknown",
                Status = status,
                Details = a.Details ?? string.Empty,
                TenantId = a.TenantId,
                TenantName = a.TenantName
            };
        }).ToList();

        var paginatedList = new PaginatedList<AuditLogDto>(items, totalCount, pageNumber, pageSize);
        return Result<PaginatedList<AuditLogDto>>.Success(paginatedList);
    }
}
