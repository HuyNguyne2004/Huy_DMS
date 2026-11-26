namespace CleanArchCqrs.Application.Users.Queries.GetMe;

public sealed record MeDto(
    Guid UserId,
    string Email,
    string FirstName,
    string LastName,
    string? Role,
    IReadOnlyList<string> Roles,
    Guid? TenantId,
    Guid? DepartmentId,
    IReadOnlyList<string> Permissions);
