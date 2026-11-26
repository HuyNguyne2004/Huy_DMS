using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Commands.CreateQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Quota;

public class CreateQuotaRequestCommandTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();
    private readonly Mock<IQuotaNotificationService> _quotaNotificationServiceMock = new();

    private (Infrastructure.Persistence.AppDbContext Context, QuotaApprovalTestSeed Seed) CreateSeeded()
    {
        var context = TestDbContextFactory.Create();
        var seed = new QuotaApprovalTestSeed();
        QuotaApprovalTestSeed.Seed(context, seed);
        _currentUserServiceMock.Setup(x => x.UserId).Returns(seed.EmployeeId);
        return (context, seed);
    }

    private CreateQuotaRequestCommandHandler CreateHandler(Infrastructure.Persistence.AppDbContext context)
        => new(context, _currentUserServiceMock.Object, _quotaNotificationServiceMock.Object,
            new QuotaFeatureGate(context, _currentUserServiceMock.Object),
            new QuotaApproverRouting(context), new QuotaSourceResolver(context),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CreateQuotaRequestCommandHandler>.Instance);

    private static CreateQuotaRequestCommand ValidCommand() => new(
        RequestedAdditionalBytes: 1L * 1024 * 1024 * 1024,
        IsTemporary: false,
        ExpiresAt: null,
        Reason: "Cần thêm dung lượng để lưu báo cáo quý.");

    [Fact]
    public async Task Handle_PendingRequestOfSameTypeExists_ReturnsFailure_BR01()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        QuotaApprovalTestSeed.AddPendingRequest(context, seed.EmployeeId, seed.DepartmentAdminId, 1);

        var result = await CreateHandler(context).Handle(ValidCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("đang chờ duyệt");
    }

    [Theory]
    [InlineData(QuotaRequestStatus.Cancelled)]
    [InlineData(QuotaRequestStatus.Approved)]
    [InlineData(QuotaRequestStatus.Rejected)]
    [InlineData(QuotaRequestStatus.PartiallyApproved)]
    public async Task Handle_PreviousRequestAlreadyResolved_AllowsNewRequest_BR01_T16(QuotaRequestStatus previousStatus)
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        context.QuotaRequests.Add(new Domain.Entities.QuotaRequest
        {
            Id = Guid.NewGuid(),
            RequesterId = seed.EmployeeId,
            ApproverId = seed.DepartmentAdminId,
            QuotaType = "Storage",
            CurrentQuotaBytes = 1,
            RequestedAdditionalBytes = 1,
            Reason = "Request cũ đã xử lý xong",
            Status = previousStatus,
            DecidedAt = DateTime.UtcNow,
            DecidedByUserId = seed.DepartmentAdminId
        });
        await context.SaveChangesAsync();

        var result = await CreateHandler(context).Handle(ValidCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_SystemAdminRequester_ReturnsFailure_T14()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        _currentUserServiceMock.Setup(x => x.UserId).Returns(seed.SystemAdminId);

        var result = await CreateHandler(context).Handle(ValidCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Contain("không có cấp trên");
    }

    [Fact]
    public async Task Employee_created_by_tenant_admin_routes_to_department_admin()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        // Tái hiện bug gốc: tài khoản do TenantAdmin tạo, nhưng cấp trên trực tiếp là DepartmentAdmin.
        (await context.Users.FindAsync(seed.EmployeeId))!.CreatedByUserId = seed.TenantAdminId;
        await context.SaveChangesAsync();

        var result = await CreateHandler(context).Handle(ValidCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.ApproverId.Should().Be(seed.DepartmentAdminId);
        result.Value.RequesterId.Should().Be(seed.EmployeeId);
        result.Value.Status.Should().Be(QuotaRequestStatus.Pending);

        var saved = await context.QuotaRequests.SingleAsync(r => r.RequesterId == seed.EmployeeId);
        saved.ApproverId.Should().Be(seed.DepartmentAdminId);
        saved.CurrentQuotaBytes.Should().Be(QuotaApprovalTestSeed.EmployeeQuota);

        var history = await context.QuotaHistories.SingleAsync(h => h.QuotaRequestId == saved.Id);
        history.EventType.Should().Be(QuotaHistoryEventType.Created);
    }

    [Fact]
    public async Task Employee_in_vacant_department_routes_to_tenant_admin_and_notifies_tenant_admin()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        (await context.Users.FindAsync(seed.DepartmentAdminId))!.IsActive = false;
        await context.SaveChangesAsync();

        var result = await CreateHandler(context).Handle(ValidCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.ApproverId.Should().Be(seed.TenantAdminId);
        _quotaNotificationServiceMock.Verify(
            s => s.NotifyQuotaRequestCreatedAsync(
                It.Is<Domain.Entities.QuotaRequest>(r => r.RequesterId == seed.EmployeeId),
                It.Is<User>(u => u.Id == seed.TenantAdminId),
                It.Is<User>(u => u.Id == seed.EmployeeId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Department_less_employee_is_blocked()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        var id = QuotaApprovalTestSeed.AddAccount(context, seed.TenantId, null, QuotaAccountRoles.Employee);
        _currentUserServiceMock.Setup(x => x.UserId).Returns(id);

        var result = await CreateHandler(context).Handle(ValidCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be("Tài khoản của bạn chưa thuộc phòng ban nào nên chưa thể gửi yêu cầu tăng quota.");
        context.QuotaRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Department_admin_snapshot_uses_department_quota()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;
        _currentUserServiceMock.Setup(x => x.UserId).Returns(seed.DepartmentAdminId);

        var result = await CreateHandler(context).Handle(ValidCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.ApproverId.Should().Be(seed.TenantAdminId);
        var saved = await context.QuotaRequests.SingleAsync(r => r.RequesterId == seed.DepartmentAdminId);
        saved.CurrentQuotaBytes.Should().Be(QuotaApprovalTestSeed.DepartmentQuota);
    }

    // --- T-27: gọi notification sau khi tạo request thành công ---

    [Fact]
    public async Task Handle_ValidRequest_CallsNotifyQuotaRequestCreated_T27()
    {
        var (context, seed) = CreateSeeded();
        using var _ = context;

        var result = await CreateHandler(context).Handle(ValidCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _quotaNotificationServiceMock.Verify(
            s => s.NotifyQuotaRequestCreatedAsync(
                It.Is<Domain.Entities.QuotaRequest>(r => r.RequesterId == seed.EmployeeId),
                It.Is<User>(u => u.Id == seed.DepartmentAdminId),
                It.Is<User>(u => u.Id == seed.EmployeeId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Ghi chú thiết kế T-27: hợp đồng "lỗi email không được ném ra ngoài" thuộc về
    // IQuotaNotificationService (catch nội bộ quanh IEmailService) — đã kiểm chứng ở
    // QuotaNotificationServiceTests (NotifyQuotaRequestCreatedAsync_EmailThrows_DoesNotPropagate...).
    // Handler ở đây gọi thẳng IQuotaNotificationService (không bọc try/catch riêng) vì theo đúng hợp đồng
    // đó, service không bao giờ throw do lỗi email.

    // --- Validator tests ---

    [Fact]
    public void Validator_RequestedAdditionalBytesExceedsMax_ReturnsError_BR02()
    {
        var validator = new CreateQuotaRequestCommandValidator();
        var command = new CreateQuotaRequestCommand(
            RequestedAdditionalBytes: QuotaRequestConstants.MaxRequestedAdditionalBytes + 1,
            IsTemporary: false,
            ExpiresAt: null,
            Reason: "Vượt quá giới hạn");

        var result = validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == nameof(CreateQuotaRequestCommand.RequestedAdditionalBytes));
    }

    [Fact]
    public void Validator_TemporaryRequestExceedsMaxDuration_ReturnsError_BR03()
    {
        var validator = new CreateQuotaRequestCommandValidator();
        var command = new CreateQuotaRequestCommand(
            RequestedAdditionalBytes: 1024,
            IsTemporary: true,
            ExpiresAt: DateTime.UtcNow.AddDays(QuotaRequestConstants.MaxTemporaryDurationDays + 5),
            Reason: "Tạm thời quá dài");

        var result = validator.Validate(command);

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validator_PermanentRequestWithExpiresAt_ReturnsError_BR03()
    {
        var validator = new CreateQuotaRequestCommandValidator();
        var command = new CreateQuotaRequestCommand(
            RequestedAdditionalBytes: 1024,
            IsTemporary: false,
            ExpiresAt: DateTime.UtcNow.AddDays(10),
            Reason: "Vĩnh viễn nhưng vẫn có ExpiresAt");

        var result = validator.Validate(command);

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validator_EmptyReason_ReturnsError_BR04()
    {
        var validator = new CreateQuotaRequestCommandValidator();
        var command = new CreateQuotaRequestCommand(
            RequestedAdditionalBytes: 1024,
            IsTemporary: false,
            ExpiresAt: null,
            Reason: string.Empty);

        var result = validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == nameof(CreateQuotaRequestCommand.Reason));
    }

    [Fact]
    public void Validator_ValidTemporaryRequest_WithinMaxDuration_IsValid()
    {
        var validator = new CreateQuotaRequestCommandValidator();
        var command = new CreateQuotaRequestCommand(
            RequestedAdditionalBytes: 1024,
            IsTemporary: true,
            ExpiresAt: DateTime.UtcNow.AddDays(QuotaRequestConstants.MaxTemporaryDurationDays - 1),
            Reason: "Hợp lệ");

        var result = validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    // --- Test case biên: so sánh phải theo NGÀY LỊCH (calendar date) tại Asia/Saigon, không phải
    // hiệu số giờ tuyệt đối. Nếu code tính nhầm theo UTC/absolute-hours, các case dưới sẽ sai kết quả
    // ở gần biên 90/91 ngày khi "now" không rơi đúng vào đầu ngày.

    private static readonly TimeZoneInfo SaigonTz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    private static DateTime BuildExpiresAtUtc(int daysFromTodaySaigon, int hour, int minute)
    {
        var nowSaigon = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, SaigonTz);
        var targetDateSaigon = DateOnly.FromDateTime(nowSaigon).AddDays(daysFromTodaySaigon);
        var targetLocal = targetDateSaigon.ToDateTime(new TimeOnly(hour, minute));
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(targetLocal, DateTimeKind.Unspecified), SaigonTz);
    }

    [Fact]
    public void Validator_TemporaryRequest_ExactlyMaxDuration_ByCalendarDate_IsValid_BR03_Boundary()
    {
        // ExpiresAt rơi đúng ngày lịch thứ 90 (giờ Saigon), cuối ngày (23:30) — phải HỢP LỆ.
        // Nếu tính nhầm theo hiệu số giờ tuyệt đối (đã bị reviewer chỉ ra là sai), tuỳ thời điểm chạy
        // test case này có thể bị tính sai thành > 90 ngày (vì 23:30 ngày 90 có thể cách "now" hơn
        // 90*24 giờ một chút) — test này phải luôn PASS với cách tính đúng theo ngày lịch.
        var validator = new CreateQuotaRequestCommandValidator();
        var command = new CreateQuotaRequestCommand(
            RequestedAdditionalBytes: 1024,
            IsTemporary: true,
            ExpiresAt: BuildExpiresAtUtc(QuotaRequestConstants.MaxTemporaryDurationDays, hour: 23, minute: 30),
            Reason: "Biên đúng 90 ngày lịch, gần nửa đêm");

        var result = validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validator_TemporaryRequest_OneDayOverMaxDuration_ByCalendarDate_IsInvalid_BR03_Boundary()
    {
        // ExpiresAt rơi vào ngày lịch thứ 91 (giờ Saigon), ngay đầu ngày (00:30) — phải KHÔNG hợp lệ,
        // dù hiệu số giờ tuyệt đối so với "now" có thể CHƯA đủ 91*24 giờ (ví dụ nếu "now" là buổi tối).
        // Đây chính là trường hợp biên mà cách tính theo hiệu số giờ tuyệt đối sẽ tính SAI (cho qua),
        // còn cách tính theo ngày lịch Asia/Saigon tính ĐÚNG (chặn lại).
        var validator = new CreateQuotaRequestCommandValidator();
        var command = new CreateQuotaRequestCommand(
            RequestedAdditionalBytes: 1024,
            IsTemporary: true,
            ExpiresAt: BuildExpiresAtUtc(QuotaRequestConstants.MaxTemporaryDurationDays + 1, hour: 0, minute: 30),
            Reason: "Biên 91 ngày lịch, ngay đầu ngày");

        var result = validator.Validate(command);

        result.IsValid.Should().BeFalse();
    }

    // --- Final review M-7: ExpiresAt có offset (model binding → Kind Local) phải được CONVERT sang UTC,
    // không chỉ đổi nhãn Kind (SpecifyKind) khiến lệch giờ thật bằng đúng offset máy chủ.

    [Fact]
    public void NormalizeToUtc_LocalKind_ConvertsValue_UnspecifiedKeepsUtcConvention_FinalReviewM7()
    {
        var withOffset = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.FromHours(7));
        var local = withOffset.LocalDateTime; // Kind = Local (giờ máy chạy test)

        QuotaRequestConstants.NormalizeToUtc(local).Should().Be(withOffset.UtcDateTime);
        QuotaRequestConstants.NormalizeToUtc(local).Kind.Should().Be(DateTimeKind.Utc);

        var unspecified = new DateTime(2026, 11, 1, 2, 0, 0, DateTimeKind.Unspecified);
        QuotaRequestConstants.NormalizeToUtc(unspecified).Should().Be(new DateTime(2026, 11, 1, 2, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void Validator_TemporaryRequest_PastExpiresAtWithLocalKind_IsInvalid_FinalReviewM7()
    {
        // 30 phút TRƯỚC (giá trị thật), biểu diễn dưới dạng Kind Local. Nếu ép SpecifyKind(Utc) trên máy có
        // offset dương (vd +07:00) thì bị hiểu nhầm thành tương lai và lọt validator.
        var pastLocal = DateTime.UtcNow.AddMinutes(-30).ToLocalTime();
        var validator = new CreateQuotaRequestCommandValidator();
        var command = new CreateQuotaRequestCommand(
            RequestedAdditionalBytes: 1024,
            IsTemporary: true,
            ExpiresAt: pastLocal,
            Reason: "Hết hạn trong quá khứ (Local kind)");

        validator.Validate(command).IsValid.Should().BeFalse();
    }
}
