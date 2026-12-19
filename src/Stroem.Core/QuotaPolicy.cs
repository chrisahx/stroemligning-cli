using System.Globalization;
using System.Net;

namespace Stroem.Core;

/// <summary>Thread-safe in-process endpoint quota with import/export deadlines for external coordination.</summary>
/// <param name="clock">Time source for windows and waiting.</param>
public sealed class QuotaPolicy(TimeProvider? clock = null)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Bucket> _buckets = [];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Extends a route deadline using externally persisted coordination state.</summary>
    public void BlockUntil(string route, DateTimeOffset deadline)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        lock (_gate)
        {
            Bucket bucket = GetBucket(route);
            if (deadline > bucket.BlockedUntil) { bucket.BlockedUntil = deadline; }
        }
    }

    /// <summary>Returns the current server or external deadline for a route.</summary>
    public DateTimeOffset GetBlockedUntil(string route)
    {
        lock (_gate)
        {
            return GetBucket(route).EffectiveDeadline();
        }
    }

    internal async Task AcquireAsync(string route, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan wait;
            lock (_gate) { wait = GetBucket(route).Reserve(_clock.GetUtcNow()); }
            if (wait <= TimeSpan.Zero) { return; }
            await Task.Delay(wait, _clock, cancellationToken).ConfigureAwait(false);
        }
    }

    internal DateTimeOffset Observe(string route, HttpResponseMessage response)
    {
        DateTimeOffset now = _clock.GetUtcNow();
        DateTimeOffset fallback = NextWindow(now);
        DateTimeOffset reset = ReadSeconds(response, "RateLimit-Reset", now) ?? fallback;
        DateTimeOffset? retry = ReadRetryAfter(response, now);
        int? remaining = ReadRemaining(response);
        DateTimeOffset deadline = response.StatusCode == HttpStatusCode.TooManyRequests ? retry ?? reset : reset;
        if (deadline <= now) { deadline = fallback; }
        lock (_gate)
        {
            Bucket bucket = GetBucket(route);
            bucket.ApplyFeedback(now, reset, remaining);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && deadline > bucket.BlockedUntil) { bucket.BlockedUntil = deadline; }
            return bucket.EffectiveDeadline();
        }
    }

    internal void Release(string route)
    {
        lock (_gate) { GetBucket(route).InFlight--; }
    }

    private static int? ReadRemaining(HttpResponseMessage response)
        => response.Headers.TryGetValues("RateLimit-Remaining", out IEnumerable<string>? values) && int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out int remaining) && remaining >= 0 ? remaining : null;

    private static DateTimeOffset? ReadSeconds(HttpResponseMessage response, string name, DateTimeOffset now)
    {
        if (response.Headers.TryGetValues(name, out IEnumerable<string>? values) && int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) && seconds > 0)
        {
            return now.AddSeconds(seconds);
        }
        return null;
    }

    private static DateTimeOffset? ReadRetryAfter(HttpResponseMessage response, DateTimeOffset now)
    {
        if (!response.Headers.TryGetValues("Retry-After", out IEnumerable<string>? values)) { return null; }
        string? value = values.FirstOrDefault();
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) && seconds > 0) { return now.AddSeconds(seconds); }
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date) && date > now ? date : null;
    }

    private Bucket GetBucket(string route)
    {
        if (!_buckets.TryGetValue(route, out Bucket? bucket)) { bucket = new Bucket(); _buckets.Add(route, bucket); }
        return bucket;
    }

    private static DateTimeOffset NextWindow(DateTimeOffset now)
    {
        long ticks = TimeSpan.FromMinutes(15).Ticks;
        return new DateTimeOffset(((now.UtcTicks / ticks) + 1) * ticks, TimeSpan.Zero);
    }

    private sealed class Bucket
    {
        public void ApplyFeedback(DateTimeOffset now, DateTimeOffset reset, int? remaining)
        {
            InFlight--;
            if (remaining.HasValue)
            {
                int available = Math.Max(0, remaining.Value - InFlight);
                if (ServerReset <= now) { ServerRemaining = null; }
                ServerRemaining = Math.Min(ServerRemaining ?? available, available);
                if (reset > ServerReset) { ServerReset = reset; }
            }
            if (ServerRemaining == 0 && ServerReset > BlockedUntil) { BlockedUntil = ServerReset; }
        }

        public DateTimeOffset EffectiveDeadline()
        {
            DateTimeOffset deadline = BlockedUntil;
            if (ServerRemaining == 0 && ServerReset > deadline) { deadline = ServerReset; }
            if (Count >= 15 && WindowEnd > deadline) { deadline = WindowEnd; }
            return deadline;
        }

        public TimeSpan Reserve(DateTimeOffset now)
        {
            DateTimeOffset windowEnd = NextWindow(now);
            if (WindowEnd != windowEnd)
            {
                WindowEnd = windowEnd;
                Count = 0;
            }
            if (ServerReset <= now) { ServerRemaining = null; }
            DateTimeOffset deadline = EffectiveDeadline();
            if (deadline > now) { return deadline - now; }
            Count++;
            InFlight++;
            if (ServerRemaining > 0) { ServerRemaining--; }
            return TimeSpan.Zero;
        }

        public int Count { get; set; }
        public int InFlight { get; set; }
        public int? ServerRemaining { get; set; }
        public DateTimeOffset ServerReset { get; set; }
        public DateTimeOffset WindowEnd { get; set; }
        public DateTimeOffset BlockedUntil { get; set; }
    }
}
