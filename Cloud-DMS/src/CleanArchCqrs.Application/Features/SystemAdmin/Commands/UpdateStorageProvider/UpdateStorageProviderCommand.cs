using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.UpdateStorageProvider;

public record UpdateStorageProviderCommand(
    Guid Id,
    string? Name,
    string ConfigJson
) : IRequest<StorageProviderDto?>;

public class UpdateStorageProviderCommandHandler : IRequestHandler<UpdateStorageProviderCommand, StorageProviderDto?>
{
    private readonly IApplicationDbContext _context;
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IAesEncryptionService _encryptionService;
    private readonly IStorageMigrationEndpointFactory? _migrationEndpoints;

    public UpdateStorageProviderCommandHandler(
        IApplicationDbContext context,
        IStorageServiceFactory storageServiceFactory,
        IAesEncryptionService encryptionService, IStorageMigrationEndpointFactory? migrationEndpoints = null)
    {
        _context = context;
        _storageServiceFactory = storageServiceFactory;
        _encryptionService = encryptionService;
        _migrationEndpoints = migrationEndpoints;
    }

    public async Task<StorageProviderDto?> Handle(UpdateStorageProviderCommand request, CancellationToken cancellationToken)
    {
        var provider = await _context.StorageProviders
            .FirstOrDefaultAsync(sp => sp.Id == request.Id, cancellationToken);

        if (provider == null)
            return null;

        var migrations = await _context.StorageMigrationJobs.Where(j => (j.Participating || j.State != "Draft" && j.State != "Cancelled" && j.State != "Completed" && j.State != "CompletedPartial")
            && (j.SourceProviderId == request.Id || j.DestinationProviderId == request.Id)).ToListAsync(cancellationToken);

        // 1. Tạo adapter tạm thời từ configJson mới để test kết nối và lấy quota thực
        var adapter = _storageServiceFactory.CreateServiceFromRawConfig(provider.Type, request.ConfigJson);
        using var adapterLease = adapter as IDisposable;
        var quota = await adapter.GetProviderQuotaAsync(cancellationToken);

        // 2. Mã hóa credentials mới bằng AES-256
        var encryptedConfig = _encryptionService.Encrypt(request.ConfigJson);
        if (migrations.Count > 0)
        {
            if (_migrationEndpoints is null) throw new StorageMigrationException("MIGRATION_IN_PROGRESS");
            using var endpoint = _migrationEndpoints.Create(new CleanArchCqrs.Domain.Entities.StorageProvider {
                Id = provider.Id, Type = provider.Type, RootFolderId = provider.RootFolderId, ConfigEncrypted = encryptedConfig });
            var identity = await endpoint.IdentityAsync(cancellationToken);
            foreach (var job in migrations)
            {
                var expected = job.SourceProviderId == provider.Id ? job.SourceIdentity : job.DestinationIdentity;
                if (expected != "" && System.Text.Json.JsonSerializer.Serialize(identity) != expected) throw new StorageMigrationException("CREDENTIAL_IDENTITY_CHANGED");
                if (expected == "" && (job.Participating || job.ProbeKey != "")) throw new StorageMigrationException("MIGRATION_IN_PROGRESS");
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(encryptedConfig)));
                if (job.SourceProviderId == provider.Id) job.SourceConfigHash = hash; else job.DestinationConfigHash = hash;
                job.Revision++;
            }
            _context.AuditLogs.Add(new CleanArchCqrs.Domain.Entities.AuditLog { Action = "StorageMigration.CredentialsRefreshed", EntityName = "StorageProvider", EntityId = provider.Id });
        }

        // 3. Cập nhật thông tin provider
        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            provider.Name = request.Name.Trim();
        }

        provider.ConfigEncrypted = encryptedConfig;
        if (migrations.Count == 0) provider.MigrationReadOnly = false;
        provider.TotalCapacityBytes = quota.TotalCapacityBytes;
        if (migrations.Count == 0) provider.ExternalUsedBytes = ProviderCapacity.ExternalUsedFrom(quota.UsedCapacityBytes, provider.UsedCapacityBytes + provider.MigrationRetainedBytes);
        provider.AccountEmail = quota.AccountEmail ?? provider.AccountEmail;
        provider.Status = "Connected";
        provider.IsActive = true;
        provider.LastSyncAt = DateTime.UtcNow;

        await _context.SaveChangesAsync(cancellationToken);

        return new StorageProviderDto
        {
            Id = provider.Id,
            Name = provider.Name,
            Type = provider.Type,
            TotalCapacityBytes = provider.TotalCapacityBytes,
            UsedCapacityBytes = provider.UsedCapacityBytes,
            AllocatedToTenantsBytes = 0,
            RootFolderId = provider.RootFolderId,
            AccountEmail = provider.AccountEmail,
            IsActive = provider.IsActive,
            Status = provider.Status,
            CreatedAt = provider.CreatedAt,
            LastSyncAt = provider.LastSyncAt,
            TenantsCount = 0
        };
    }
}
