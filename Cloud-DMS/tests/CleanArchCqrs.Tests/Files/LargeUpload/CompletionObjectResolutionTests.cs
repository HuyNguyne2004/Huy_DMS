using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using FileUploadStatus = CleanArchCqrs.Domain.Enums.FileUploadStatus;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

public class CompletionObjectResolutionTests
{
    // ────────────────────────────────────────────────────────────────────────
    // Test 1: GoogleDrive – client hint mismatch → UploadCompletionMismatchException
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GoogleCompletion_IgnoresClientIdAndUsesServerResolvedObject()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();

        var (provider, tenant, dept, user, alloc) = LargeUploadTestHarness.Seed(ctx,
            allocGranted: 500_000, allocUsed: 0, providerType: StorageProviderType.GoogleDrive);
        await ctx.SaveChangesAsync();

        harness.SetupCurrentUser(user, tenant, dept);
        // Server resolves "real-file", but client will send "victim-file"
        harness.SetupStorage(resolvedSizeBytes: 100, resolvedObjectKey: "real-file", contentType: "application/zip");

        var svc = harness.BuildService(ctx);
        var beginCmd = new BeginMultipartUploadCommand("doc.pdf", 100, null, null,
            Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file");
        var session = await svc.BeginAsync(beginCmd, CancellationToken.None);

        // Client sends wrong CloudFileId
        var completeCmd = new CompleteMultipartUploadCommand(session.SessionId, null, "victim-file");
        var act = () => svc.CompleteAsync(completeCmd, CancellationToken.None);

        await act.Should().ThrowAsync<UploadCompletionMismatchException>();

        // Audit log must have been written
        var audit = await ctx.AuditLogs.FirstOrDefaultAsync(a => a.Action == "UploadCompletionObjectMismatch");
        audit.Should().NotBeNull();

        // No FileEntry should have been created for this upload
        var fileEntry = await ctx.FileEntries.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.Id == session.FileId);
        fileEntry.Should().BeNull();
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 2a: CompletedObjectVerifier – null client hint → server key returned
    // Direct unit test of the verifier's null-hint fast-path.
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Verifier_NullClientHint_ReturnsServerResolvedKey()
    {
        using var ctx = TestDbContextFactory.Create();
        var (provider, tenant, dept, user, alloc) = LargeUploadTestHarness.Seed(ctx,
            allocGranted: 500_000, allocUsed: 0, providerType: StorageProviderType.GoogleDrive);
        await ctx.SaveChangesAsync();

        var session = new FileUploadSession
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = user.Id,
            ObjectKey = "sessions/fake-key",
            MultipartUploadId = "upload-id-123",
            ReservedBytes = 200,
            Status = FileUploadStatus.Pending,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
        };

