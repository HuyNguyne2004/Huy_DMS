namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;

/// <summary>
/// Các kịch bản tiếp nhận khi vô hiệu hóa và bàn giao tài sản số của Nhân viên.
/// </summary>
public enum EmployeeHandoverScenario
{
    /// <summary>
    /// Kịch bản 1: Chỉ định đồng nghiệp trong cùng phòng ban tiếp quản công việc (Quyền Chỉ đọc trên Kho chung).
    /// </summary>
    DesignatedColleague = 1,

    /// <summary>
    /// Kịch bản 2: Bàn giao trực tiếp cho Trưởng phòng quản trị tập trung tại Kho chung phòng ban (Custody).
    /// </summary>
    DepartmentAdminCustody = 2,

    /// <summary>
    /// Kịch bản 3: Mời nhân sự mới qua Gmail (kèm mã kích hoạt 48h) và bàn giao quyền tiếp nhận tài liệu tại Kho chung.
    /// </summary>
    InviteNewEmployee = 3
}

