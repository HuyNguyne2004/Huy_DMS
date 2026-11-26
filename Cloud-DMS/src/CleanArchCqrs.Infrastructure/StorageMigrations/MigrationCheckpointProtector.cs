using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.AspNetCore.DataProtection;

namespace CleanArchCqrs.Infrastructure.StorageMigrations;

public sealed class MigrationCheckpointProtector(IDataProtectionProvider provider) : IMigrationCheckpointProtector
{
    private readonly IDataProtector protector = provider.CreateProtector("CloudDms.StorageMigration.Checkpoint.v1");
    public string Protect(string value) => protector.Protect(value);
    public string Unprotect(string value) => protector.Unprotect(value);
}
