using System.Net;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Quota and failure behavior.</summary>
public sealed class QuotaTests
{
    /// <summary>TC05 and TC10: per-route concurrent limits and window rollover.</summary>
    [Fact]
    public async Task T001_TC05_TC10_Quota()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        int calls = 0;
        using var handler = new FakeHandler(_ =>
        {
            Interlocked.Increment(ref calls);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http, clock);
        Task<IReadOnlyList<Company>>[] requests = Enumerable.Range(0, 16).Select(_ => client.GetCompaniesAsync("DK1")).ToArray();
        await Task.WhenAll(requests.Take(15));
        Assert.Equal(15, calls);
        Assert.False(requests[15].IsCompleted);
        Assert.Equal(clock.GetUtcNow().AddMinutes(15), client.Quota.GetBlockedUntil("/api/companies"));
        await client.GetSuppliersAsync();
        Assert.Equal(16, calls);
        clock.Advance(TimeSpan.FromMinutes(15));
        await requests[15].WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(17, calls);
    }

    /// <summary>TC11: retry metadata reflects the later local window and dispatch resumes at that deadline.</summary>
    [Fact]
    public async Task T001_TC11_EffectiveRetryDeadline()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        int calls = 0;
        using var handler = new FakeHandler(_ =>
        {
            calls++;
            if (calls == 15)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.TryAddWithoutValidation("Retry-After", "30");
                return limited;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http, clock);
        for (int i = 0; i < 14; i++) { await client.GetCompaniesAsync("DK1"); }
        RateLimitException error = await Assert.ThrowsAsync<RateLimitException>(() => client.GetCompaniesAsync("DK1"));
        DateTimeOffset deadline = clock.GetUtcNow().AddMinutes(15);
        Assert.Equal(deadline, error.RetryAt);
        Assert.Equal(deadline, client.Quota.GetBlockedUntil("/api/companies"));
        Task<IReadOnlyList<Company>> pending = client.GetCompaniesAsync("DK1");
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.False(pending.IsCompleted);
        Assert.Equal(15, calls);
        clock.Advance(TimeSpan.FromMinutes(14.5));
        await pending.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(16, calls);
    }

