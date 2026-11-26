namespace CleanArchCqrs.Application.Features.Departments;

public static class DepartmentAuthorityMessages
{
    public const string NotVacant = "Phòng ban đang có Trưởng phòng, Quản trị viên tổ chức không có quyền thao tác.";
    public const string HeldReadOnly = "Tệp của Trưởng phòng cũ chỉ được xem và tải.";
    public const string NoPerUserQuota = "Quản trị viên tổ chức không được xem dung lượng của từng nhân viên.";
}
