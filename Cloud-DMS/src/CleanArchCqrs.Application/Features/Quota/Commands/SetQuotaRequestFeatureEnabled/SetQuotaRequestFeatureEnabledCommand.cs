using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Quota.Commands.SetQuotaRequestFeatureEnabled;

/// <summary>
/// T-45: SystemAdmin bật/tắt feature flag (<see cref="Domain.Entities.Tenant.QuotaRequestFeatureEnabled"/>)
/// cho MỘT tenant. Dùng cho PUT /api/admin/tenants/{tenantId}/quota-request-feature.
/// </summary>
public record SetQuotaRequestFeatureEnabledCommand(Guid TenantId, bool Enabled) : IRequest<Result>;
