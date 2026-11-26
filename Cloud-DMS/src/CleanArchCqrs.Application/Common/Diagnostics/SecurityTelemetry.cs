using System.Diagnostics.Metrics;
namespace CleanArchCqrs.Application.Common.Diagnostics;

public static class SecurityTelemetry
{
    private static readonly Meter Meter = new("CloudDms.Security", "1.0.0");
    public static readonly Counter<long> Unavailable = Meter.CreateCounter<long>("security_unavailable");
    public static readonly Counter<long> Pending = Meter.CreateCounter<long>("authz_pending");
    public static readonly Counter<long> RecoveryGeneration = Meter.CreateCounter<long>("recovery_generation");
}
