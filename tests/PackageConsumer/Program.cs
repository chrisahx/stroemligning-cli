using System.Net;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Stroem.Core;

// Validate that package-only consumers receive source debugging metadata too.
using (var assembly = File.OpenRead(typeof(StroemClient).Assembly.Location))
using (var pe = new PEReader(assembly))
{
    var entry = pe.ReadDebugDirectory().Single(e => e.Type == DebugDirectoryEntryType.EmbeddedPortablePdb);
    using var symbols = pe.ReadEmbeddedPortablePdbDebugDirectoryData(entry);
    var metadata = symbols.GetMetadataReader();
    var sourceLinkKind = new Guid("CC110556-A091-4D38-9FEC-25AB9A351A6A");
    var sourceLink = metadata
        .CustomDebugInformation.Select(metadata.GetCustomDebugInformation)
        .Single(info => metadata.GetGuid(info.Kind) == sourceLinkKind);
    var json = System.Text.Encoding.UTF8.GetString(metadata.GetBlobBytes(sourceLink.Value));
    if (!json.Contains("https://raw.githubusercontent.com/chrisahx/stroemligning-cli/", StringComparison.Ordinal))
        throw new InvalidOperationException("Missing repository SourceLink mapping.");
}

// Package-only integration fixture: copied outside the repository by smoke-core.sh.
// This fake transport cannot contact the API, and rejects authentication/unknown paths.
using var http = new HttpClient(new FakeApi()) { BaseAddress = new Uri("https://offline.invalid") };
var client = new StroemClient(http);
var companies = await client.GetCompaniesAsync("DK1");
if (companies.Count != 1 || companies[0].Products[0].Id != "example-product")
    throw new InvalidOperationException("Package catalogue contract failed.");
var prices = await client.GetPricesAsync(
    DateTimeOffset.Parse("2026-12-17T00:00:00Z"),
    DateTimeOffset.Parse("2026-12-17T00:15:00Z"),
    new PriceOptions
    {
        PriceArea = "DK1",
        Lean = false,
        Forecast = false,
    }
);
if (prices.Count != 1 || prices[0].Value != -1m || prices[0].Total != -1.25m)
    throw new InvalidOperationException("Package price/VAT/half-open contract failed.");
Console.WriteLine("Independent Stroem.Core package consumer passed (offline)");

sealed class FakeApi : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        if (request.Headers.Authorization is not null || request.Method != HttpMethod.Get)
            throw new InvalidOperationException("Only anonymous GET supported.");
        string body = request.RequestUri?.AbsolutePath switch
        {
            "/api/companies" => """
                [{"slug":"example","name":"Example","products":[{"id":"example-product","name":"Example agreement"}]}]
                """,
            "/api/prices" => """
                {"prices":[
                  {"date":"2026-12-17T00:00:00Z","price":{"value":-1,"vat":-0.25,"total":-1.25},"resolution":"15m","forecast":false},
                  {"date":"2026-12-17T00:15:00Z","price":{"value":0,"vat":0,"total":0},"resolution":"15m","forecast":false}
                ]}
                """,
            _ => throw new InvalidOperationException("Unexpected API route."),
        };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
