using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <inheritdoc cref="IExternalFolderService"/>
public sealed class ExternalFolderService : IExternalFolderService
{
    private readonly IApplicationDbContext _context;

    public ExternalFolderService(IApplicationDbContext context)
    {
        _context = context;
    }

    /// <inheritdoc/>
    public async Task<string?> FindAsync(Guid storageProviderId, StorageNode node, CancellationToken ct)
    {
        var row = await _context.ExternalFolders
            .AsNoTracking()
            .FirstOrDefaultAsync(f =>
                f.StorageProviderId == storageProviderId &&
                f.NodeKind == node.Kind &&
                f.NodeId == node.Id,
                ct);
        return row?.ExternalFolderId;
    }

    /// <inheritdoc/>
    public async Task<string> EnsureFolderAsync(
        StorageProvider provider,
        IStorageService storage,
        StorageNode node,
        CancellationToken ct)
    {
        // Check cache first
        var existing = await _context.ExternalFolders
            .AsNoTracking()
            .FirstOrDefaultAsync(f =>
                f.StorageProviderId == provider.Id &&
                f.NodeKind == node.Kind &&
                f.NodeId == node.Id,
                ct);
        if (existing != null)
            return existing.ExternalFolderId;

        // Resolve parent physical ID and this node's folder name
        var (parentPhysicalId, folderName, tenantId) = await ResolveParentAndNameAsync(provider, storage, node, ct);

        // Create on provider
        var physicalId = await storage.CreateFolderAsync(folderName, parentPhysicalId, ct);

        // Persist immediately (one row at a time)
        var row = new ExternalFolder
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            StorageProviderId = provider.Id,
            NodeKind = node.Kind,
            NodeId = node.Id,
            ExternalFolderId = physicalId
        };
        _context.ExternalFolders.Add(row);
        await _context.SaveChangesAsync(ct);

        return physicalId;
    }

    // Returns (parentPhysicalId, folderName, tenantId)
    private async Task<(string? parentPhysicalId, string folderName, Guid tenantId)> ResolveParentAndNameAsync(
        StorageProvider provider,
        IStorageService storage,
        StorageNode node,
        CancellationToken ct)
    {
        switch (node.Kind)
        {
            case ExternalFolderNodeKind.Tenant:
            {
                var tenant = await _context.Tenants
                    .AsNoTracking()
                    .FirstOrDefaultAsync(t => t.Id == node.Id, ct)
                    ?? throw new InvalidOperationException($"Tenant {node.Id} not found.");
                // Tenant folder lives directly under provider root
                return (provider.RootFolderId, tenant.Code, tenant.Id);
            }

            case ExternalFolderNodeKind.Department:
            {
                var dept = await _context.Departments
                    .AsNoTracking()
                    .Include(d => d.Tenant)
                    .FirstOrDefaultAsync(d => d.Id == node.Id, ct)
                    ?? throw new InvalidOperationException($"Department {node.Id} not found.");
                var tenant = dept.Tenant;
                var tenantParentId = await EnsureFolderAsync(provider, storage,
                    new StorageNode(ExternalFolderNodeKind.Tenant, tenant.Id), ct);
                return (tenantParentId, $"{tenant.Code}-{dept.Code}", tenant.Id);
            }

            case ExternalFolderNodeKind.UserRoot:
            {
                var user = await _context.Users
                    .AsNoTracking()
                    .Include(u => u.Department).ThenInclude(d => d!.Tenant)
                    .FirstOrDefaultAsync(u => u.Id == node.Id, ct)
                    ?? throw new InvalidOperationException($"User {node.Id} not found.");
                var dept = user.Department
                    ?? throw new InvalidOperationException($"User {node.Id} has no department.");
                var tenant = dept.Tenant;
                var deptParentId = await EnsureFolderAsync(provider, storage,
                    new StorageNode(ExternalFolderNodeKind.Department, dept.Id), ct);
                var deptFolderName = $"{tenant.Code}-{dept.Code}";
                return (deptParentId, $"{deptFolderName}-{node.Id:N}", tenant.Id);
            }

            case ExternalFolderNodeKind.DepartmentSharedRoot:
            {
                var dept = await _context.Departments
                    .AsNoTracking()
                    .Include(d => d.Tenant)
                    .FirstOrDefaultAsync(d => d.Id == node.Id, ct)
                    ?? throw new InvalidOperationException($"Department {node.Id} not found.");
                var tenant = dept.Tenant;
                var deptParentId = await EnsureFolderAsync(provider, storage,
                    new StorageNode(ExternalFolderNodeKind.Department, dept.Id), ct);
                var deptFolderName = $"{tenant.Code}-{dept.Code}";
                return (deptParentId, $"{deptFolderName}-shared", tenant.Id);
            }

            case ExternalFolderNodeKind.Folder:
            {
                var folder = await _context.Folders
                    .AsNoTracking()
                    .FirstOrDefaultAsync(f => f.Id == node.Id, ct)
                    ?? throw new InvalidOperationException($"Folder {node.Id} not found.");

                string parentPhysicalId;
                if (folder.ParentFolderId.HasValue)
                {
                    parentPhysicalId = await EnsureFolderAsync(provider, storage,
                        StorageNode.ForFolder(folder.ParentFolderId.Value), ct);
                }
                else
                {
                    // Drive root
                    var driveRoot = StorageNode.DriveRoot(folder.DriveKind, folder.DriveOwnerId);
                    parentPhysicalId = await EnsureFolderAsync(provider, storage, driveRoot, ct);
                }
                return (parentPhysicalId, folder.Id.ToString("N"), folder.TenantId);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(node), node.Kind, "Unknown node kind.");
        }
    }
}