    /// <summary>TC11: external deadlines dominate a shorter server deadline.</summary>
    [Fact]
    public async Task T001_TC11_ExternalDeadline()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        DateTimeOffset deadline = clock.GetUtcNow().AddMinutes(20);
        StroemClient? client = null;
        using var handler = new FakeHandler(_ =>
        {
            client!.Quota.BlockUntil("/api/companies", deadline);
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("Retry-After", "30");
            return response;
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        client = new StroemClient(http, clock);
        RateLimitException error = await Assert.ThrowsAsync<RateLimitException>(() => client.GetCompaniesAsync("DK1"));
        Assert.Equal(deadline, error.RetryAt);
        Assert.Equal(deadline, client.Quota.GetBlockedUntil("/api/companies"));
    }

    /// <summary>TC10: simultaneous in-flight sends cannot over-reserve the bucket.</summary>
    [Fact]
    public async Task T001_TC10_ConcurrentSends()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var handler = new BlockingHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http, clock);
        using var start = new ManualResetEventSlim();
        Task<IReadOnlyList<Company>>[] requests = Enumerable.Range(0, 25).Select(_ => Task.Run(async () =>
        {
            start.Wait();
            return await client.GetCompaniesAsync("DK1");
        })).ToArray();
        start.Set();
        await handler.Fifteen.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(15, handler.Count);
        handler.Release();
        clock.Advance(TimeSpan.FromMinutes(15));
        await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(25, handler.Count);
    }

    /// <summary>TC06: server reset and Retry-After deadlines prevent repeated calls.</summary>
    [Theory]
    [InlineData("30", 30)]
    [InlineData("Thu, 01 Jan 2026 00:01:00 GMT", 60)]
    [InlineData("bad", 900)]
    public async Task T001_TC06_RetryAfter(string retry, int seconds)
    {
        var clock = new TestClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        int calls = 0;
        using var handler = new FakeHandler(_ =>
        {
            calls++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("Retry-After", retry);
            return response;
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http, clock);
        RateLimitException error = await Assert.ThrowsAsync<RateLimitException>(() => client.GetCompaniesAsync("DK1"));
        Assert.Equal(clock.GetUtcNow().AddSeconds(seconds), error.RetryAt);
        using var cancel = new CancellationTokenSource();
        Task<IReadOnlyList<Company>> pending = client.GetCompaniesAsync("DK1", cancel.Token);
        Assert.False(pending.IsCompleted);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, calls);
    }

    /// <summary>TC06: successful response with no quota remaining delays the next call for the reset duration.</summary>
    [Fact]
    public async Task T001_TC06_RemainingReset()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        int calls = 0;
        using var handler = new FakeHandler(_ =>
        {
            calls++;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            if (calls == 1)
            {
                response.Headers.TryAddWithoutValidation("ratelimit-remaining", "0");
                response.Headers.TryAddWithoutValidation("ratelimit-reset", "198");
            }
            return response;
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http, clock);
        await client.GetCompaniesAsync("DK1");
        Assert.Equal(clock.GetUtcNow().AddSeconds(198), client.Quota.GetBlockedUntil("/api/companies"));
        Task<IReadOnlyList<Company>> pending = client.GetCompaniesAsync("DK1");
        Assert.Equal(1, calls);
        clock.Advance(TimeSpan.FromSeconds(198));
        await pending.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, calls);
    }

    /// <summary>TC06: malformed reset falls back to the next quarter-hour.</summary>
    [Fact]
    public async Task T001_TC06_MalformedReset()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var handler = new FakeHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            response.Headers.TryAddWithoutValidation("RateLimit-Remaining", "0");
            response.Headers.TryAddWithoutValidation("RateLimit-Reset", "invalid");
            return response;
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http, clock);
        await client.GetCompaniesAsync("DK1");
        Assert.Equal(clock.GetUtcNow().AddMinutes(15), client.Quota.GetBlockedUntil("/api/companies"));
    }

    /// <summary>TC06: server remaining count may lower the local allowance.</summary>
    [Fact]
    public async Task T001_TC06_RemainingOne()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        int calls = 0;
        using var handler = new FakeHandler(_ =>
        {
            calls++;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            if (calls == 1)
            {
                response.Headers.TryAddWithoutValidation("RateLimit-Remaining", "1");
                response.Headers.TryAddWithoutValidation("RateLimit-Reset", "198");
            }
            return response;
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http, clock);
        await client.GetCompaniesAsync("DK1");
        await client.GetCompaniesAsync("DK1");
        Task<IReadOnlyList<Company>> pending = client.GetCompaniesAsync("DK1");
        Assert.Equal(clock.GetUtcNow().AddSeconds(198), client.Quota.GetBlockedUntil("/api/companies"));
        Assert.Equal(2, calls);
        clock.Advance(TimeSpan.FromSeconds(198));
        await pending.WaitAsync(TimeSpan.FromSeconds(2));
    }

    /// <summary>TC07: anonymous feature, HTTP, JSON, cancellation failures are distinct.</summary>
    [Fact]
    public async Task T001_TC07_Errors()
    {
        int calls = 0;
        using var handler = new FakeHandler(_ =>
        {
            calls++;
            return calls switch
            {
                1 => new HttpResponseMessage(HttpStatusCode.Unauthorized),
                2 => new HttpResponseMessage(HttpStatusCode.InternalServerError),
                _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not json") }
            };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        UnsupportedFeatureException denied = await Assert.ThrowsAsync<UnsupportedFeatureException>(() => client.GetCompaniesAsync("DK1"));
        Assert.DoesNotContain("key", denied.Message, StringComparison.OrdinalIgnoreCase);
        ApiException server = await Assert.ThrowsAsync<ApiException>(() => client.GetCompaniesAsync("DK1"));
        Assert.Equal(HttpStatusCode.InternalServerError, server.StatusCode);
        await Assert.ThrowsAsync<ApiException>(() => client.GetCompaniesAsync("DK1"));
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetCompaniesAsync("DK1", cancel.Token));
        Assert.Equal(3, calls);
    }
}

internal sealed class BlockingHandler : HttpMessageHandler
{
    private int _count;
    private readonly TaskCompletionSource _fifteen = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Count => Volatile.Read(ref _count);
    public Task Fifteen => _fifteen.Task;
    public void Release() => _release.TrySetResult();
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _count) == 15) { _fifteen.TrySetResult(); }
        await _release.Task.WaitAsync(cancellationToken);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
    }
}
