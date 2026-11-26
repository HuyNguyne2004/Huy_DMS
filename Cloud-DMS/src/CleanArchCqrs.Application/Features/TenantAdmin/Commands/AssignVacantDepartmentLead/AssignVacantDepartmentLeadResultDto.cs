namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.AssignVacantDepartmentLead;

public class AssignVacantDepartmentLeadResultDto
{
    public Guid DepartmentId { get; set; }
    public string DepartmentName { get; set; } = string.Empty;
    public Guid NewDepartmentAdminId { get; set; }
    public string NewDepartmentAdminName { get; set; } = string.Empty;
    public string NewDepartmentAdminEmail { get; set; } = string.Empty;
    public bool IsInternalPromotion { get; set; }
    public bool IsInvitationEmailSent { get; set; }
    public Guid? TransferredFolderId { get; set; }
    public int TransferredFilesCount { get; set; }
    public long TransferredBytes { get; set; }
    public long NewAdminTotalQuotaBytes { get; set; }
    public long QuotaToNewLeadBytes { get; set; }
    public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
}
