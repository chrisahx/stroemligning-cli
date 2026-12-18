using System.Net;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Grid lookup tests.</summary>
public sealed class FindTests
{
    /// <summary>TC02: lookup preserves matches, encodes values and rejects invalid input.</summary>
    [Fact]
    public async Task T001_TC02_Find()
    {
        var paths = new List<string>();
        using var handler = new FakeHandler(request =>
        {
            paths.Add(request.RequestUri!.PathAndQuery);
            string json = paths.Count switch
            {
                1 => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "suppliers-find-verified.json")),
                2 => "[]",
                _ => "[{\"id\":\"a\",\"name\":\"A\"},{\"id\":\"b\",\"name\":\"B\"}]"
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test") };
        var client = new StroemClient(http);
        IReadOnlyList<Supplier> one = await client.FindSuppliersAsync(postalCode: "2100");
        Assert.Equal("radius_c", Assert.Single(one).Id);
        Assert.Empty(await client.FindSuppliersAsync(latitude: 55.5m, longitude: 12.5m));
        Assert.Equal(2, (await client.FindSuppliersAsync(postalCode: "2 100")).Count);
        Assert.Contains("postalCode=2%20100", paths[2], StringComparison.Ordinal);
        Assert.Contains("lat=55.5&long=12.5", paths[1], StringComparison.Ordinal);
        await Assert.ThrowsAsync<ArgumentException>(() => client.FindSuppliersAsync(latitude: 55m));
        await Assert.ThrowsAsync<ArgumentException>(() => client.FindSuppliersAsync());
        await Assert.ThrowsAsync<ArgumentException>(() => client.FindSuppliersAsync(postalCode: "2100", latitude: 55m, longitude: 12m));
        Assert.Equal(3, paths.Count);
    }
}
