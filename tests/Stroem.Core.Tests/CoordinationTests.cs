using System.Net;
using Stroem.Cli;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Durable request coordination tests.</summary>
public sealed class CoordinationTests
{
    /// <summary>TC06: a 429 deadline persists across independent clients.</summary>
    [Fact]
    public async Task T002_TC06_RetryAfterPersists()
    {
        using var directory = new TestDirectory();
        string path = directory.Path;
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        int calls = 0;
        using var transport = new FakeHandler(_ =>
        {
            calls++;
            if (calls > 1) { return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }; }
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("Retry-After", "60");
            return response;
        });
        using var coordinator = new CoordinatedHandler(path, transport, clock);
        using var http = new HttpClient(coordinator) { BaseAddress = new Uri("https://example.test") };
        var first = new StroemClient(http, clock);
        RateLimitException error = await Assert.ThrowsAsync<RateLimitException>(() => first.GetCompaniesAsync("DK1"));
        Assert.Equal(clock.GetUtcNow().AddMinutes(1), error.RetryAt);
        using var secondTransport = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }; });
        using var secondCoordinator = new CoordinatedHandler(path, secondTransport, clock);
        using var secondHttp = new HttpClient(secondCoordinator) { BaseAddress = new Uri("https://example.test") };
        var second = new StroemClient(secondHttp, clock);
        await Assert.ThrowsAsync<RateLimitException>(() => second.GetCompaniesAsync("DK1"));
        Assert.Equal(1, calls);
        clock.Advance(TimeSpan.FromMinutes(1));
        await second.GetCompaniesAsync("DK1");
        Assert.Equal(2, calls);
    }

    /// <summary>TC06: reset is authoritative when a 429 omits Retry-After.</summary>
    [Fact]
    public async Task T002_TC06_ResetOn429Persists()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        using var transport = new FakeHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("RateLimit-Reset", "3600");
            return response;
        });
        using var handler = new CoordinatedHandler(directory.Path, transport, clock);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        await Assert.ThrowsAsync<RateLimitException>(() => new StroemClient(http, clock).GetCompaniesAsync("DK1"));
        clock.Advance(TimeSpan.FromMinutes(16));
        using var secondTransport = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var secondHandler = new CoordinatedHandler(directory.Path, secondTransport, clock);
        using var secondHttp = new HttpClient(secondHandler) { BaseAddress = new Uri("https://example.test") };
        RateLimitException blocked = await Assert.ThrowsAsync<RateLimitException>(() => new StroemClient(secondHttp, clock).GetCompaniesAsync("DK1"));
        Assert.Equal(clock.GetUtcNow().AddMinutes(44), blocked.RetryAt);
    }

    /// <summary>TC06: exhausted server remaining is shared across instances.</summary>
    [Fact]
    public async Task T002_TC06_ServerRemainingPersists()
    {
        using var directory = new TestDirectory();
        string path = directory.Path;
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        int calls = 0;
        using var transport = new FakeHandler(_ =>
        {
            calls++;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            response.Headers.TryAddWithoutValidation("RateLimit-Remaining", "0");
            response.Headers.TryAddWithoutValidation("RateLimit-Reset", "60");
            return response;
        });
        using var coordinator = new CoordinatedHandler(path, transport, clock);
        using var http = new HttpClient(coordinator) { BaseAddress = new Uri("https://example.test") };
        await new StroemClient(http, clock).GetCompaniesAsync("DK1");
        using var secondTransport = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }; });
        using var secondCoordinator = new CoordinatedHandler(path, secondTransport, clock);
        using var secondHttp = new HttpClient(secondCoordinator) { BaseAddress = new Uri("https://example.test") };
        await Assert.ThrowsAsync<RateLimitException>(() => new StroemClient(secondHttp, clock).GetCompaniesAsync("DK1"));
        Assert.Equal(1, calls);
    }

    /// <summary>TC07: failed dispatch consumes reservations through the end of the window.</summary>
    [Fact]
    public async Task T002_TC07_FailedDispatchConsumesQuota()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        int calls = 0;
        for (int i = 0; i < 15; i++)
        {
            using var transport = new FakeHandler(_ => { calls++; throw new HttpRequestException("offline"); });
            using var handler = new CoordinatedHandler(directory.Path, transport, clock);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
            await Assert.ThrowsAsync<HttpRequestException>(() => new StroemClient(http, clock).GetCompaniesAsync("DK1"));
        }
        using var nextTransport = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }; });
        using var nextHandler = new CoordinatedHandler(directory.Path, nextTransport, clock);
        using var nextHttp = new HttpClient(nextHandler) { BaseAddress = new Uri("https://example.test") };
        await Assert.ThrowsAsync<RateLimitException>(() => new StroemClient(nextHttp, clock).GetCompaniesAsync("DK1"));
        Assert.Equal(15, calls);
        clock.Advance(TimeSpan.FromMinutes(15));
        await new StroemClient(nextHttp, clock).GetCompaniesAsync("DK1");
        Assert.Equal(16, calls);
    }

    /// <summary>TC18: a shared reader delaying commit across a window cannot permit sixteen dispatches.</summary>
    [Fact]
    public async Task T002_TC18_CommitWaitAcrossWindow()
    {
        using var directory = new TestDirectory();
        var clock = new CommitWaitClock();
        int calls = 0;
        using var transport = new FakeHandler(_ => { Interlocked.Increment(ref calls); return new HttpResponseMessage(HttpStatusCode.OK); });
        using var handler = new CoordinatedHandler(directory.Path, transport, clock);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        await connection.OpenAsync();
        using Microsoft.Data.Sqlite.SqliteTransaction transaction = BeginQuotaRead(connection);
        Task<HttpResponseMessage> first = Task.Run(() => http.GetAsync("/api/companies"));
        await clock.Sampled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<TimeoutException>(() => first.WaitAsync(TimeSpan.FromMilliseconds(350)));
        Assert.Equal(0, calls);
        clock.Set(new DateTimeOffset(2026, 12, 18, 9, 15, 0, TimeSpan.Zero));
        await transaction.CommitAsync();
        using (HttpResponseMessage response = await first.WaitAsync(TimeSpan.FromSeconds(5))) { Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
        int blocked = 0;
        for (int i = 0; i < 15; i++)
        {
            try { using HttpResponseMessage response = await http.GetAsync("/api/companies"); }
            catch (RateLimitException) { blocked++; }
        }
        Assert.Equal(15, calls);
        Assert.Equal(1, blocked);
        using Microsoft.Data.Sqlite.SqliteCommand verify = connection.CreateCommand();
        verify.CommandText = "SELECT count, window_end FROM quota WHERE route='/api/companies'";
        using Microsoft.Data.Sqlite.SqliteDataReader row = await verify.ExecuteReaderAsync();
        Assert.True(await row.ReadAsync());
        Assert.Equal(15L, row.GetInt64(0));
        Assert.Equal(clock.Peek().AddMinutes(15).UtcTicks, row.GetInt64(1));
    }

    /// <summary>TC18: a re-reservation retains its original server allowance slot.</summary>
    [Fact]
    public async Task T002_TC18_ServerAllowanceIsNotChargedTwice()
    {
        using var directory = new TestDirectory();
        var seedClock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 14, 59, TimeSpan.Zero));
        using var seedTransport = new FakeHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Headers.TryAddWithoutValidation("RateLimit-Remaining", "1");
            response.Headers.TryAddWithoutValidation("RateLimit-Reset", "120");
            return response;
        });
        using var seedHandler = new CoordinatedHandler(directory.Path, seedTransport, seedClock);
        using var seedHttp = new HttpClient(seedHandler) { BaseAddress = new Uri("https://example.test") };
        using (HttpResponseMessage response = await seedHttp.GetAsync("/api/companies")) { Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
        var clock = new CommitWaitClock();
        int calls = 0;
        using var transport = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK); });
        using var handler = new CoordinatedHandler(directory.Path, transport, clock);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        await connection.OpenAsync();
        using Microsoft.Data.Sqlite.SqliteTransaction transaction = BeginQuotaRead(connection);
        Task<HttpResponseMessage> request = Task.Run(() => http.GetAsync("/api/companies"));
        await clock.Sampled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<TimeoutException>(() => request.WaitAsync(TimeSpan.FromMilliseconds(350)));
        clock.Set(new DateTimeOffset(2026, 12, 18, 9, 15, 0, TimeSpan.Zero));
        await transaction.CommitAsync();
        using (HttpResponseMessage response = await request.WaitAsync(TimeSpan.FromSeconds(5))) { Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
        await Assert.ThrowsAsync<RateLimitException>(() => http.GetAsync("/api/companies"));
        Assert.Equal(1, calls);
    }

    /// <summary>TC18: cancellation while commit is blocked prevents dispatch and retains the reservation.</summary>
    [Fact]
    public async Task T002_TC18_CancelDuringCommit()
    {
        using var directory = new TestDirectory();
        var clock = new CommitWaitClock();
        int calls = 0;
        using var transport = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK); });
        using var handler = new CoordinatedHandler(directory.Path, transport, clock);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        await connection.OpenAsync();
        using Microsoft.Data.Sqlite.SqliteTransaction transaction = BeginQuotaRead(connection);
        using var cancellation = new CancellationTokenSource();
        Task<HttpResponseMessage> request = Task.Run(() => http.GetAsync("/api/companies", cancellation.Token));
        await clock.Sampled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<TimeoutException>(() => request.WaitAsync(TimeSpan.FromMilliseconds(350)));
        await cancellation.CancelAsync();
        await transaction.CommitAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(0, calls);
        using Microsoft.Data.Sqlite.SqliteCommand verify = connection.CreateCommand();
        verify.CommandText = "SELECT count FROM quota WHERE route='/api/companies'";
        Assert.Equal(1L, await verify.ExecuteScalarAsync());
    }

    /// <summary>TC18: repeated clock advances revalidate each durable reservation before dispatch.</summary>
    [Fact]
    public async Task T002_TC18_RepeatedRollover()
    {
        using var directory = new TestDirectory();
        var start = new DateTimeOffset(2026, 12, 18, 9, 14, 59, TimeSpan.Zero);
        var clock = new SequenceClock(start, start.AddSeconds(1), start.AddMinutes(15), start.AddMinutes(15).AddSeconds(1), start.AddMinutes(15).AddSeconds(1));
        int calls = 0;
        using var transport = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK); });
        using var handler = new CoordinatedHandler(directory.Path, transport, clock);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        using (HttpResponseMessage response = await http.GetAsync("/api/companies")) { Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
        Assert.Equal(1, calls);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        await connection.OpenAsync();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT count, window_end, sequence FROM quota WHERE route='/api/companies'";
        using Microsoft.Data.Sqlite.SqliteDataReader row = await command.ExecuteReaderAsync();
        Assert.True(await row.ReadAsync());
        Assert.Equal(1L, row.GetInt64(0));
        Assert.Equal(start.AddMinutes(30).AddSeconds(1).UtcTicks, row.GetInt64(1));
        Assert.Equal(3L, row.GetInt64(2));
    }

    /// <summary>TC18: a clock regression during commit does not dispatch against an uncertain reservation.</summary>
    [Fact]
    public async Task T002_TC18_ClockRegressesAfterSample()
    {
        using var directory = new TestDirectory();
        var start = new DateTimeOffset(2026, 12, 18, 9, 14, 59, TimeSpan.Zero);
        var clock = new SequenceClock(start, start.AddSeconds(-1));
        int calls = 0;
        using var transport = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK); });
        using var handler = new CoordinatedHandler(directory.Path, transport, clock);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        RateLimitException blocked = await Assert.ThrowsAsync<RateLimitException>(() => http.GetAsync("/api/companies"));
        Assert.Equal(start, blocked.RetryAt);
        Assert.Equal(0, calls);
    }

    /// <summary>TC18: cancellation during post-commit validation prevents dispatch.</summary>
    [Fact]
    public async Task T002_TC18_CancelDuringRevalidation()
    {
        using var directory = new TestDirectory();
        using var cancellation = new CancellationTokenSource();
        var clock = new CancelOnValidationClock(cancellation);
        int calls = 0;
        using var transport = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK); });
        using var handler = new CoordinatedHandler(directory.Path, transport, clock);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => http.GetAsync("/api/companies", cancellation.Token));
        Assert.Equal(0, calls);
    }

    private static Microsoft.Data.Sqlite.SqliteTransaction BeginQuotaRead(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        Microsoft.Data.Sqlite.SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM quota";
        command.ExecuteScalar();
        return transaction;
    }

    /// <summary>TC09: reservation time is sampled after the SQLite write lock.</summary>
    [Fact]
    public async Task T002_TC09_WindowRolloverDuringLock()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 14, 59, TimeSpan.Zero));
        int calls = 0;
        using var transport = new FakeHandler(_ => { Interlocked.Increment(ref calls); return new HttpResponseMessage(HttpStatusCode.OK); });
        using var handler = new CoordinatedHandler(directory.Path, transport, clock);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        await connection.OpenAsync();
        using System.Data.Common.DbTransaction transaction = await connection.BeginTransactionAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<HttpResponseMessage> first = Task.Run(async () => { started.SetResult(); return await http.GetAsync("/api/companies"); });
        await started.Task;
        await Assert.ThrowsAsync<TimeoutException>(() => first.WaitAsync(TimeSpan.FromMilliseconds(250)));
        clock.Advance(TimeSpan.FromSeconds(1));
        await transaction.CommitAsync();
        using (HttpResponseMessage response = await first) { Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
        for (int i = 0; i < 14; i++)
        {
            using var nextTransport = new FakeHandler(_ => { Interlocked.Increment(ref calls); return new HttpResponseMessage(HttpStatusCode.OK); });
            using var nextHandler = new CoordinatedHandler(directory.Path, nextTransport, clock);
            using var nextHttp = new HttpClient(nextHandler) { BaseAddress = new Uri("https://example.test") };
            using HttpResponseMessage response = await nextHttp.GetAsync("/api/companies");
        }
        await Assert.ThrowsAsync<RateLimitException>(() => http.GetAsync("/api/companies"));
        Assert.Equal(15, calls);
    }

    /// <summary>TC09: clock regression cannot overwrite a newer quota window.</summary>
    [Fact]
    public async Task T002_TC09_ClockMovesBackwards()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 15, 0, TimeSpan.Zero));
        int calls = 0;
        using var transport = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK); });
        using var handler = new CoordinatedHandler(directory.Path, transport, clock);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        using (HttpResponseMessage response = await http.GetAsync("/api/companies")) { Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
        clock.Advance(TimeSpan.FromSeconds(-1));
        await Assert.ThrowsAsync<RateLimitException>(() => http.GetAsync("/api/companies"));
        Assert.Equal(1, calls);
    }

    /// <summary>TC10: earlier outstanding requests count against subsequent feedback.</summary>
    [Fact]
    public async Task T002_TC10_EarlierOutstanding()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        using var pending = new PendingHandler();
        using var firstHandler = new CoordinatedHandler(directory.Path, pending, clock);
        using var firstHttp = new HttpClient(firstHandler) { BaseAddress = new Uri("https://example.test") };
        Task<IReadOnlyList<Company>> first = new StroemClient(firstHttp, clock).GetCompaniesAsync("DK1");
        await pending.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var secondTransport = new FakeHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            response.Headers.TryAddWithoutValidation("RateLimit-Remaining", "1");
            response.Headers.TryAddWithoutValidation("RateLimit-Reset", "60");
            return response;
        });
        using var secondHandler = new CoordinatedHandler(Path.GetRelativePath(Environment.CurrentDirectory, directory.Path), secondTransport, clock);
        using var secondHttp = new HttpClient(secondHandler) { BaseAddress = new Uri("https://example.test") };
        Task<IReadOnlyList<Company>> second = new StroemClient(secondHttp, clock).GetCompaniesAsync("DK1");
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() => second.WaitAsync(TimeSpan.FromMilliseconds(250)));
        }
        finally { pending.Release.TrySetResult(); await first; }
        await second;
        int calls = 0;
        using var thirdTransport = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }; });
        using var thirdHandler = new CoordinatedHandler(directory.Path, thirdTransport, clock);
        using var thirdHttp = new HttpClient(thirdHandler) { BaseAddress = new Uri("https://example.test") };
        await new StroemClient(thirdHttp, clock).GetCompaniesAsync("DK1");
        await Assert.ThrowsAsync<RateLimitException>(() => new StroemClient(thirdHttp, clock).GetCompaniesAsync("DK1"));
        Assert.Equal(1, calls);
    }

    /// <summary>TC10: a cancelled lock waiter never reaches transport.</summary>
    [Fact]
    public async Task T002_TC10_LockWaitCancellation()
    {
        using var directory = new TestDirectory();
        using var pending = new PendingHandler();
        using var firstHandler = new CoordinatedHandler(directory.Path, pending);
        using var firstHttp = new HttpClient(firstHandler) { BaseAddress = new Uri("https://example.test") };
        Task<HttpResponseMessage> first = firstHttp.GetAsync("/api/companies");
        await pending.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        int calls = 0;
        using var transport = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK); });
        using var secondHandler = new CoordinatedHandler(directory.Path, transport);
        using var secondHttp = new HttpClient(secondHandler) { BaseAddress = new Uri("https://example.test") };
        using var cancel = new CancellationTokenSource();
        Task<HttpResponseMessage> waiting = secondHttp.GetAsync("/api/companies", cancel.Token);
        await cancel.CancelAsync();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            Assert.Equal(0, calls);
        }
        finally { pending.Release.TrySetResult(); using HttpResponseMessage response = await first; }
    }

    /// <summary>TC07: independent connections reserve at most fifteen requests.</summary>
    [Fact]
    public async Task T002_TC07_ConcurrentReservations()
    {
        using var directory = new TestDirectory();
        string path = directory.Path;
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        int calls = 0;
        Task<bool>[] requests = Enumerable.Range(0, 30).Select(_ => Task.Run(async () =>
        {
            using var transport = new FakeHandler(_ => { Interlocked.Increment(ref calls); return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }; });
            using var coordinator = new CoordinatedHandler(path, transport, clock);
            using var http = new HttpClient(coordinator) { BaseAddress = new Uri("https://example.test") };
            var client = new StroemClient(http, clock);
            try { await client.GetCompaniesAsync("DK1"); return true; }
            catch (RateLimitException) { return false; }
        })).ToArray();
        bool[] results = await Task.WhenAll(requests);
        Assert.Equal(15, results.Count(result => result));
        Assert.Equal(15, calls);
    }
}

internal sealed class PendingHandler : HttpMessageHandler
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Started.TrySetResult();
        await Release.Task.WaitAsync(cancellationToken);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
    }
}

internal sealed class CommitWaitClock : TimeProvider
{
    private long _ticks = new DateTimeOffset(2026, 12, 18, 9, 14, 59, TimeSpan.Zero).UtcTicks;
    public TaskCompletionSource Sampled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public DateTimeOffset Peek() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
    public void Set(DateTimeOffset value) => Interlocked.Exchange(ref _ticks, value.UtcTicks);
    public override DateTimeOffset GetUtcNow() { DateTimeOffset value = Peek(); Sampled.TrySetResult(); return value; }
}

internal sealed class SequenceClock(params DateTimeOffset[] values) : TimeProvider
{
    private int _index = -1;
    public override DateTimeOffset GetUtcNow()
    {
        int index = Interlocked.Increment(ref _index);
        return values[Math.Min(index, values.Length - 1)];
    }
}

internal sealed class CancelOnValidationClock(CancellationTokenSource cancellation) : TimeProvider
{
    private int _calls;
    public override DateTimeOffset GetUtcNow()
    {
        if (Interlocked.Increment(ref _calls) == 2) { cancellation.Cancel(); }
        return new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
    }
}
