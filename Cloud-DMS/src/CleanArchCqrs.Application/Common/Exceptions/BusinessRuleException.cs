namespace CleanArchCqrs.Application.Common.Exceptions;

/// <summary>
/// Lỗi nghiệp vụ có message được viết sẵn để hiển thị an toàn cho người dùng
/// (không chứa chi tiết hạ tầng/provider nội bộ). Middleware trả thẳng
/// message này ra client thay vì thông báo chung.
/// </summary>
public sealed class BusinessRuleException : Exception
{
    public BusinessRuleException(string message) : base(message)
    {
    }
}
