using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace AIGateKeeper.Api;

public interface IGlobalRateLimit : IDisposable
{
    RateLimitLease TryAcquire();
    UsageWindow Snapshot();
}

public sealed record UsageWindow(int Count, int Limit, int WindowSeconds, DateTimeOffset WindowStart, DateTimeOffset ResetAt);

public sealed class GlobalRateLimit : IGlobalRateLimit
{
    private readonly object _sync = new();
    private readonly FixedWindowRateLimiter _limiter;
    private readonly int _limit;
    private readonly int _windowSeconds;
    private DateTimeOffset _windowStart;
    private int _count;

    public GlobalRateLimit(IOptions<RateLimitOptions> options, TimeProvider timeProvider)
    {
        _limit = options.Value.PermitLimit;
        _windowSeconds = options.Value.WindowSeconds;
        _windowStart = Align(timeProvider.GetUtcNow());
        TimeProvider = timeProvider;
        _limiter = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = _limit,
            Window = TimeSpan.FromSeconds(_windowSeconds),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    }

    private TimeProvider TimeProvider { get; }

    public RateLimitLease TryAcquire()
    {
        lock (_sync)
        {
            RefreshWindow();
            var lease = _limiter.AttemptAcquire(1);
            if (lease.IsAcquired) _count++;
            return lease;
        }
    }

    public UsageWindow Snapshot()
    {
        lock (_sync)
        {
            RefreshWindow();
            return new UsageWindow(_count, _limit, _windowSeconds, _windowStart, _windowStart.AddSeconds(_windowSeconds));
        }
    }

    private void RefreshWindow()
    {
        var aligned = Align(TimeProvider.GetUtcNow());
        if (aligned > _windowStart)
        {
            _windowStart = aligned;
            _count = 0;
        }
    }

    private DateTimeOffset Align(DateTimeOffset value)
    {
        var seconds = value.ToUnixTimeSeconds();
        return DateTimeOffset.FromUnixTimeSeconds(seconds - seconds % _windowSeconds);
    }

    public void Dispose() => _limiter.Dispose();
}
