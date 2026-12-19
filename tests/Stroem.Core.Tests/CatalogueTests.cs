using System.Net;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Catalogue contract.</summary>
public sealed class CatalogueTests
{
    /// <summary>TC01.</summary>
    [Fact]
    public async Task T001_TC01_CataloguesAreAnonymousAndPreserveIdentities()
    {
        var paths = new List<string>();
        using var handler = new FakeHandler(request =>
        {
            Assert.Null(request.Headers.Authorization);
            Assert.NotEmpty(request.Headers.UserAgent);
            paths.Add(request.RequestUri!.AbsolutePath);
            string fixture = request.RequestUri.AbsolutePath.EndsWith("companies", StringComparison.Ordinal)
                ? "companies-live.json" : "suppliers-live.json";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture))) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        IReadOnlyList<Company> companies = await client.GetCompaniesAsync("DK1");
        IReadOnlyList<Supplier> suppliers = await client.GetSuppliersAsync();
        Assert.Equal("nrgi", companies[0].Slug);
        Assert.Equal("nrgi_time", companies[0].Products[0].Id);
        Assert.Equal("aal_el-net_c", suppliers[0].Id);
        Assert.Equal("c", suppliers[0].CustomerGroups![0].Id);
        Assert.Equal("DK1", suppliers[0].PriceArea);
        Assert.Equal("Aal El-Net A M B A", suppliers[0].CompanyName);
        Assert.True(suppliers[0].CustomerGroups![0].Default);
        Assert.Equal(19.95m, suppliers[0].CustomerGroups![0].CurrentMonthlySubscriptionPrice);
        Assert.Equal("/api/companies", paths[0]);
        Assert.Equal("/api/suppliers", paths[1]);
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetCompaniesAsync("invalid"));
        Assert.Equal(2, paths.Count);
    }
    /// <summary>TC07: syntactically valid but incomplete catalogue identities are rejected.</summary>
    [Fact]
    public async Task T001_TC07_MissingIdentity()
    {
        using var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"name\":\"Bad\",\"products\":[]}]") });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        await Assert.ThrowsAsync<ApiException>(() => client.GetCompaniesAsync("DK1"));
    }

    /// <summary>TC07: required identity values cannot be null.</summary>
    [Fact]
    public async Task T001_TC07_NullIdentity()
    {
        using var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"slug\":null,\"name\":\"Bad\",\"products\":[]}]") });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        await Assert.ThrowsAsync<ApiException>(() => client.GetCompaniesAsync("DK1"));
    }

    /// <summary>TC13: null catalogue entries at any supported nesting level are rejected.</summary>
    [Theory]
    [InlineData("companies", "[null]")]
    [InlineData("companies", "[{\"slug\":\"x\",\"name\":\"X\",\"products\":[null]}]")]
    [InlineData("suppliers", "[null]")]
    [InlineData("find", "[null]")]
    [InlineData("suppliers", "[{\"id\":\"s\",\"name\":\"S\",\"customerGroups\":[null]}]")]
    [InlineData("find", "[{\"id\":\"s\",\"name\":\"S\",\"customerGroups\":[null]}]")]
    public async Task T001_TC13_RejectNullElements(string route, string json)
    {
        using var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        if (route == "companies") { await Assert.ThrowsAsync<ApiException>(() => client.GetCompaniesAsync("DK1")); }
        else if (route == "suppliers") { await Assert.ThrowsAsync<ApiException>(() => client.GetSuppliersAsync()); }
        else { await Assert.ThrowsAsync<ApiException>(() => client.FindSuppliersAsync(postalCode: "2100")); }
    }

    /// <summary>TC13: optional customer groups may be omitted on lookup matches.</summary>
    [Fact]
    public async Task T001_TC13_OptionalGroups()
    {
        using var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"id\":\"s\",\"name\":\"S\"}]") });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        Assert.Null(Assert.Single(await client.FindSuppliersAsync(postalCode: "2100")).CustomerGroups);
    }

    /// <summary>TC01: caller-configured authorization cannot leak through the anonymous client.</summary>
    [Fact]
    public async Task T001_TC01_RejectsDefaultAuthorization()
    {
        int calls = 0;
        using var handler = new FakeHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK); });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "not-a-real-secret");
        var client = new StroemClient(http);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetCompaniesAsync("DK1"));
        Assert.Equal(0, calls);
    }

}

internal sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(respond(request));
}
