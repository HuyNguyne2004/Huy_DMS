using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.CreateDepartmentAdmin;
using CleanArchCqrs.Domain.Entities;
using CloudDms.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CloudDms.IntegrationTests.Persistence;

/// <summary>
/// Model↔schema drift phát hiện khi chạy `dotnet ef migrations has-pending-model-changes`:
/// migration `20261008080707_AddAuthorizationStateAndDepartmentQuota` đã ALTER COLUMN
/// `UserStorageQuotas.DepartmentId` thành NOT NULL trong MySQL thật, nhưng code hiện tại
/// (`UserStorageQuotaConfiguration.cs` + domain entity `Guid? DepartmentId`) vẫn khai nullable.
/// Luồng Self-Setup của CreateDepartmentAdminCommandHandler tạo UserStorageQuota không gán
/// DepartmentId (để trống chờ Trưởng phòng tự thiết lập) — nếu cột DB thật là NOT NULL, luồng
/// chủ đạo "Admin-First / Self-Setup" của module sẽ lỗi khi chạy thật. Xem review-18-10-2026.md.
/// CHƯA tự sửa migration vì đây là thay đổi DB schema cần Human xác nhận trước (AGENTS.md §7.3).
/// </summary>
[Collection("File ACL")]
public sealed class UserStorageQuotaSelfSetupSchemaTests(MySqlFixture mysql)
{
    private sealed class NoOpEmailService : IEmailService
    {
        public Task SendTenantAdminInvitationAsync(string toEmail, string recipientName, string tenantName, string token, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendDepartmentAdminInvitationAsync(string toEmail, string recipientName, string tenantName, string? departmentName, string token, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendUserActivationEmailAsync(string toEmail, string recipientName, string token, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendQuotaRequestCreatedAsync(string toEmail, string recipientName, string requesterName, long requestedAdditionalBytes, string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendQuotaRequestApprovedAsync(string toEmail, string recipientName, long approvedAdditionalBytes, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendQuotaRequestPartiallyApprovedAsync(string toEmail, string recipientName, long requestedAdditionalBytes, long approvedAdditionalBytes, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendQuotaRequestRejectedAsync(string toEmail, string recipientName, string rejectionReason, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendQuotaRequestAutoCancelledAsync(string toEmail, string recipientName, string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendQuotaGrantExpiredAsync(string toEmail, string recipientName, long expiredBytes, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendQuotaRequestReminderAsync(string toEmail, string recipientName, long requestedAdditionalBytes, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendQuotaRequestEscalatedAsync(string toEmail, string recipientName, long requestedAdditionalBytes, string oldApproverName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendSystemNotificationAsync(string toEmail, string recipientName, string title, string content, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendExpiringFilesWarningAsync(string toEmail, string recipientName, string fileName, DateTimeOffset expiresAt, int daysRemaining, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendFileExpiredPurgedNotificationAsync(string toEmail, string recipientName, string fileName, DateTimeOffset expiresAt, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class PlainTextHasher : IPasswordHasher
    {
        public string Hash(string password) => $"hashed:{password}";
        public bool Verify(string password, string hashedPassword) => hashedPassword == $"hashed:{password}";
    }

    private sealed class NoOpCurrentUserService : ICurrentUserService
    {
        public Guid? UserId => null;
        public Guid? SessionId => null;
        public Guid? TenantId => null;
        public Guid? DepartmentId => null;
        public string? Email => null;
        public string? Role => null;
        public bool IsAuthenticated => false; public IReadOnlySet<string> Roles => new System.Collections.Generic.HashSet<string>(); public IReadOnlySet<string> Permissions => new System.Collections.Generic.HashSet<string>();
    }

    private sealed class NoOpFolderProvisioningService : IAccountFolderProvisioningService
    {
        public Task<FolderProvisioningOutcome> ProvisionAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(FolderProvisioningOutcome.Skipped);

        public Task EnsureQuotaOwnerFoldersAsync(CleanArchCqrs.Domain.Enums.QuotaOwnerKind ownerKind, Guid ownerId,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task SelfSetup_CreatesUserStorageQuotaWithNullDepartmentId_AgainstRealMySql()
    {
        await using var context = mysql.CreateDbContext();
        var tenant = new Tenant(Guid.NewGuid(), "self-setup-schema", Guid.NewGuid().ToString("N"), 50L * 1024 * 1024 * 1024);
        context.Tenants.Add(tenant);

        var role = await context.Roles.FirstOrDefaultAsync(r => r.Name == "DepartmentAdmin");
        if (role is null)
        {
            role = new Role(Guid.NewGuid(), "DepartmentAdmin", "Quản trị viên phòng ban");
            context.Roles.Add(role);
        }
        await context.SaveChangesAsync();

        var handler = new CreateDepartmentAdminCommandHandler(
            context,
            new NoOpEmailService(),
            new NoOpCurrentUserService(),
            new NoOpFolderProvisioningService(),
            Moq.Mock.Of<CleanArchCqrs.Application.Features.Quota.Allocation.IQuotaAllocationService>(), NullLogger<CreateDepartmentAdminCommandHandler>.Instance);
        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenant.Id,
            DepartmentId = null, // Self-Setup: UserStorageQuota sẽ có DepartmentId = null
            Email = $"selfsetup-{Guid.NewGuid():N}@schema.test",
            FirstName = "Self",
            LastName = "Setup"
        };

        // Nếu cột UserStorageQuotas.DepartmentId thật trong MySQL là NOT NULL (như migration đã ALTER),
        // insert này sẽ ném DbUpdateException ("Column 'DepartmentId' cannot be null"). Test này ghi lại
        // sự thật quan sát được — không giả định trước — để làm bằng chứng cho quyết định migration.
        try
        {
            var result = await handler.Handle(command, default);
            Assert.True(result.IsSuccess, $"Self-Setup thất bại (Result.Failure): {result.Error}");
        }
        catch (DbUpdateException ex)
        {
            Assert.Fail(
                $"Self-Setup ném DbUpdateException khi chạy với MySQL thật: {ex.InnerException?.Message ?? ex.Message}. " +
                "Đây là bằng chứng cho drift UserStorageQuotas.DepartmentId NOT NULL vs model nullable " +
                "(xem docs/review-18-10-2026.md, phần phát hiện bổ sung).");
        }
    }
}
