namespace CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartmentDetail;

public sealed record DepartmentMemberDto(
    Guid Id,
    string FullName,
    string Email,
    string? PhoneNumber,
    bool IsActive);

public sealed record DepartmentDetailDto(
    Guid Id,
    string Name,
    string Code,
    string? Description,
    long QuotaBytes,
    long UsedBytes,
    bool IsVacant,
    DepartmentMemberDto? Lead,
    IReadOnlyList<DepartmentMemberDto> Employees,
    bool HasHeldLeadFiles);
