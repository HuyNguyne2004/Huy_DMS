namespace CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;

/// <summary>
/// Thông tin hạn mức kho dùng chung của phòng ban.
/// </summary>
public class DepartmentSharedQuotaDto
{
    public Guid DepartmentId { get; set; }
    public string DepartmentName { get; set; } = string.Empty;
    public long SharedQuotaBytes { get; set; }
    public long SharedUsedBytes { get; set; }
    public bool IsUploadLocked { get; set; }
    public long AvailableBytes => Math.Max(0, SharedQuotaBytes - SharedUsedBytes);
    public long UploadableBytes { get; set; }
}
