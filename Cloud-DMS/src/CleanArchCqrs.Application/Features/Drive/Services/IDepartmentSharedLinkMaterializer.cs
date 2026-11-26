namespace CleanArchCqrs.Application.Features.Drive.Services;

public interface IDepartmentSharedLinkMaterializer
{
    /// <summary>
    /// Converts all DepartmentSharedLinks owned by ownerUserId into real DepartmentShared files.
    /// Does NOT call SaveChanges.
    /// </summary>
    Task<LinkMaterializeResult> MaterializeAsync(Guid ownerUserId, CancellationToken ct);
}

public sealed record LinkMaterializeResult(IReadOnlyList<Guid> FileIds, long Bytes);

/// <summary>No-op implementation used as a fallback when no materializer is injected (e.g. legacy test constructors).</summary>
internal sealed class NullDepartmentSharedLinkMaterializer : IDepartmentSharedLinkMaterializer
{
    public static readonly NullDepartmentSharedLinkMaterializer Instance = new();
    public Task<LinkMaterializeResult> MaterializeAsync(Guid ownerUserId, CancellationToken ct) =>
        Task.FromResult(new LinkMaterializeResult(Array.Empty<Guid>(), 0L));
}
