using CleanArchCqrs.Domain.Common;

namespace CleanArchCqrs.Domain.Entities;

/// <summary>
/// Siêu dữ liệu mô tả nội dung tài liệu theo chuẩn DSpace tinh gọn (liên kết 1-1 với FileEntry).
/// </summary>
public class FileMetadata : BaseEntity
{
    /// <summary>
    /// Khóa ngoại liên kết 1-1 tới FileEntry.
    /// </summary>
    public Guid FileEntryId { get; set; }
    public virtual FileEntry FileEntry { get; set; } = null!;

    /// <summary>
    /// Tác giả tài liệu - Tự động trích xuất 100% từ JWT Token (ICurrentUserService).
    /// </summary>
    public string Author { get; set; } = string.Empty;

    /// <summary>
    /// Tiêu đề chính của tài liệu (Bắt buộc, tối đa 255 ký tự).
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Tiêu đề phụ hoặc tên gọi khác (Tùy chọn, tối đa 255 ký tự).
    /// </summary>
    public string? OtherTitle { get; set; }

    /// <summary>
    /// Năm phát hành tài liệu (Bắt buộc, ví dụ: 2026).
    /// </summary>
    public int IssueYear { get; set; }

    /// <summary>
    /// Tháng phát hành (Tùy chọn, 1-12).
    /// </summary>
    public int? IssueMonth { get; set; }

    /// <summary>
    /// Ngày phát hành (Tùy chọn, 1-31).
    /// </summary>
    public int? IssueDay { get; set; }

    /// <summary>
    /// Danh sách từ khóa tìm kiếm (Phân cách bằng dấu phẩy, tối đa 500 ký tự).
    /// </summary>
    public string? Keywords { get; set; }

    /// <summary>
    /// Tóm tắt nội dung tài liệu (Tối đa 4000 ký tự).
    /// </summary>
    public string? Abstract { get; set; }

    /// <summary>
    /// Ghi chú hoặc mô tả bổ sung (Tối đa 2000 ký tự).
    /// </summary>
    public string? Description { get; set; }
}

