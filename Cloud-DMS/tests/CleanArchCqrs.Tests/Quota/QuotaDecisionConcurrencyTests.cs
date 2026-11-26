using System.Collections;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Commands.CancelQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Commands.RejectQuotaRequest;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using static CleanArchCqrs.Tests.Quota.QuotaApprovalTestSeed;

namespace CleanArchCqrs.Tests.Quota;

/// <summary>
/// T-19 "điểm kiểm thử quan trọng nhất": 2 thao tác ĐỒNG THỜI trên cùng một QuotaRequest, mỗi thao tác
/// dùng một DbContext RIÊNG (mô phỏng 2 HTTP request), chạy song song bằng Task.Run + Task.WhenAll.
///
/// Giới hạn provider: EF InMemory không tự sinh giá trị rowversion (MySQL sinh qua timestamp(6)
/// ON UPDATE CURRENT_TIMESTAMP(6)), nên nếu dùng nguyên cấu hình IsRowVersion thì RowVersion luôn null và
/// không bao giờ phát hiện xung đột. <see cref="RowVersionSimulatingDbContext"/> chỉ thay phần SINH GIÁ TRỊ:
/// mỗi lần SaveChanges gán RowVersion mới cho QuotaRequest bị sửa (giống DB). Phần PHÁT HIỆN xung đột vẫn là
/// cơ chế thật của EF/InMemory (so OriginalValue của concurrency token với giá trị đang lưu → ném
/// DbUpdateConcurrencyException). Test tích hợp MySQL thật nằm ở
/// tests/CloudDms.IntegrationTests/Quota/QuotaDecisionConcurrencyIntegrationTests.cs.
///
/// Rào chắn (barrier) trước SaveChanges buộc CẢ HAI thao tác đã đọc request ở trạng thái Pending và qua
/// hết kiểm tra trước khi bất kỳ bên nào ghi — đúng kịch bản race xấu nhất; không có barrier thì bên đến
/// sau thường chỉ thấy Status != Pending (cũng được test riêng ở vòng lặp race tự nhiên).
/// </summary>
public class QuotaDecisionConcurrencyTests
{
    private sealed class RowVersionSimulatingDbContext : AppDbContext
    {
        private readonly SemaphoreSlim _storeLock;
        private readonly Func<Task>? _beforeSave;

        public RowVersionSimulatingDbContext(
            DbContextOptions<AppDbContext> options,
            IDateTimeProvider dateTimeProvider,
            SemaphoreSlim storeLock,
            Func<Task>? beforeSave = null)
            : base(options, dateTimeProvider)
        {
            _storeLock = storeLock;
            _beforeSave = beforeSave;
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            // Giữ RowVersion là concurrency token, nhưng giá trị do SaveChanges bên dưới sinh ra (thay DB).
            modelBuilder.Entity<QuotaRequest>()
                .Property(r => r.RowVersion)
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        }

        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (_beforeSave != null)
            {
                await _beforeSave();
            }

