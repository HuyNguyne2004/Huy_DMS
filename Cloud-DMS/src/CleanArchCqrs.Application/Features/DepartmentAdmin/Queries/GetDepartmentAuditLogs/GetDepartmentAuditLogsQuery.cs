using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.AuditLogs.DTOs;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentAuditLogs;

/// <summary>
/// Query dành riêng cho Trưởng phòng (DepartmentAdmin / Lead) tra cứu nhật ký hoạt động nội bộ phòng ban.
/// Ghim cứng DepartmentId và TenantId theo phiên đăng nhập để chống IDOR/BOLA (không được đọc log phòng ban khác).
/// Tập trung vào: Mời/thôi việc nhân viên, cấp phát quota cá nhân, chia sẻ tài liệu phòng ban, bàn giao tài liệu.
/// </summary>
public record GetDepartmentAuditLogsQuery : IRequest<Result<PaginatedList<AuditLogDto>>>
{
    public Guid DepartmentId { get; init; }
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 50;
    public string? SearchTerm { get; init; }
    public string? Action { get; init; }
}

public class GetDepartmentAuditLogsQueryHandler : IRequestHandler<GetDepartmentAuditLogsQuery, Result<PaginatedList<AuditLogDto>>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetDepartmentAuditLogsQueryHandler(IApplicationDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result<PaginatedList<AuditLogDto>>> Handle(GetDepartmentAuditLogsQuery request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        var callerRole = _currentUserService.Role;

        // Nhân viên không có quyền truy cập nhật ký phòng ban
        if (callerRole == "Employee")
        {
            return Result<PaginatedList<AuditLogDto>>.Failure("Nhân viên không có quyền truy cập nhật ký kiểm toán.");
        }

        Guid effectiveTenantId;
        Guid effectiveDepartmentId;

        // BẢO MẬT & PHÂN QUYỀN CHỐNG IDOR/BOLA:
        if (callerRole == "SystemAdmin")
        {
            // SystemAdmin tra cứu theo DepartmentId được yêu cầu
            if (request.DepartmentId == Guid.Empty)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Vui lòng chỉ định phòng ban (DepartmentId) cần tra cứu.");
            }
            var targetDept = await _context.Departments
                .AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == request.DepartmentId, ct);
            if (targetDept == null)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Phòng ban không tồn tại.");
            }
            effectiveTenantId = targetDept.TenantId;
            effectiveDepartmentId = targetDept.Id;
        }
        else if (callerRole == "TenantAdmin")
        {
            // TenantAdmin xem log phòng ban thuộc tổ chức của mình
            if (!_currentUserService.TenantId.HasValue || _currentUserService.TenantId.Value == Guid.Empty)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Tài khoản chưa được liên kết với tổ chức/tenant nào.");
            }
            effectiveTenantId = _currentUserService.TenantId.Value;

            if (request.DepartmentId == Guid.Empty)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Vui lòng chỉ định phòng ban cần tra cứu.");
            }

            var deptBelongsToTenant = await _context.Departments
                .AnyAsync(d => d.Id == request.DepartmentId && d.TenantId == effectiveTenantId, ct);
            if (!deptBelongsToTenant)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Phòng ban không thuộc tổ chức của bạn.");
            }
            effectiveDepartmentId = request.DepartmentId;
        }
        else
        {
            // Cấp Trưởng phòng / Quản lý (DepartmentAdmin, Manager,...):
            // BẮT BUỘC chỉ được xem trong phạm vi phòng ban của chính mình.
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

            // Chặn IDOR: Nếu tự ý truyền DepartmentId của phòng ban khác
            if (request.DepartmentId != Guid.Empty && request.DepartmentId != callerDeptId.Value)
            {
                return Result<PaginatedList<AuditLogDto>>.Failure("Bạn không có quyền truy cập nhật ký hoạt động của phòng ban khác.");
            }

            effectiveDepartmentId = callerDeptId.Value;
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
            .AsSplitQuery()
            .Where(a => a.TenantId == effectiveTenantId && a.DepartmentId == effectiveDepartmentId);

        // Lọc theo Action nghiệp vụ cấp phòng ban
        if (!string.IsNullOrWhiteSpace(request.Action))
        {
            var act = request.Action.Trim();
            if (!act.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (act.Equals("quota", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Quota%"));
                }
                else if (act.Equals("member", StringComparison.OrdinalIgnoreCase) || act.Equals("employee", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Employee%") || EF.Functions.Like(a.Action, "%User%") || EF.Functions.Like(a.Action, "%Invitation%"));
                }
                else if (act.Equals("sharing", StringComparison.OrdinalIgnoreCase) || act.Equals("share", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Share%") || EF.Functions.Like(a.Action, "%Handover%"));
                }
                else if (act.Equals("security", StringComparison.OrdinalIgnoreCase) || act.Equals("virus", StringComparison.OrdinalIgnoreCase))
                {
                    query = query.Where(a => EF.Functions.Like(a.Action, "%Virus%") || EF.Functions.Like(a.Action, "%Scan%"));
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
                DepartmentName = a.Department != null ? a.Department.Name : null,
                a.IpAddress,
                a.Details,
                a.TenantId
            })
            .ToListAsync(ct);

        var items = rawItems.Select(a =>
        {
            var fullName = (!string.IsNullOrWhiteSpace(a.UserFirstName) || !string.IsNullOrWhiteSpace(a.UserLastName))
                ? $"{a.UserFirstName} {a.UserLastName}".Trim()
                : null;

            var actor = !string.IsNullOrEmpty(fullName)
                ? fullName
                : (!string.IsNullOrEmpty(a.UserEmail) ? a.UserEmail : "Phòng ban");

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
                TenantId = a.TenantId
            };
        }).ToList();

        var paginatedList = new PaginatedList<AuditLogDto>(items, totalCount, pageNumber, pageSize);
        return Result<PaginatedList<AuditLogDto>>.Success(paginatedList);
    }
}
