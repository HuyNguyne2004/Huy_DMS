using CleanArchCqrs.Application.Common.Utils;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Domain.Enums;
using FluentAssertions;
using Xunit;

namespace CleanArchCqrs.Tests.Quota.Locking;

/// <summary>
/// Task-7: kiểm chứng nội dung thông báo từ QuotaLockMessageBuilder.
/// </summary>
public class QuotaLockMessageBuilderTests
{
    private static LockMessageInput Input(
        LockSubjectKind kind = LockSubjectKind.User,
        LockNoticeReason reason = LockNoticeReason.TotalLocked,
        string subjectName = "Phòng A",
        long quota = 10L * 1024 * 1024 * 1024,   // 10 GB
        long used = 12L * 1024 * 1024 * 1024,    // 12 GB
        string? prefix = null)
        => new(kind, reason, subjectName, quota, used, prefix);

    [Fact]
    public void Locked_Total_ContainsQuotaUsedNeedAndTrashHint()
    {
        var i = Input();
        var (_, content) = QuotaLockMessageBuilder.Locked(i);

        content.Should().Contain(ByteFormatter.Format(i.QuotaBytes), "phải chứa quota");
        content.Should().Contain(ByteFormatter.Format(i.UsedBytes), "phải chứa used");
        content.Should().Contain("xoá hẳn", "phải có gợi ý xoá");
        content.Should().Contain("thùng rác", "phải nhắc thùng rác");
    }

    [Fact]
    public void Locked_UsedEqualsQuota_NeedIsOneByteRoundedUp()
    {
        // UsedBytes == QuotaBytes → N = 1 byte → phải hiển thị "1 B", không phải "0 B"
        var i = new LockMessageInput(LockSubjectKind.User, LockNoticeReason.TotalLocked, "Test", 1024, 1024);
        var (_, content) = QuotaLockMessageBuilder.Locked(i);

        content.Should().Contain("1 B", "cần xoá ít nhất 1 B");
        content.Should().NotContain("0 B", "N không được là 0");
    }

    [Fact]
    public void Locked_ZeroQuota_UsesRevokedWording_NoDeleteHint()
    {
        var i = new LockMessageInput(LockSubjectKind.User, LockNoticeReason.TotalLocked, "Test", QuotaBytes: 0, UsedBytes: 5_000_000);
        var (_, content) = QuotaLockMessageBuilder.Locked(i);

        content.Should().Contain("thu hồi toàn bộ", "phải dùng từ ngữ thu hồi");
        content.Should().NotContain("xoá hẳn", "không được có gợi ý xoá khi quota = 0");
    }

    [Fact]
    public void Locked_WithPrefix_PrefixFirst()
    {
        const string prefix = "[Hệ thống] ";
        var i = Input(prefix: prefix);
        var (_, content) = QuotaLockMessageBuilder.Locked(i);

        content.Should().StartWith(prefix, "nội dung phải bắt đầu bằng prefix");
    }

    [Theory]
    [InlineData(LockSubjectKind.User, "dung lượng cá nhân")]
    [InlineData(LockSubjectKind.DepartmentShared, "Kho chung phòng")]
    [InlineData(LockSubjectKind.Department, "phòng")]
    [InlineData(LockSubjectKind.Tenant, "tổ chức")]
    public void Scope_MatchesTable(LockSubjectKind kind, string expectedScopeFragment)
    {
        var i = new LockMessageInput(kind, LockNoticeReason.TotalLocked, "Tên", QuotaBytes: 1024, UsedBytes: 2048);
        var (title, _) = QuotaLockMessageBuilder.Locked(i);

        title.Should().Contain(expectedScopeFragment, $"tiêu đề phải chứa scope '{expectedScopeFragment}' cho kind={kind}");
    }

    [Fact]
    public void OverAllocated_ListsNames_NoProviderName()
    {
        var names = new List<string> { "Nguyễn Văn A", "Trần Thị B" };
        var (title, content) = QuotaLockMessageBuilder.OverAllocated("Phòng Kỹ thuật", names);

        title.Should().Contain("Phòng Kỹ thuật");
        content.Should().Contain("Nguyễn Văn A");
        content.Should().Contain("Trần Thị B");
        // Không được lộ tên provider (mục 6.6 spec)
        content.Should().NotContainAny("provider", "storage", "tài khoản lưu trữ");
    }
}