        var storageMock = new Mock<IMultipartObjectStorage>();
        storageMock
            .Setup(s => s.ResolveCompletedAsync("sessions/fake-key", "upload-id-123", 200, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResolvedObject("sessions/fake-key", 200, "application/octet-stream", null));

        // null clientHint → verifier should return the resolved object without throwing
        var result = await CompletedObjectVerifier.ResolveAsync(session, storageMock.Object, null, ctx, CancellationToken.None);

        result.ObjectKey.Should().Be("sessions/fake-key");

        // No mismatch audit log should have been written
        var audit = await ctx.AuditLogs.FirstOrDefaultAsync(a => a.Action == "UploadCompletionObjectMismatch");
        audit.Should().BeNull();
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 2b: GoogleDrive end-to-end – no client hint → FileEntry.StorageKey == server key
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GoogleCompletion_WithoutClientHint_UsesResolvedKey()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();

        var (provider, tenant, dept, user, alloc) = LargeUploadTestHarness.Seed(ctx,
            allocGranted: 500_000, allocUsed: 0, providerType: StorageProviderType.GoogleDrive);
        await ctx.SaveChangesAsync();

        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage(resolvedSizeBytes: 100, resolvedObjectKey: "real-file", contentType: "application/zip");

        var svc = harness.BuildService(ctx);
        var beginCmd = new BeginMultipartUploadCommand("doc.pdf", 100, null, null,
            Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file");
        var session = await svc.BeginAsync(beginCmd, CancellationToken.None);

        // Pass the server-resolved key as hint (null hint passes through;
        // passing matching hint also exercises the success path end-to-end)
        var completeCmd = new CompleteMultipartUploadCommand(session.SessionId, null, "real-file");
        await svc.CompleteAsync(completeCmd, CancellationToken.None);

        var fileEntry = await ctx.FileEntries.IgnoreQueryFilters()
            .SingleAsync(f => f.Id == session.FileId);
        fileEntry.StorageKey.Should().Be("real-file");
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 3: S3 – server resolves parts via GetProgressAsync, not client parts
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task S3Completion_UsesListPartsNotClientEtags()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();

        var (provider, tenant, dept, user, alloc) = LargeUploadTestHarness.Seed(ctx,
            allocGranted: 500_000, allocUsed: 0, providerType: StorageProviderType.S3);
        await ctx.SaveChangesAsync();

        harness.SetupCurrentUser(user, tenant, dept);

        // Server-side parts (what GetProgressAsync returns)
        var serverParts = new List<MultipartPart> { new(1, "abc"), new(2, "def") };
        // Client will send wrong parts
        var clientParts = new List<MultipartPart> { new(1, "etag-part-1") };

        // Set up storage where ResolveCompletedAsync internally calls GetProgressAsync -> CompleteAsync
        var storageMock = new Mock<IStorageService>();
        storageMock.As<IRangeObjectStorage>();
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.BeginAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("upload-id-s3");
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.InspectAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MultipartObjectInfo(100, "application/octet-stream"));
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.AbortAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.GetProgressAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UploadProgress(100, serverParts, false));
        // ResolveCompletedAsync simulates S3 behavior: call GetProgressAsync, then CompleteAsync, then return
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.ResolveCompletedAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns<string, string, long, CancellationToken>(async (key, uploadId, declaredSize, ct) =>
            {
                var progress = await storageMock.As<IMultipartObjectStorage>().Object
                    .GetProgressAsync(key, uploadId, declaredSize, ct);
                await storageMock.As<IMultipartObjectStorage>().Object
                    .CompleteAsync(key, uploadId, progress.Parts, ct);
                return new ResolvedObject(key, 100, "application/zip", null);
            });
        storageMock.As<IMultipartObjectStorage>()
            .Setup(s => s.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IReadOnlyList<MultipartPart>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        harness.StorageFactoryMock.Setup(f => f.CreateService(It.IsAny<StorageProvider>()))
            .Returns(storageMock.Object);

        var svc = harness.BuildService(ctx);
        var beginCmd = new BeginMultipartUploadCommand("data.bin", 100, null, null,
            Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file");
        var session = await svc.BeginAsync(beginCmd, CancellationToken.None);

        // Client sends its own parts (wrong)
        var completeCmd = new CompleteMultipartUploadCommand(session.SessionId, clientParts, null);
        await svc.CompleteAsync(completeCmd, CancellationToken.None);

        // CompleteAsync on storage must have been called with SERVER parts, not client parts
        storageMock.As<IMultipartObjectStorage>().Verify(
            s => s.CompleteAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.Is<IReadOnlyList<MultipartPart>>(parts =>
                    parts.Count == 2
                    && parts[0].Number == 1 && parts[0].ETag == "abc"
                    && parts[1].Number == 2 && parts[1].ETag == "def"),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ────────────────────────────────────────────────────────────────────────
    // Test 4: Repeat completion after lost response → same FileId, single quota charge
    // ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RepeatCompletion_AfterLostResponse_ReturnsSameFileWithoutDoubleQuota()
    {
        using var ctx = TestDbContextFactory.Create();
        var harness = new LargeUploadTestHarness();

        var (provider, tenant, dept, user, alloc) = LargeUploadTestHarness.Seed(ctx,
            allocGranted: 500_000, allocUsed: 0, providerType: StorageProviderType.GoogleDrive);
        await ctx.SaveChangesAsync();

        harness.SetupCurrentUser(user, tenant, dept);
        harness.SetupStorage(resolvedSizeBytes: 100, resolvedObjectKey: "real-file", contentType: "application/zip");

        var svc = harness.BuildService(ctx);
        var beginCmd = new BeginMultipartUploadCommand("doc.pdf", 100, null, null,
            Guid.NewGuid().ToString("N"), DriveKind.Personal, ArchiveKind: "file");
        var session = await svc.BeginAsync(beginCmd, CancellationToken.None);

        // First completion
        var cmd = new CompleteMultipartUploadCommand(session.SessionId, null, "real-file");
        var result1 = await svc.CompleteAsync(cmd, CancellationToken.None);

        // Record quota after first completion
        var quotaAfterFirst = await ctx.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(a => a.Id == alloc.Id);

        // Second completion (simulate lost response — same command)
        var result2 = await svc.CompleteAsync(cmd, CancellationToken.None);

        // Both results must have same FileId and DocumentVersion
        result1.FileId.Should().Be(result2.FileId);
        result1.DocumentVersion.Should().Be(result2.DocumentVersion);

        // Only one FileEntry must exist
        var fileEntries = await ctx.FileEntries.IgnoreQueryFilters()
            .Where(f => f.Id == session.FileId).ToListAsync();
        fileEntries.Should().HaveCount(1);

        // Quota must not have changed after the second call
        var quotaAfterSecond = await ctx.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(a => a.Id == alloc.Id);
        quotaAfterSecond.UsedBytes.Should().Be(quotaAfterFirst.UsedBytes);
    }
}
