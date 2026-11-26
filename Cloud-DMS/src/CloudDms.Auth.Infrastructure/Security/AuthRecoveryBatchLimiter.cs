using System.Diagnostics;
namespace CloudDms.Auth.Infrastructure.Security;
internal sealed class AuthRecoveryBatchLimiter
{
    private long _completed;
    public async Task WaitAsync(CancellationToken ct)
    {
        if (_completed == 0) return;
        var delay = TimeSpan.FromMilliseconds(100) - Stopwatch.GetElapsedTime(_completed);
        if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
    }
    public void Complete() => _completed = Stopwatch.GetTimestamp();
}
