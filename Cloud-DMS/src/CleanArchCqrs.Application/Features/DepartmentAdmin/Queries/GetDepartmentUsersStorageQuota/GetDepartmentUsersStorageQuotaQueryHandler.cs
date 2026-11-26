using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentUsersStorageQuota;

public class GetDepartmentUsersStorageQuotaQueryHandler : IRequestHandler<GetDepartmentUsersStorageQuotaQuery, Result<DepartmentUsersQuotaSummaryDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IDepartmentAuthority _departmentAuthority;

    public GetDepartmentUsersStorageQuotaQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IDepartmentAuthority departmentAuthority)
    {
        _context = context;
        _currentUserService = currentUserService;
        _departmentAuthority = departmentAuthority;
    }

    public async Task<Result<DepartmentUsersQuotaSummaryDto>> Handle(
        GetDepartmentUsersStorageQuotaQuery request,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        var department = await _context.Departments
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.DepartmentId, ct);

        if (department == null)
        {
            return Result<DepartmentUsersQuotaSummaryDto>.Failure("Không tìm thấy thông tin Phòng ban.");
        }

        try
        {
            await _departmentAuthority.EnsureCanActAsLeadAsync(request.DepartmentId, ct);
        }
        catch (DriveAccessDeniedException ex)
        {
            return Result<DepartmentUsersQuotaSummaryDto>.Failure(ex.Message);
        }

        // Tối ưu LINQ Left Join giữa Users và UserStorageQuotas trong 1 query duy nhất (AsNoTracking)
        // Lấy tất cả thành viên trong phòng ban (kể cả đang hoạt động hoặc chờ kích hoạt) để đảm bảo tổng quota phản ánh chính xác
        var userQuotaList = await (from u in _context.Users.AsNoTracking()
                                   where u.DepartmentId == department.Id
                                   join q in _context.UserStorageQuotas.AsNoTracking()
                                       on u.Id equals q.UserId into qJoin
                                   from quota in qJoin.DefaultIfEmpty()
                                   orderby u.FirstName
                                   select new
                                   {
                                       u.Id,
                                       FullName = u.FirstName + " " + u.LastName,
                                       u.Email,
                                       u.IsActive,
                                       QuotaBytes = quota != null ? quota.QuotaBytes : 0L,
                                       UsedBytes = quota != null ? quota.UsedBytes : 0L
                                   }).ToListAsync(ct);

        var userIds = userQuotaList.Select(u => u.Id).ToList();

        // Đếm số lượng tệp tin hoạt động (chưa bị xóa) của từng nhân viên (AsNoTracking)
        Dictionary<Guid, int> fileCounts = new();
        if (userIds.Count > 0)
        {
            fileCounts = await _context.FileEntries
                .AsNoTracking()
                .Where(f => userIds.Contains(f.OwnerId) && !f.IsDeleted)
                .GroupBy(f => f.OwnerId)
                .Select(g => new { UserId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.UserId, g => g.Count, ct);
        }

        var userDtos = userQuotaList.Select(u => new UserStorageQuotaDto
        {
            UserId = u.Id,
            FullName = u.FullName,
            Email = u.Email,
            DepartmentId = department.Id,
            DepartmentName = department.Name,
            IsActive = u.IsActive,
            QuotaBytes = u.QuotaBytes,
            UsedBytes = u.UsedBytes,
            FileCount = fileCounts.GetValueOrDefault(u.Id, 0)
        }).ToList();

        long totalAllocated = userDtos.Sum(x => x.QuotaBytes);
        long quotaBytes = department.StorageQuotaBytes;
        long usedBytes = department.StorageUsedBytes;
        long availableBytes = Math.Max(0, quotaBytes - usedBytes);
        double usagePercentage = quotaBytes > 0
            ? Math.Round((double)usedBytes / quotaBytes * 100, 2)
            : 0;
        long unallocatedBytes = Math.Max(0, quotaBytes - totalAllocated - department.SharedQuotaBytes);

        var summary = new DepartmentUsersQuotaSummaryDto
        {
            DepartmentId = department.Id,
            DepartmentName = department.Name,
            DepartmentQuotaBytes = quotaBytes,
            DepartmentUsedBytes = usedBytes,
            DepartmentAvailableBytes = availableBytes,
            DepartmentUsagePercentage = usagePercentage,
            TotalAllocatedToUsersBytes = totalAllocated,
            UnallocatedDepartmentQuotaBytes = unallocatedBytes,
            Users = userDtos
        };

        return Result<DepartmentUsersQuotaSummaryDto>.Success(summary);
    }
}
