using System.Net;
using Stroem.Cli;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Cache integration tests.</summary>
public sealed class CacheTests
{
    /// <summary>T003-TC11: full catalogue metadata is cached separately from lean data.</summary>
    [Fact]
    public async Task T003_TC11_FullCatalogueCacheSeparation()
    {
        using var directory = new TestDirectory();
        var queries = new List<string>();
        using var handler = new FakeHandler(request =>
        {
            queries.Add(request.RequestUri!.Query);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"slug\":\"s\",\"name\":\"S\",\"products\":[{\"id\":\"p\",\"name\":\"P\",\"productType\":\"fixed\",\"fixedPriceKind\":\"signup\"}] }]") };
        });
        using var service = new StroemService(directory.Path, new Uri("https://example.test"), handler);
        await service.GetCompaniesAsync("DK1");
        CacheResult<IReadOnlyList<Company>> full = await service.GetCompanyDetailsAsync("DK1");
        Assert.False(full.FromCache);
        Assert.Equal("signup", full.Value[0].Products[0].FixedPriceKind);
        Assert.True((await service.GetCompanyDetailsAsync("DK1")).FromCache);
        Assert.Equal(2, queries.Count);
        Assert.Contains("lean=true", queries[0], StringComparison.Ordinal);
        Assert.Contains("lean=false", queries[1], StringComparison.Ordinal);
    }

    /// <summary>T003-TC11: detail/lean requests share durable route feedback, not cache entries.</summary>
    [Fact]
    public async Task T003_TC11_CataloguesShareQuota()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 3, 29, 10, 0, 0, TimeSpan.Zero));
        int calls = 0;
        using var firstHandler = new FakeHandler(_ =>
        {
            calls++;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            response.Headers.TryAddWithoutValidation("RateLimit-Remaining", "0");
            response.Headers.TryAddWithoutValidation("RateLimit-Reset", "600");
            return response;
        });
        using (var first = new StroemService(directory.Path, new Uri("https://example.test"), firstHandler, clock))
        {
            await first.GetCompaniesAsync("DK1");
        }
        using var nextHandler = new FakeHandler(_ => { calls++; throw new InvalidOperationException("Must not dispatch"); });
        using var next = new StroemService(directory.Path, new Uri("https://example.test"), nextHandler, clock);
        Assert.True((await next.GetCompaniesAsync("DK1")).FromCache);
        RateLimitException blocked = await Assert.ThrowsAsync<RateLimitException>(() => next.GetCompanyDetailsAsync("DK1"));
        Assert.Equal(clock.GetUtcNow().AddMinutes(10), blocked.RetryAt);
        Assert.Equal(1, calls);
    }

    /// <summary>TC04: identical catalogue queries are cached, but regions differ.</summary>
    [Fact]
    public async Task T002_TC04_CatalogueKeys()
    {
        using var directory = new TestDirectory();
        string path = directory.Path;
        int calls = 0;
        using var handler = new FakeHandler(request => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.Query.Contains("lean=false", StringComparison.Ordinal) ? "{\"prices\":[]}" : "[]") }; });
        using var client = new StroemService(path, new Uri("https://example.test"), handler);
        Assert.False((await client.GetCompaniesAsync("DK1")).FromCache);
        Assert.True((await client.GetCompaniesAsync("DK1")).FromCache);
        Assert.False((await client.GetCompaniesAsync("DK2")).FromCache);
        Assert.Equal(2, calls);
    }

    /// <summary>TC04: a fresh cache entry is reused by an independent service.</summary>
    [Fact]
    public async Task T002_TC04_CacheReopen()
    {
        using var directory = new TestDirectory();
        int calls = 0;
        using var firstHandler = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }; });
        using var first = new StroemService(directory.Path, new Uri("https://example.test"), firstHandler);
        CacheResult<IReadOnlyList<Company>> fetched = await first.GetCompaniesAsync("DK1");
        using var nextHandler = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }; });
        using var next = new StroemService(directory.Path, new Uri("https://example.test"), nextHandler);
        CacheResult<IReadOnlyList<Company>> cached = await next.GetCompaniesAsync("DK1");
        Assert.True(cached.FromCache);
        Assert.Equal(fetched.FetchedAt, cached.FetchedAt);
        Assert.Equal(fetched.ExpiresAt, cached.ExpiresAt);
        Assert.Equal(fetched.Source, cached.Source);
        Assert.Equal(1, calls);
    }

    /// <summary>TC04 and TC07: fresh cache hits do not consume durable reservations.</summary>
    [Fact]
    public async Task T002_TC04_CacheAndQuotaIntegration()
    {
        using var directory = new TestDirectory();
        int calls = 0;
        using var handler = new FakeHandler(request => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.Query.Contains("lean=false", StringComparison.Ordinal) ? "{\"prices\":[]}" : "[]") }; });
        using var service = new StroemService(directory.Path, new Uri("https://example.test"), handler);
        for (int i = 0; i < 30; i++) { await service.GetCompaniesAsync("DK1"); }
        await service.GetCompaniesAsync("DK2");
        Assert.Equal(2, calls);
    }

    /// <summary>TC04: all price options and ranges are separate.</summary>
    [Fact]
    public async Task T002_TC04_PriceKeys()
    {
        using var directory = new TestDirectory();
        string path = directory.Path;
        int calls = 0;
        using var handler = new FakeHandler(request => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.Query.Contains("lean=false", StringComparison.Ordinal) ? "{\"prices\":[]}" : "[]") }; });
        using var client = new StroemService(path, new Uri("https://example.test"), handler);
        var start = new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset end = start.AddDays(1);
        var initial = new PriceOptions { PriceArea = "DK1", ProductId = "a", SupplierId = "s", Forecast = false };
        await client.GetPricesAsync(start, end, initial);
        Assert.True((await client.GetPricesAsync(start, end, initial)).FromCache);
        PriceOptions[] variants = [new() { PriceArea = "DK2", ProductId = "a", SupplierId = "s", Forecast = false }, new() { PriceArea = "DK1", ProductId = "b", SupplierId = "s", Forecast = false }, new() { PriceArea = "DK1", ProductId = "a", SupplierId = "t", Forecast = false }, new() { PriceArea = "DK1", ProductId = "a", SupplierId = "s", Forecast = true }, new() { PriceArea = "DK1", ProductId = "a", SupplierId = "s", Forecast = false, CustomerGroupId = "g" }, new() { PriceArea = "DK1", ProductId = "a", SupplierId = "s", Forecast = false, ElectricityPrice = 0.4m }, new() { PriceArea = "DK1", ProductId = "a", SupplierId = "s", Forecast = false, AgreementStart = new DateOnly(2026, 1, 1) }, new() { PriceArea = "DK1", ProductId = "a", SupplierId = "s", Forecast = false, Aggregation = "hour" }, new() { PriceArea = "DK1", ProductId = "a", SupplierId = "s", Forecast = false, Lean = false }, new() { PriceArea = "DK1", ProductId = "a", SupplierId = "s", Forecast = null }];
        foreach (PriceOptions variant in variants) { Assert.False((await client.GetPricesAsync(start, end, variant)).FromCache); }
        Assert.False((await client.GetPricesAsync(start.AddHours(1), end, initial)).FromCache);
        Assert.False((await client.GetPricesAsync(start, end.AddHours(1), initial)).FromCache);
        Assert.Equal(13, calls);
    }

    /// <summary>TC16: rollback before a warm current interval cannot return a cache hit.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T002_TC16_WarmCurrentRollback(bool moveFetchBeforeInterval)
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 20, 0, TimeSpan.Zero));
        string json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "prices-now-live.json"));
        int calls = 0;
        using var handler = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) }; });
        using var service = new StroemService(directory.Path, new Uri("https://example.test"), handler, clock);
        CacheResult<Price> first = await service.GetCurrentPriceAsync(new PriceOptions());
        Assert.False(first.FromCache);
        Assert.True((await service.GetCurrentPriceAsync(new PriceOptions())).FromCache);
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            await connection.OpenAsync();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            // Isolate cache behavior from the separate conservative quota clock-regression guard.
            command.CommandText = "DELETE FROM quota; UPDATE cache SET fetched = CASE WHEN $adjust=1 THEN $earlier ELSE fetched END";
            command.Parameters.AddWithValue("$adjust", moveFetchBeforeInterval ? 1 : 0);
            command.Parameters.AddWithValue("$earlier", clock.GetUtcNow().AddMinutes(-20).UtcTicks);
            await command.ExecuteNonQueryAsync();
        }
        clock.Advance(TimeSpan.FromMinutes(-5).Add(TimeSpan.FromSeconds(-1)));
        CacheResult<Price> result = await service.GetCurrentPriceAsync(new PriceOptions());
        Assert.False(result.FromCache);
        Assert.Equal(2, calls);
    }

    /// <summary>TC16: a catalogue fetched in the future is not fresh after clock rollback.</summary>
    [Fact]
    public async Task T002_TC16_FutureFetchedCatalogue()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 20, 0, TimeSpan.Zero));
        int calls = 0;
        using var handler = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }; });
        using var service = new StroemService(directory.Path, new Uri("https://example.test"), handler, clock);
        await service.GetCompaniesAsync("DK1");
        Assert.True((await service.GetCompaniesAsync("DK1")).FromCache);
        clock.Advance(TimeSpan.FromSeconds(-1));
        Assert.False((await service.GetCompaniesAsync("DK1")).FromCache);
        Assert.Equal(2, calls);
    }

    /// <summary>TC16: future fetch timestamps are rejected for supplier and range caches.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T002_TC16_FutureFetchedOtherCaches(bool suppliers)
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 20, 0, TimeSpan.Zero));
        int calls = 0;
        using var handler = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }; });
        using var service = new StroemService(directory.Path, new Uri("https://example.test"), handler, clock);
        DateTimeOffset start = clock.GetUtcNow().AddDays(1);
        DateTimeOffset end = start.AddDays(1);
        if (suppliers) { await service.GetSuppliersAsync(); }
        else { await service.GetPricesAsync(start, end, new PriceOptions()); }
        clock.Advance(TimeSpan.FromSeconds(-1));
        if (suppliers) { Assert.False((await service.GetSuppliersAsync()).FromCache); }
        else { Assert.False((await service.GetPricesAsync(start, end, new PriceOptions())).FromCache); }
        Assert.Equal(2, calls);
    }

    /// <summary>TC11: a cache read blocked across expiry cannot return a hit.</summary>
    [Fact]
    public async Task T002_TC11_ExpiryDuringReadLock()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 29, 59, TimeSpan.Zero));
        string json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "prices-now-live.json"));
        int calls = 0;
        using var handler = new FakeHandler(_ => { Interlocked.Increment(ref calls); return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) }; });
        using var service = new StroemService(directory.Path, new Uri("https://example.test"), handler, clock);
        await service.GetCurrentPriceAsync(new PriceOptions());
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        await connection.OpenAsync();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "BEGIN EXCLUSIVE";
        await command.ExecuteNonQueryAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<CacheResult<Price>> read = Task.Run(async () => { started.SetResult(); return await service.GetCurrentPriceAsync(new PriceOptions()); });
        await started.Task;
        await Assert.ThrowsAsync<TimeoutException>(() => read.WaitAsync(TimeSpan.FromMilliseconds(250)));
        clock.Advance(TimeSpan.FromSeconds(1));
        command.CommandText = "COMMIT";
        await command.ExecuteNonQueryAsync();
        Assert.False((await read).FromCache);
        Assert.Equal(2, calls);
    }

    /// <summary>TC13: malformed cached DTOs must not be returned as valid data.</summary>
    [Theory]
    [InlineData("companies", "[null]")]
    [InlineData("companies", "[{\"Slug\":\"s\",\"Name\":\"n\",\"Products\":[null]}]")]
    [InlineData("companies", "[{\"Slug\":null,\"Name\":\"n\",\"Products\":[]}]")]
    [InlineData("companies", "[{\"Name\":\"n\",\"Products\":[]}]")]
    [InlineData("suppliers", "[{\"Id\":\"s\",\"Name\":\"n\",\"CustomerGroups\":[null]}]")]
    [InlineData("suppliers", "[{\"Id\":\"s\",\"Name\":\"n\",\"CustomerGroups\":[{\"Id\":null,\"Name\":\"g\"}]}]")]
    [InlineData("price", "{}")]
    [InlineData("price", "{\"Date\":\"invalid\"}")]
    [InlineData("price", "{\"Date\":\"2026-12-18T09:15:00\"}")]
    [InlineData("companies", "[{\"Slug\":\"s\",\"Name\":\"n\",\"Products\":[{\"Id\":null,\"Name\":\"n\"}]}]")]
    [InlineData("suppliers", "[null]")]
    public async Task T002_TC13_InvalidCachePayload(string kind, string payload)
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 20, 0, TimeSpan.Zero));
        string price = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "prices-now-live.json"));
        using var handler = new FakeHandler(request => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("now", StringComparison.Ordinal) ? price : "[]") });
        using var client = new StroemService(directory.Path, new Uri("https://example.test"), handler, clock);
        if (kind == "companies") { await client.GetCompaniesAsync("DK1"); }
        else if (kind == "suppliers") { await client.GetSuppliersAsync(); }
        else { await client.GetCurrentPriceAsync(new PriceOptions()); }
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            await connection.OpenAsync();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE cache SET value=$value";
            command.Parameters.AddWithValue("$value", payload);
            await command.ExecuteNonQueryAsync();
        }
        if (kind == "companies") { await Assert.ThrowsAsync<InvalidDataException>(() => client.GetCompaniesAsync("DK1")); }
        else if (kind == "suppliers") { await Assert.ThrowsAsync<InvalidDataException>(() => client.GetSuppliersAsync()); }
        else { await Assert.ThrowsAsync<InvalidDataException>(() => client.GetCurrentPriceAsync(new PriceOptions())); }
    }

    /// <summary>TC08: null cache payload is not returned as valid fresh data.</summary>
    [Fact]
    public async Task T002_TC08_NullCacheIsFailure()
    {
        using var directory = new TestDirectory();
        using var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var client = new StroemService(directory.Path, new Uri("https://example.test"), handler);
        await client.GetCompaniesAsync("DK1");
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            await connection.OpenAsync();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE cache SET value='null'";
            await command.ExecuteNonQueryAsync();
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetCompaniesAsync("DK1"));
    }

    /// <summary>TC08: a failed cache write leaves the previous entry intact.</summary>
    [Fact]
    public async Task T002_TC08_CacheWriteFailure()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        using var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var client = new StroemService(directory.Path, new Uri("https://example.test"), handler, clock);
        CacheResult<IReadOnlyList<Company>> first = await client.GetCompaniesAsync("DK1");
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            await connection.OpenAsync();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TRIGGER reject_cache BEFORE UPDATE ON cache BEGIN SELECT RAISE(ABORT, 'cache write rejected'); END";
            await command.ExecuteNonQueryAsync();
        }
        clock.Advance(TimeSpan.FromHours(24));
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => client.GetCompaniesAsync("DK1"));
        using var check = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        await check.OpenAsync();
        using Microsoft.Data.Sqlite.SqliteCommand verify = check.CreateCommand();
        verify.CommandText = "SELECT fetched FROM cache WHERE key='companies:DK1'";
        Assert.Equal(first.FetchedAt.UtcTicks, await verify.ExecuteScalarAsync());
    }

    /// <summary>TC05: catalogue and forecast expiry survive reopening.</summary>
    [Fact]
    public async Task T002_TC05_CatalogueAndForecastExpiry()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        int calls = 0;
        using var handler = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }; });
        using var client = new StroemService(directory.Path, new Uri("https://example.test"), handler, clock);
        CacheResult<IReadOnlyList<Company>> catalogue = await client.GetCompaniesAsync("DK1");
        Assert.Equal(clock.GetUtcNow().AddHours(24), catalogue.ExpiresAt);
        var options = new PriceOptions { Forecast = true };
        CacheResult<IReadOnlyList<Price>> forecast = await client.GetPricesAsync(clock.GetUtcNow().AddDays(1), clock.GetUtcNow().AddDays(2), options);
        Assert.Equal(clock.GetUtcNow().AddMinutes(5), forecast.ExpiresAt);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False((await client.GetPricesAsync(new DateTimeOffset(2026, 12, 19, 9, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero), options)).FromCache);
        Assert.True((await client.GetCompaniesAsync("DK1")).FromCache);
        clock.Advance(TimeSpan.FromHours(23).Add(TimeSpan.FromMinutes(55)));
        Assert.False((await client.GetCompaniesAsync("DK1")).FromCache);
        Assert.Equal(4, calls);
    }

    /// <summary>TC05: a future interval returned by the current endpoint is never fresh now.</summary>
    [Fact]
    public async Task T002_TC05_FutureCurrentIsNotCached()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        int calls = 0;
        string json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "prices-now-live.json"));
        using var handler = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) }; });
        using var client = new StroemService(directory.Path, new Uri("https://example.test"), handler, clock);
        await client.GetCurrentPriceAsync(new PriceOptions());
        Assert.False((await client.GetCurrentPriceAsync(new PriceOptions())).FromCache);
        Assert.Equal(2, calls);
    }

    /// <summary>TC05: current cache expires no later than its interval.</summary>
    [Fact]
    public async Task T002_TC05_CurrentExpiry()
    {
        using var directory = new TestDirectory();
        string path = directory.Path;
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 20, 0, TimeSpan.Zero));
        int calls = 0;
        string json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "prices-now-live.json"));
        using var handler = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) }; });
        using var client = new StroemService(path, new Uri("https://example.test"), handler, clock);
        CacheResult<Price> first = await client.GetCurrentPriceAsync(new PriceOptions());
        Assert.Equal(clock.GetUtcNow(), first.FetchedAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 9, 30, 0, TimeSpan.Zero), first.ExpiresAt);
        CacheResult<Price> cached = await client.GetCurrentPriceAsync(new PriceOptions());
        Assert.True(cached.FromCache);
        Assert.Equal(first.FetchedAt, cached.FetchedAt);
        Assert.Equal(first.ExpiresAt, cached.ExpiresAt);
        Assert.Equal(first.Source, cached.Source);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False((await client.GetCurrentPriceAsync(new PriceOptions())).FromCache);
        Assert.Equal(2, calls);
    }
}