            // InMemory KHÔNG có transaction: khi phát hiện xung đột giữa chừng, các dòng Added (QuotaGrant,
            // QuotaHistory) của bên thua đã bị ghi (đã quan sát thực tế: 2 QuotaGrant). MySQL thì rollback
            // toàn bộ transaction. Để mô phỏng đúng tính nguyên tử đó, kiểm RowVersion của mọi QuotaRequest
            // bị sửa so với giá trị đang lưu NGAY TRONG khoá ghi, trước khi ghi bất kỳ dòng nào (tương
            // đương UPDATE ... WHERE RowVersion = @original ảnh hưởng 0 dòng → rollback).
            await _storeLock.WaitAsync(cancellationToken);
            try
            {
                foreach (var entry in ChangeTracker.Entries<QuotaRequest>().Where(e => e.State == EntityState.Modified))
                {
                    var stored = await entry.GetDatabaseValuesAsync(cancellationToken);
                    var storedVersion = stored?.GetValue<byte[]?>(nameof(QuotaRequest.RowVersion));
                    var originalVersion = entry.OriginalValues.GetValue<byte[]?>(nameof(QuotaRequest.RowVersion));
                    if (stored == null || !StructuralComparisons.StructuralEqualityComparer.Equals(storedVersion, originalVersion))
                    {
                        throw new DbUpdateConcurrencyException("RowVersion của QuotaRequest đã bị thay đổi bởi thao tác khác.");
                    }
                }

                foreach (var entry in ChangeTracker.Entries<QuotaRequest>()
                             .Where(e => e.State is EntityState.Added or EntityState.Modified))
                {
                    entry.Property(r => r.RowVersion).CurrentValue = Guid.NewGuid().ToByteArray();
                }

                return await base.SaveChangesAsync(cancellationToken);
            }
            finally
            {
                _storeLock.Release();
            }
        }
    }

    private sealed class Fixture
    {
        public DbContextOptions<AppDbContext> Options { get; } = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        public IDateTimeProvider Clock { get; } = Mock.Of<IDateTimeProvider>(d => d.UtcNow == DateTime.UtcNow);
        public QuotaApprovalTestSeed Seed { get; } = new();
        public Guid RequestId { get; }

        public Fixture(bool isTemporary = false)
        {
            using var context = NewContext();
            QuotaApprovalTestSeed.Seed(context, Seed);
            RequestId = AddPendingRequest(context, Seed.EmployeeId, Seed.DepartmentAdminId, 4 * GB, isTemporary).Id;
        }

        private readonly SemaphoreSlim _storeLock = new(1, 1);

        public RowVersionSimulatingDbContext NewContext(Func<Task>? beforeSave = null)
            => new(Options, Clock, _storeLock, beforeSave);
    }

    /// <summary>Barrier 2 bên: bên đến trước chờ bên kia cũng tới SaveChanges rồi mới cho cả hai ghi.</summary>
    private static Func<Task> TwoPartyBarrier()
    {
        var arrived = 0;
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return async () =>
        {
            if (Interlocked.Increment(ref arrived) == 2)
            {
                both.TrySetResult();
            }

            await both.Task.WaitAsync(TimeSpan.FromSeconds(10));
        };
    }

    private static ICurrentUserService As(Guid userId)
        => Mock.Of<ICurrentUserService>(c => c.UserId == userId);

    // T-27: handler cần IQuotaNotificationService — test này chỉ kiểm chứng race condition RowVersion,
    // không quan tâm notification, dùng mock rỗng (loose).
    private static IQuotaNotificationService NoopNotification() => new Mock<IQuotaNotificationService>().Object;

    private static async Task<Result> DecideIn(AppDbContext context, Guid actor, Guid requestId, long bytes)
    {
        using (context)
        {
            return await new DecideQuotaRequestCommandHandler(
                    context, As(actor), new QuotaApproverRouting(context), new QuotaSourceResolver(context),
                    NoopNotification(), new QuotaFeatureGate(context, As(actor)), new QuotaAllocationService(context),
                    new Mock<IExternalFolderService>().Object, new Mock<IStorageServiceFactory>().Object,
                    Mock.Of<IQuotaLockMonitor>(),
                    NullLogger<DecideQuotaRequestCommandHandler>.Instance)
                .Handle(new DecideQuotaRequestCommand(requestId, bytes), CancellationToken.None);
        }
    }

    private static async Task<Result> CancelIn(AppDbContext context, Guid actor, Guid requestId)
    {
        using (context)
        {
            return await new CancelQuotaRequestCommandHandler(context, As(actor), new QuotaFeatureGate(context, As(actor)))
                .Handle(new CancelQuotaRequestCommand(requestId), CancellationToken.None);
        }
    }

    private static async Task<Result> RejectIn(AppDbContext context, Guid actor, Guid requestId)
    {
        using (context)
        {
            return await new RejectQuotaRequestCommandHandler(
                    context, As(actor), new QuotaApproverRouting(context), NoopNotification(),
                    new QuotaFeatureGate(context, As(actor)))
                .Handle(new RejectQuotaRequestCommand(requestId, "Không đủ quota"), CancellationToken.None);
        }
    }

    [Fact]
    public async Task TwoConcurrentDecides_SameRequest_TwoIndependentContexts_ExactlyOneWins_T19()
    {
        var f = new Fixture(isTemporary: true);
        var barrier = TwoPartyBarrier();
        var approver = f.Seed.DepartmentAdminId;

        // 2 DbContext độc lập (2 "HTTP request"), cùng người duyệt mở 2 tab, duyệt 2 mức khác nhau.
        var first = Task.Run(() => DecideIn(f.NewContext(barrier), approver, f.RequestId, 4 * GB));
        var second = Task.Run(() => DecideIn(f.NewContext(barrier), approver, f.RequestId, 1 * GB));
        var results = await Task.WhenAll(first, second);

        results.Count(r => r.IsSuccess).Should().Be(1);
        var loser = results.Single(r => r.IsFailure);
        // Barrier đảm bảo cả hai đều đã đọc Pending → bên thua PHẢI đi vào nhánh xung đột RowVersion.
        loser.Error.Should().Be(QuotaRequestMessages.ConcurrencyConflict);

        var winnerBytes = results[0].IsSuccess ? 4 * GB : 1 * GB;
        using var verify = f.NewContext();
        var saved = await verify.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == f.RequestId);
        saved.ApprovedAdditionalBytes.Should().Be(winnerBytes);
        (await EmployeeQuotaBytesAsync(verify, f.Seed.EmployeeId)).Should().Be(EmployeeQuota + winnerBytes,
            "quota của requester chỉ được tăng đúng 1 lần, theo bên thắng");
        (await verify.QuotaGrants.CountAsync(g => g.QuotaRequestId == f.RequestId)).Should().Be(1);
        (await verify.QuotaHistories.CountAsync(h => h.QuotaRequestId == f.RequestId)).Should().Be(1);
    }

    [Fact]
    public async Task ConcurrentDecideAndCancel_SameRequest_TwoIndependentContexts_ExactlyOneWins_T15_T19()
    {
        var f = new Fixture();
        var barrier = TwoPartyBarrier();

        var decide = Task.Run(() => DecideIn(f.NewContext(barrier), f.Seed.DepartmentAdminId, f.RequestId, 2 * GB));
        var cancel = Task.Run(() => CancelIn(f.NewContext(barrier), f.Seed.EmployeeId, f.RequestId));
        var results = await Task.WhenAll(decide, cancel);

        results.Count(r => r.IsSuccess).Should().Be(1);

        using var verify = f.NewContext();
        var saved = await verify.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == f.RequestId);
        var quota = await EmployeeQuotaBytesAsync(verify, f.Seed.EmployeeId);
        if (results[0].IsSuccess)
        {
            saved.Status.Should().Be(QuotaRequestStatus.PartiallyApproved);
            quota.Should().Be(EmployeeQuota + 2 * GB);
            results[1].Error.Should().Contain("đã được xử lý trước");
        }
        else
        {
            saved.Status.Should().Be(QuotaRequestStatus.Cancelled);
            quota.Should().Be(EmployeeQuota, "huỷ thắng thì không được tăng quota");
            results[0].Error.Should().Be(QuotaRequestMessages.ConcurrencyConflict);
        }

        (await verify.QuotaHistories.CountAsync(h => h.QuotaRequestId == f.RequestId)).Should().Be(1);
    }

    [Fact]
    public async Task ConcurrentDecideAndReject_SameRequest_TwoIndependentContexts_ExactlyOneWins_T21()
    {
        var f = new Fixture();
        var barrier = TwoPartyBarrier();
        var approver = f.Seed.DepartmentAdminId;

        var decide = Task.Run(() => DecideIn(f.NewContext(barrier), approver, f.RequestId, 2 * GB));
        var reject = Task.Run(() => RejectIn(f.NewContext(barrier), approver, f.RequestId));
        var results = await Task.WhenAll(decide, reject);

        results.Count(r => r.IsSuccess).Should().Be(1);
        results.Single(r => r.IsFailure).Error.Should().Be(QuotaRequestMessages.ConcurrencyConflict);

        using var verify = f.NewContext();
        var saved = await verify.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == f.RequestId);
        var quota = await EmployeeQuotaBytesAsync(verify, f.Seed.EmployeeId);
        if (results[0].IsSuccess)
        {
            saved.Status.Should().Be(QuotaRequestStatus.PartiallyApproved);
            quota.Should().Be(EmployeeQuota + 2 * GB);
        }
        else
        {
            saved.Status.Should().Be(QuotaRequestStatus.Rejected);
            quota.Should().Be(EmployeeQuota);
        }
    }

    [Fact]
    public async Task NaturalRace_TwoDecides_Repeated_AlwaysExactlyOneWins()
    {
        // Không ép thứ tự: bên thua có thể nhận lỗi RowVersion hoặc "đã được xử lý trước đó" tuỳ lịch
        // chạy thread — cả hai đều là kết quả đúng; bất biến cần giữ là đúng 1 bên thắng, quota tăng 1 lần.
        for (var i = 0; i < 25; i++)
        {
            var f = new Fixture();
            var approver = f.Seed.DepartmentAdminId;

            var results = await Task.WhenAll(
                Task.Run(() => DecideIn(f.NewContext(), approver, f.RequestId, 3 * GB)),
                Task.Run(() => DecideIn(f.NewContext(), approver, f.RequestId, 3 * GB)));

            results.Count(r => r.IsSuccess).Should().Be(1, $"vòng {i}");
            results.Single(r => r.IsFailure).Error.Should()
                .BeOneOf(QuotaRequestMessages.ConcurrencyConflict, QuotaRequestMessages.AlreadyDecided);

            using var verify = f.NewContext();
            (await EmployeeQuotaBytesAsync(verify, f.Seed.EmployeeId)).Should().Be(EmployeeQuota + 3 * GB, $"vòng {i}");
        }
    }
}
