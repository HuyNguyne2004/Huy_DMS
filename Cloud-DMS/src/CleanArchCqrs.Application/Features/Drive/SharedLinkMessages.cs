namespace CleanArchCqrs.Application.Features.Drive;

public static class SharedLinkMessages
{
    public const string AlreadyShared = "Tệp này đã được chia sẻ vào Kho chung.";
    public const string NotOwner = "Chỉ chủ sở hữu mới chia sẻ được tệp này vào Kho chung.";
    public const string InvalidTarget = "Thư mục đích không thuộc Kho chung của phòng bạn.";
    public const string NotShared = "Tệp này chưa được chia sẻ vào Kho chung.";
    public const string CannotUnshare = "Bạn không có quyền gỡ tệp này khỏi Kho chung.";
    public const string TransferLeadNotAllowed = "Không thể đổi phòng cho Trưởng phòng. Hãy cho nghỉ việc hoặc bổ nhiệm người khác trước.";
    public const string TransferSameDepartment = "Nhân viên đã thuộc phòng ban này.";
}
