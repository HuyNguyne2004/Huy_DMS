using CleanArchCqrs.Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.DeleteStorageProvider;

public record DeleteStorageProviderCommand(Guid Id) : IRequest<bool>;

public class DeleteStorageProviderCommandHandler : IRequestHandler<DeleteStorageProviderCommand, bool>
{
    private readonly IApplicationDbContext _context;

    public DeleteStorageProviderCommandHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<bool> Handle(DeleteStorageProviderCommand request, CancellationToken cancellationToken)
    {
        var provider = await _context.StorageProviders
            .FirstOrDefaultAsync(sp => sp.Id == request.Id, cancellationToken);

        if (provider == null)
            return false;

        if (await _context.StorageMigrationJobs.AnyAsync(j => j.Participating && (j.SourceProviderId == request.Id || j.DestinationProviderId == request.Id), cancellationToken)
            || await _context.FileContentVersions.IgnoreQueryFilters().AnyAsync(v => v.ProviderId == request.Id, cancellationToken)
            || await _context.QuotaAllocations.IgnoreQueryFilters().AnyAsync(q => q.StorageProviderId == request.Id, cancellationToken))
            throw new StorageMigrationException("PROVIDER_STILL_REFERENCED");

        _context.StorageProviders.Remove(provider);
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
