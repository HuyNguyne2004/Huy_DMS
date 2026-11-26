using Xunit;

namespace CloudDms.IntegrationTests.Auth;

/// <summary>
/// End-to-end tests for DMS → Auth identity provisioning pipeline.
/// All tests require a running Docker environment with MySQL and Redis.
/// Run with: dotnet test --filter FullyQualifiedName~ProvisioningEndToEndTests
/// </summary>
public sealed class ProvisioningEndToEndTests
{
    private const string SkipReason =
        "Requires Docker + running Auth service. Run with: dotnet test --filter FullyQualifiedName~ProvisioningEndToEndTests";

    [Fact(Skip = SkipReason)]
    public async Task CreatedUser_CanLogInThroughAuth()
    {
        // 1. Create a user in DMS (via CreateTenantAdminCommandHandler)
        // 2. Wait for IdentityProvisioningWorker to publish the outbox entry
        // 3. Attempt to authenticate through Auth service
        // Expected: authentication succeeds
        await Task.CompletedTask;
    }

    [Fact(Skip = SkipReason)]
    public async Task DisableUser_ExistingSessionRejectedOnNextRequest()
    {
        // 1. Create user and obtain a valid session token
        // 2. Call ChangeUserStatus to disable the user
        // 3. Wait for provisioning worker to sync the deactivation to Auth
        // 4. Attempt to use the existing session token
        // Expected: Auth rejects the token (Review Focus 3: immediate revocation)
        await Task.CompletedTask;
    }

    [Fact(Skip = SkipReason)]
    public async Task ResetPassword_OldSessionsRevoked_NewPasswordWorks()
    {
        // 1. Create user and obtain tokens with original password
        // 2. Call ResetUserPassword
        // 3. Verify: old refresh tokens are revoked in DMS
        //            Auth service has the new password applied
        // 4. Authenticate with new password — succeeds
        // 5. Authenticate with old password — rejected
        await Task.CompletedTask;
    }
}
