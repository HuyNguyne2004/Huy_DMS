using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.AuditLogs.DTOs;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetTenantAuditLogs;

/// <summary>
/// Query dành riêng cho TenantAdmin tra cứu nhật ký kiểm toán trong phạm vi Doanh nghiệp (Tenant).
/// Tự động ghim cứng TenantId theo phiên đăng nhập để chống IDOR/BOLA.
/// Tập trung vào: Cơ cấu phòng ban, bổ nhiệm/offboard Trưởng phòng, Quota cấp phòng ban, và chính sách tổ chức.
/// </summary>
public record GetTenantAuditLogsQuery : IRequest<Result<PaginatedList<AuditLogDto>>>
{
    public Guid TenantId { get; init; }
    public Guid? DepartmentId { get; init; }
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? SearchTerm { get; init; }
    public string? Action { get; init; }
    public bool ExcludeFileUploads { get; init; } = true;
}

public class GetTenantAuditLogsQueryHandler : IRequestHandler<GetTenantAuditLogsQuery, Result<PaginatedList<AuditLogDto>>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetTenantAuditLogsQueryHandler(IApplicationDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result<PaginatedList<AuditLogDto>>> Handle(GetTenantAuditLogsQuery request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        var callerRole = _currentUserService.Role;

        // Nhân viên không được xem log doanh nghiệp
        if (callerRole == "Employee")
        {
            return Result<PaginatedList<AuditLogDto>>.Failure("Nhân viên không có quyền truy cập nhật ký kiểm toán tổ chức.");
        }

        // BẢO MẬT & PHÂN QUYỀN CHỐNG IDOR / BOLA ĐA KHÁCH THUÊ:
        Guid effectiveTenantId;
        if (callerRole == "SystemAdmin")
        {
            // SystemAdmin được phép hỗ trợ tra cứu theo TenantId cụ thể
            if (request.TenantId == Guid.Empty)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Vui lòng chỉ định tổ chức (TenantId) cần tra cứu.");
            }
            effectiveTenantId = request.TenantId;
        }
        else
        {
            // TenantAdmin hoặc các vai trò nội bộ: BẮT BUỘC chỉ được xem đúng Tenant của chính mình
            if (!_currentUserService.TenantId.HasValue || _currentUserService.TenantId.Value == Guid.Empty)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Tài khoản chưa được liên kết với tổ chức/tenant nào.");
            }

            // Ngăn chặn IDOR nếu user cố tình truyền TenantId của doanh nghiệp khác trong route/query
            if (request.TenantId != Guid.Empty && request.TenantId != _currentUserService.TenantId.Value)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Bạn không có quyền truy cập nhật ký của tổ chức khác.");
            }

            effectiveTenantId = _currentUserService.TenantId.Value;
        }

        // Nếu lọc theo DepartmentId, xác thực phòng ban phải thuộc Tenant này
        Guid? effectiveDepartmentId = null;
        if (request.DepartmentId.HasValue && request.DepartmentId.Value != Guid.Empty)
        {
            var deptBelongsToTenant = await _context.Departments
                .AnyAsync(d => d.Id == request.DepartmentId.Value && d.TenantId == effectiveTenantId, ct);
            if (!deptBelongsToTenant)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Phòng ban không thuộc tổ chức của bạn.");
            }
            effectiveDepartmentId = request.DepartmentId.Value;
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
            .Include(a => a.Department)
            .Include(a => a.Tenant)
            .AsSplitQuery()
            .Where(a => a.TenantId == effectiveTenantId);

        if (effectiveDepartmentId.HasValue)
        {
            query = query.Where(a => a.DepartmentId == effectiveDepartmentId.Value);
        }

        // Mặc định loại trừ các sự kiện tải file cá nhân (trừ sự cố mã độc / VirusScanFailed)
        if (request.ExcludeFileUploads)
        {
            query = query.Where(a => 
                a.Action == "VirusScanFailed" ||
                (a.Action != "Upload" && 
                 a.Action != "UploadFile" && 
                 !EF.Functions.Like(a.Action, "%Upload%")));
        }

        // Lọc theo Action nghiệp vụ cấp Tenant
        if (!string.IsNullOrWhiteSpace(request.Action))
        {
            var act = request.Action.Trim();
            if (!act.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (act.Equals("quota", StringComparison.OrdinalIgnoreCase) || act.Equals("quota_change", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Quota%"));
                }
                else if (act.Equals("department", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Department%"));
                }
                else if (act.Equals("lead", StringComparison.OrdinalIgnoreCase) || act.Equals("admin", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%DepartmentAdmin%") || EF.Functions.Like(a.Action, "%DepartmentLead%") || EF.Functions.Like(a.Action, "%Offboard%"));
                }
                else if (act.Equals("security", StringComparison.OrdinalIgnoreCase) || act.Equals("virus", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Virus%") || EF.Functions.Like(a.Action, "%Scan%") || EF.Functions.Like(a.Action, "%Policy%"));
                }
                else
                {
                    query = query.Where(a => a.Action == act || EF.Functions.Like(a.Action, $"%{act}%"));
                }
            }
        }

        // Tìm kiếm theo từ khóa
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var searchPattern = "%" + request.SearchTerm.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(a =>
                EF.Functions.Like(a.Action, searchPattern, "\\") ||
                (a.Details != null && EF.Functions.Like(a.Details, searchPattern, "\\")) ||
                (a.Department != null && EF.Functions.Like(a.Department.Name, searchPattern, "\\")) ||
                (a.User != null && ((a.User.FirstName != null && EF.Functions.Like(a.User.FirstName, searchPattern, "\\")) ||
                                    (a.User.LastName != null && EF.Functions.Like(a.User.LastName, searchPattern, "\\")))) ||
                (a.User != null && EF.Functions.Like(a.User.Email, searchPattern, "\\")));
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
                DepartmentId = a.DepartmentId ?? (a.User != null ? a.User.DepartmentId : null),
                DepartmentName = a.Department != null ? a.Department.Name : ((a.User != null && a.User.Department != null) ? a.User.Department.Name : null),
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
                : (!string.IsNullOrEmpty(a.UserEmail) ? a.UserEmail : "Tổ chức");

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
                DepartmentId = a.DepartmentId,
                DepartmentName = a.DepartmentName,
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
