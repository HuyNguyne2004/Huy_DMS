using System.Diagnostics;

namespace CleanArchCqrs.Infrastructure.Security;

internal sealed class SecurityRecoveryBatchLimiter
{
    private long _nextAllowedAt;
    public void Complete() => _nextAllowedAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 10;
    public async Task WaitAsync(CancellationToken ct)
    {
        while (_nextAllowedAt - Stopwatch.GetTimestamp() is var remaining && remaining > 0)
            await Task.Delay(TimeSpan.FromSeconds((double)remaining / Stopwatch.Frequency), ct);
        Complete();
    }
}
