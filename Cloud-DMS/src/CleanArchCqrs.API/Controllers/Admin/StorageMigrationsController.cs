using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.StorageMigrations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.Admin;

[ApiController]
[Authorize(Policy = "system.manage", Roles = "SystemAdmin")]
[Route("api/admin/storage-migrations")]
public sealed class StorageMigrationsController(IStorageMigrationService service, MigrationOperationGate gate) : ControllerBase
{
    public sealed record CreateRequest(Guid SourceProviderId, Guid DestinationProviderId);
    public sealed record ActionRequest(long Revision);
    [HttpGet("capabilities")] public IActionResult Capabilities() => Ok(service.SupportedPairs);
    [HttpGet] public Task<IActionResult> List(CancellationToken ct, int page = 1) => Read(() => service.ListAsync(ct, page));
    [HttpGet("{id:guid}")] public Task<IActionResult> Get(Guid id, CancellationToken ct) => Read(() => service.GetAsync(id, ct));
    [HttpGet("{id:guid}/items")] public async Task<IActionResult> Items(Guid id, int page = 1, CancellationToken ct = default)
        => await Read(() => service.ItemsAsync(id, page, ct));
    private async Task<IActionResult> Read<T>(Func<Task<T>> query)
    {
        try { return Ok(await query()); }
        catch (StorageMigrationException e) { return e.Message.EndsWith("_NOT_FOUND") ? NotFound(new { detail = e.Message }) : Conflict(new { detail = e.Message }); }
        catch (UnauthorizedAccessException) { return Forbid(); }
    }
    [HttpPost]
    public Task<IActionResult> Create(CreateRequest request, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct)
        => Mutate(token => service.CreateAsync(request.SourceProviderId, request.DestinationProviderId, key ?? Guid.NewGuid().ToString("N"), token), ct);
    [HttpPost("{id:guid}/{action}")]
    public Task<IActionResult> Act(Guid id, string action, ActionRequest request, CancellationToken ct)
        => Mutate(token => service.ActAsync(id, action, request.Revision, token), ct, action is "pause" or "cancel");
    private async Task<IActionResult> Mutate(Func<CancellationToken, Task<StorageMigrationView>> action, CancellationToken ct, bool controlOnly = false)
    {
        try
        {
            // Pause/cancel only publish a CAS-controlled request; current work checkpoints before stopping.
            if (controlOnly) return Accepted(await action(ct));
            await using var lease = await gate.EnterAsync(null, true, ct);
            return Accepted(await action(MigrationOperationGate.Cancellation(lease, ct)));
        }
        catch (StorageMigrationException e) { return Conflict(new { title = "Storage migration", status = 409, detail = e.Message }); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException) { return Conflict(new { detail = "PREFLIGHT_STALE" }); }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException e) when (e.InnerException is MySqlConnector.MySqlException { Number: 1062 })
        { return Conflict(new { detail = "CONCURRENT_MIGRATION_REQUEST" }); }
        catch (UnauthorizedAccessException) { return Forbid(); }
    }
}
