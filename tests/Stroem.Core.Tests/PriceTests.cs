using System.Globalization;
using System.Net;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Price contracts.</summary>
public sealed class PriceTests
{
    /// <summary>TC03 and TC08: full and lean prices, including exclusive range end.</summary>
    [Fact]
    public async Task T001_TC03_TC08_Prices()
    {
        var paths = new List<string>();
        using var handler = new FakeHandler(request =>
        {
            paths.Add(request.RequestUri!.PathAndQuery);
            string json = paths.Count == 1
                ? File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "prices-now-live.json"))
                : "[{\"date\":\"2026-12-17T00:00:00Z\",\"price\":-0.123,\"resolution\":\"15m\",\"forecast\":true},{\"date\":\"2026-12-17T00:15:00Z\",\"price\":1.2,\"resolution\":\"15m\"}]";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        Price now = await client.GetCurrentPriceAsync(new PriceOptions { PriceArea = "DK1" });
        Assert.Equal(1.415865m, now.Value);
        Assert.Equal(0.353966m, now.Vat);
        Assert.Equal(1.769831m, now.Total);
        Assert.Equal("kr/kWh", now.Unit);
        Assert.Equal("15m", now.Resolution);
        Assert.True(now.Details.HasValue);
        Assert.Equal(1.292865m, now.Details.Value.GetProperty("electricity").GetProperty("value").GetDecimal());
        Assert.DoesNotContain("productId=", paths[0], StringComparison.Ordinal);
        Assert.DoesNotContain("supplierId=", paths[0], StringComparison.Ordinal);
        Assert.DoesNotContain("forecast=", paths[0], StringComparison.Ordinal);
        var start = DateTimeOffset.Parse("2026-12-17T00:00:00Z", CultureInfo.InvariantCulture);
        DateTimeOffset end = start.AddMinutes(15);
        IReadOnlyList<Price> range = await client.GetPricesAsync(start, end, new PriceOptions { PriceArea = "DK1" });
        Price item = Assert.Single(range);
        Assert.Equal(-0.123m, item.LeanPrice);
        Assert.Null(item.Value);
        Assert.True(item.Forecast);
        Assert.Null(item.Details);
        Assert.Null(item.Unit);
        Assert.Equal(start, item.Date);
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetPricesAsync(start, start, new PriceOptions { PriceArea = "DK1" }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetPricesAsync(end, start, new PriceOptions { PriceArea = "DK1" }));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetPricesAsync(start, end, new PriceOptions { PriceArea = "DK3" }));
        Assert.Equal(2, paths.Count);
    }

    /// <summary>TC03 and TC07: the captured range parses; malformed shapes are typed failures.</summary>
    [Fact]
    public async Task T001_TC03_TC07_RealRangeAndInvalidShape()
    {
        int calls = 0;
        using var handler = new FakeHandler(_ =>
        {
            calls++;
            string content = calls == 1 ? File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "prices-range-verified.json")) : "{}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        var start = new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero);
        IReadOnlyList<Price> prices = await client.GetPricesAsync(start, start.AddHours(1), new PriceOptions());
        Assert.Equal(4, prices.Count);
        Assert.Equal(1.183728m, prices[0].LeanPrice);
        Assert.Null(prices[0].Value);
        await Assert.ThrowsAsync<ApiException>(() => client.GetCurrentPriceAsync(new PriceOptions()));
        await Assert.ThrowsAsync<ApiException>(() => client.GetPricesAsync(start, start.AddHours(1), new PriceOptions()));
    }

    /// <summary>TC03: full range responses retain VAT, units and optional components.</summary>
    [Fact]
    public async Task T001_TC03_FullRange()
    {
        string? query = null;
        using var handler = new FakeHandler(request =>
        {
            query = request.RequestUri!.Query;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"prices\":[{\"date\":\"2026-01-01T00:00:00Z\",\"price\":{\"value\":-0.1,\"vat\":-0.025,\"total\":-0.125,\"unit\":\"kr/kWh\"},\"resolution\":\"1h\",\"details\":{\"electricity\":{\"value\":-0.1}}}]}") };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Price price = Assert.Single(await client.GetPricesAsync(start, start.AddHours(1), new PriceOptions { Lean = false, Aggregation = "1h" }));
        Assert.Equal(-0.1m, price.Value);
        Assert.Equal(-0.025m, price.Vat);
        Assert.Equal(-0.125m, price.Total);
        Assert.Equal("kr/kWh", price.Unit);
        Assert.True(price.Details.HasValue);
        Assert.Contains("lean=false", query, StringComparison.Ordinal);
        Assert.Contains("aggregation=1h", query, StringComparison.Ordinal);
    }

    /// <summary>TC12: offsetless and date-only timestamps are rejected in current and range responses.</summary>
    [Theory]
    [InlineData("2026-01-01T00:00:00", true)]
    [InlineData("2026-01-01T00:00:00", false)]
    [InlineData("2026-01-01", true)]
    [InlineData("2026-01-01", false)]
    public async Task T001_TC12_RejectAmbiguousDates(string date, bool current)
    {
        using var handler = new FakeHandler(request =>
        {
            string row = $"{{\"date\":\"{date}\",\"price\":1}}";
            string json = request.RequestUri!.AbsolutePath.EndsWith("/now", StringComparison.Ordinal) ? $"{{\"price\":{row}}}" : $"[{row}]";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        var start = new DateTimeOffset(2025, 12, 31, 22, 0, 0, TimeSpan.Zero);
        if (current) { await Assert.ThrowsAsync<ApiException>(() => client.GetCurrentPriceAsync(new PriceOptions())); }
        else { await Assert.ThrowsAsync<ApiException>(() => client.GetPricesAsync(start, start.AddHours(4), new PriceOptions())); }
    }

    /// <summary>TC12: explicit UTC and signed offsets preserve the same absolute instant.</summary>
    [Theory]
    [InlineData("2026-01-01T00:00:00Z")]
    [InlineData("2026-01-01T00:00Z")]
    [InlineData("2026-01-01T00:00:00.123Z")]
    [InlineData("2026-01-01T01:00:00+01:00")]
    [InlineData("2025-12-31T19:00:00-05:00")]
    public async Task T001_TC12_ExplicitOffsets(string date)
    {
        using var handler = new FakeHandler(request =>
        {
            string row = $"{{\"date\":\"{date}\",\"price\":1}}";
            string json = request.RequestUri!.AbsolutePath.EndsWith("/now", StringComparison.Ordinal) ? $"{{\"price\":{row}}}" : $"[{row}]";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var expected = DateTimeOffset.Parse(date, CultureInfo.InvariantCulture);
        Assert.Equal(expected, (await client.GetCurrentPriceAsync(new PriceOptions())).Date);
        Assert.Equal(expected, Assert.Single(await client.GetPricesAsync(start, start.AddHours(1), new PriceOptions())).Date);
    }

    /// <summary>TC14: wrong-typed optional monetary and forecast fields are malformed on both routes.</summary>
    [Theory]
    [InlineData("value", "false", true)]
    [InlineData("vat", "\"0.25\"", true)]
    [InlineData("total", "{}", true)]
    [InlineData("forecast", "\"true\"", true)]
    [InlineData("value", "false", false)]
    [InlineData("vat", "\"0.25\"", false)]
    [InlineData("total", "{}", false)]
    [InlineData("forecast", "\"true\"", false)]
    public async Task T001_TC14_RejectWrongTypes(string field, string invalid, bool current)
    {
        string amount = field == "forecast" ? "{}" : $"{{\"{field}\":{invalid}}}";
        string forecast = field == "forecast" ? $",\"forecast\":{invalid}" : "";
        string row = $"{{\"date\":\"2026-01-01T00:00:00Z\",\"price\":{amount}{forecast}}}";
        string json = current ? $"{{\"price\":{row}}}" : $"{{\"prices\":[{row}]}}";
        using var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        if (current) { await Assert.ThrowsAsync<ApiException>(() => client.GetCurrentPriceAsync(new PriceOptions())); }
        else { await Assert.ThrowsAsync<ApiException>(() => client.GetPricesAsync(start, start.AddHours(1), new PriceOptions { Lean = false })); }
    }

    /// <summary>TC14: absent and explicit null remain unknown; valid signed decimals and boolean flags survive.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T001_TC14_UnknownAndValidValues(bool current)
    {
        string first = "{\"date\":\"2026-01-01T00:00:00Z\",\"price\":{\"value\":null,\"vat\":null,\"total\":null},\"forecast\":null}";
        string second = "{\"date\":\"2026-01-01T00:15:00Z\",\"price\":{\"value\":-1.25,\"vat\":0,\"total\":-1.25},\"forecast\":false}";
        string third = "{\"date\":\"2026-01-01T00:30:00Z\",\"price\":{},\"forecast\":true}";
        int calls = 0;
        using var handler = new FakeHandler(_ =>
        {
            string row = calls++ switch { 0 => first, 1 => second, _ => third };
            string json = current ? $"{{\"price\":{row}}}" : $"{{\"prices\":[{row}]}}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        async Task<Price> GetPrice() => current ? await client.GetCurrentPriceAsync(new PriceOptions()) : Assert.Single(await client.GetPricesAsync(start, start.AddHours(1), new PriceOptions { Lean = false }));
        Price unknown = await GetPrice();
        Assert.Null(unknown.Value); Assert.Null(unknown.Vat); Assert.Null(unknown.Total); Assert.Null(unknown.Forecast);
        Price valid = await GetPrice();
        Assert.Equal(-1.25m, valid.Value); Assert.Equal(0m, valid.Vat); Assert.Equal(-1.25m, valid.Total); Assert.False(valid.Forecast);
        Price absent = await GetPrice();
        Assert.Null(absent.Value); Assert.Null(absent.Vat); Assert.Null(absent.Total); Assert.True(absent.Forecast);
    }

    /// <summary>TC14: related typed price fields reject incompatible types, while null optional strings remain unknown.</summary>
    [Theory]
    [InlineData("\"resolution\":42", false)]
    [InlineData("\"unit\":false", true)]
    public async Task T001_TC14_OtherTypedFields(string field, bool inAmount)
    {
        string amount = inAmount ? $"{{{field}}}" : "{}";
        string extra = inAmount ? "" : $",{field}";
        string json = $"{{\"price\":{{\"date\":\"2026-01-01T00:00:00Z\",\"price\":{amount}{extra}}}}}";
        using var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        await Assert.ThrowsAsync<ApiException>(() => client.GetCurrentPriceAsync(new PriceOptions()));
    }

    /// <summary>TC14: absent forecast and optional null strings remain unknown.</summary>
    [Fact]
    public async Task T001_TC14_AbsentForecast()
    {
        using var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"price\":{\"date\":\"2026-01-01T00:00:00Z\",\"price\":{\"unit\":null},\"resolution\":null}}") });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        Price price = await client.GetCurrentPriceAsync(new PriceOptions());
        Assert.Null(price.Forecast); Assert.Null(price.Unit); Assert.Null(price.Resolution);
    }

    /// <summary>TC04: values are encoded independently of current culture.</summary>
    [Fact]
    public async Task T001_TC04_Query()
    {
        string? query = null;
        using var handler = new FakeHandler(request =>
        {
            query = request.RequestUri!.Query;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("da-DK");
            await client.GetPricesAsync(new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.FromHours(1)), new DateTimeOffset(2026, 1, 1, 2, 0, 0, TimeSpan.FromHours(1)), new PriceOptions { PriceArea = "DK2", ProductId = "a&b /", SupplierId = "s?x", CustomerGroupId = "g+1", ElectricityPrice = 1.25m, AgreementStart = new DateOnly(2025, 2, 3), Forecast = true });
        }
        finally { CultureInfo.CurrentCulture = previous; }
        Assert.Contains("productId=a%26b%20%2F", query, StringComparison.Ordinal);
        Assert.Contains("supplierId=s%3Fx", query, StringComparison.Ordinal);
        Assert.Contains("customerGroupId=g%2B1", query, StringComparison.Ordinal);
        Assert.Contains("electricityPrice=1.25", query, StringComparison.Ordinal);
        Assert.Contains("agreementStart=2025-02-03", query, StringComparison.Ordinal);
        Assert.Contains("priceArea=DK2", query, StringComparison.Ordinal);
        Assert.Contains("forecast=true", query, StringComparison.Ordinal);
        Assert.Contains("2026-01-01T00%3A00%3A00", query, StringComparison.Ordinal);
    }
}
