using CleanArchCqrs.Application.Features.Files.DTOs;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;

public record DepartmentStorageSummaryDto(
    Guid DepartmentId,
    string DepartmentName,
    List<FileEntryDto> Files,
    List<DepartmentFolderDto>? Folders = null,
    int TotalCount = 0,
    int PageNumber = 1,
    int PageSize = 20,
    bool HasMore = false,
    // Khong tra ten folder vat ly tren storage (vi du ACMER1-ITR1-shared):
    // UI tung dung chung lam ten node folder gia trong cay tai lieu.
    Guid? CurrentUserId = null
);
