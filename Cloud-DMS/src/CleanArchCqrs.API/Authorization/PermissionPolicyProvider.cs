using CleanArchCqrs.API.Authentication;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace CleanArchCqrs.API.Authorization
{
    public sealed class PermissionPolicyProvider : DefaultAuthorizationPolicyProvider
    {
        public PermissionPolicyProvider(IOptions<AuthorizationOptions> options) : base(options)
        {
        }

        public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
        {
            var existing = await base.GetPolicyAsync(policyName);
            if (existing != null) return existing;

            return new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireAssertion(ctx =>
                {
                    // M5: reject if any security scope is currently being updated
                    if (ctx.Resource is HttpContext httpContext
                        && httpContext.Items[KongTokenAuthenticationHandler.SnapshotItem]
                            is AccessEvaluationInput snapshot
                        && snapshot.Scopes.Any(s => s.IsUpdating))
                    {
                        throw new SecurityUnavailableException();
                    }

                    return ctx.User.HasClaim("permission", policyName);
                })
                .Build();
        }
    }
}
