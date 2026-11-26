using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.AuditLogs.DTOs;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CleanArchCqrs.Application.Features.AuditLogs.Queries.GetAuditLogs;

[Obsolete("Sử dụng GetSystemAuditLogsQuery, GetTenantAuditLogsQuery, hoặc GetDepartmentAuditLogsQuery theo từng vai trò cụ thể.")]
public record GetAuditLogsQuery : IRequest<Result<PaginatedList<AuditLogDto>>>
{
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? SearchTerm { get; init; }
    public string? Action { get; init; }
    public Guid? TenantId { get; init; }
    public Guid? DepartmentId { get; init; }
    public bool ExcludeFileUploads { get; init; } = false;
}

public class GetAuditLogsQueryHandler : IRequestHandler<GetAuditLogsQuery, Result<PaginatedList<AuditLogDto>>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetAuditLogsQueryHandler(IApplicationDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result<PaginatedList<AuditLogDto>>> Handle(GetAuditLogsQuery request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = Math.Clamp(request.PageSize, 1, 100);

        if ((long)(pageNumber - 1) * pageSize > int.MaxValue || request.SearchTerm?.Length > 1000)
        {
            return Result<PaginatedList<AuditLogDto>>.Failure("Yêu cầu tra cứu không hợp lệ.");
        }

        var callerRole = _currentUserService.Role;
        Guid? effectiveDepartmentId = request.DepartmentId;
        Guid? effectiveTenantId = request.TenantId;

        // BẢO MẬT & PHÂN QUYỀN CHỐNG IDOR/BOLA:
        // Mặc định deny-by-default: chỉ SystemAdmin (toàn hệ thống) và TenantAdmin (toàn tenant) được
        // xem theo DepartmentId/TenantId tự truyền. Mọi role khác (DepartmentAdmin, Manager, Employee,
        // hoặc role mới phát sinh sau này) đều bị ghim cứng vào đúng phòng ban + tenant của chính họ,
        // không được dùng DepartmentId trong request/route để đọc log phòng ban khác (xem review-18-10-2026.md #1).
        if (callerRole == "Employee")
        {
            return Result<PaginatedList<AuditLogDto>>.Failure("Nhân viên không có quyền truy cập nhật ký kiểm toán.");
        }

        if (callerRole == "SystemAdmin")
        {
            // SystemAdmin toàn quyền tra cứu theo request
            effectiveTenantId = request.TenantId;
            effectiveDepartmentId = request.DepartmentId;
        }
        else if (callerRole == "TenantAdmin")
        {
            if (!_currentUserService.TenantId.HasValue || _currentUserService.TenantId.Value == Guid.Empty)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Tài khoản chưa được liên kết với tổ chức/tenant nào.");
            }

            effectiveTenantId = _currentUserService.TenantId.Value;
            effectiveDepartmentId = request.DepartmentId;

            // Nếu TenantAdmin chỉ định DepartmentId, đảm bảo phòng ban thuộc Tenant đó
            if (effectiveDepartmentId.HasValue && effectiveDepartmentId.Value != Guid.Empty)
            {
                var deptBelongsToTenant = await _context.Departments
                    .AnyAsync(d => d.Id == effectiveDepartmentId.Value && d.TenantId == effectiveTenantId.Value, ct);
                if (!deptBelongsToTenant)
                {
                    return Result<PaginatedList<AuditLogDto>>.Failure("Phòng ban không thuộc tổ chức của bạn.");
                }
            }
        }
        else
        {
            // Mọi vai trò cấp phòng ban (DepartmentAdmin, Manager,...): Bắt buộc chỉ được xem trong phạm vi phòng ban của chính mình
            if (!_currentUserService.TenantId.HasValue || _currentUserService.TenantId.Value == Guid.Empty)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Tài khoản chưa được liên kết với tổ chức/tenant nào.");
            }

            effectiveTenantId = _currentUserService.TenantId.Value;

            var callerDeptId = _currentUserService.DepartmentId;
            if (!callerDeptId.HasValue && _currentUserService.UserId.HasValue)
            {
                callerDeptId = await _context.Users
                    .Where(u => u.Id == _currentUserService.UserId.Value)
                    .Select(u => u.DepartmentId)
                    .FirstOrDefaultAsync(ct);
            }

            if (!callerDeptId.HasValue || callerDeptId.Value == Guid.Empty)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Tài khoản chưa được liên kết với phòng ban nào.");
            }

            if (request.DepartmentId.HasValue && request.DepartmentId.Value != callerDeptId.Value)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Bạn không có quyền truy cập nhật ký hoạt động của phòng ban khác.");
            }

            effectiveDepartmentId = callerDeptId.Value;
        }

        var query = _context.AuditLogs
            .AsNoTracking()
            .Include(a => a.User)
                .ThenInclude(u => u!.Department)
            .Include(a => a.Department)
            .Include(a => a.Tenant)
            .AsSplitQuery()
            .AsQueryable();

        if (effectiveTenantId.HasValue && effectiveTenantId.Value != Guid.Empty)
        {
            query = query.Where(a => a.TenantId == effectiveTenantId.Value);
        }

        if (effectiveDepartmentId.HasValue && effectiveDepartmentId.Value != Guid.Empty)
        {
            var deptId = effectiveDepartmentId.Value;
            query = query.Where(a => a.DepartmentId == deptId);
        }

        // Lọc loại trừ hoạt động tải tệp tin (nếu được yêu cầu)
        if (request.ExcludeFileUploads)
        {
            query = query.Where(a => a.Action != "Upload" && !EF.Functions.Like(a.Action, "%Upload%"));
        }

        if (!string.IsNullOrWhiteSpace(request.Action))
        {
            var act = request.Action.Trim();
            if (!act.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (act.Equals("upload", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Upload%"));
                }
                else if (act.Equals("download", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Download%") || EF.Functions.Like(a.Action, "%Read%"));
                }
                else if (act.Equals("delete", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Delete%") || EF.Functions.Like(a.Action, "%Purge%") || EF.Functions.Like(a.Action, "%Lifecycle%"));
                }
                else if (act.Equals("quota", StringComparison.OrdinalIgnoreCase) || act.Equals("quota_change", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Quota%"));
                }
                else if (act.Equals("member", StringComparison.OrdinalIgnoreCase) || act.Equals("member_invited", StringComparison.OrdinalIgnoreCase) || act.Equals("employee", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Employee%") || EF.Functions.Like(a.Action, "%User%"));
                }
                else
                {
                    query = query.Where(a => a.Action == act || EF.Functions.Like(a.Action, $"%{act}%"));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var searchPattern = "%" + request.SearchTerm.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(a => 
                EF.Functions.Like(a.Action, searchPattern, "\\") ||
                (a.Details != null && EF.Functions.Like(a.Details, searchPattern, "\\")) ||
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
                : (!string.IsNullOrEmpty(a.UserEmail) ? a.UserEmail : "System");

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
