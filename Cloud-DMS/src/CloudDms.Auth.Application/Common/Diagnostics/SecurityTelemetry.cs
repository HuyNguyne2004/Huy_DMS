using System.Diagnostics.Metrics;
namespace CloudDms.Auth.Application.Common.Diagnostics;

public static class SecurityTelemetry
{
    private static readonly Meter Meter = new("CloudDms.Auth.Security", "1.0.0");
    public static readonly Counter<long> Unavailable = Meter.CreateCounter<long>("security_unavailable");
    public static readonly Counter<long> SessionReuse = Meter.CreateCounter<long>("session_reuse");
}
