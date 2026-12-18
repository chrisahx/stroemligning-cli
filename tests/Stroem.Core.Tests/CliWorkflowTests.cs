using System.Net;
using System.Text.Json;
using Stroem.Cli;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Offline commands using real cache, quota and profiles.</summary>
public sealed class CliWorkflowTests
{
    private const string Companies =
        """[{"slug":"co","name":"[red]Co[/]","products":[{"id":"var","name":"Variable","productType":"variable"},{"id":"signup","name":"Signup","productType":"fixed","fixedPriceKind":"signup"},{"id":"period","name":"Period","productType":"fixed","fixedPriceKind":"period"}]}]""";
    private const string Suppliers =
        """[{"id":"grid","name":"Grid","priceArea":"DK1","customerGroups":[{"id":"g","name":"Group"}]}]""";

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(respond(request));
    }

    private sealed class Harness : IDisposable
    {
        private readonly TestDirectory _directory = new();
        public string Path => _directory.Path;
        public TimeProvider Clock { get; set; } =
            new TestClock(new DateTimeOffset(2026, 3, 29, 10, 0, 0, TimeSpan.Zero));
        public CancellationToken Token { get; set; }
        public List<string> Requests { get; } = [];
        public Func<HttpRequestMessage, HttpResponseMessage>? Respond { get; set; }

        public async Task<(int Code, string Output, string Error)> Run(params string[] args)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            int code = await CliApplication.RunAsync(
                args.Contains("--database", StringComparer.Ordinal) ? args : [.. args, "--database", Path],
                () =>
                    new Handler(r =>
                    {
                        Requests.Add(r.RequestUri!.PathAndQuery);
                        return Respond?.Invoke(r)
                            ?? new HttpResponseMessage(HttpStatusCode.OK)
                            {
                                Content = new StringContent(
                                    r.RequestUri.AbsolutePath == "/api/companies" ? Companies : Suppliers
                                ),
                            };
                    }),
                output,
                error,
                Clock,
                Token
            );
            return (code, output.ToString(), error.ToString());
        }

        public void Dispose() => _directory.Dispose();
    }

    /// <summary>TC01/07/09: discover via shared cached HTTP and parse stable escaped data.</summary>
    [Fact]
    public async Task T003_TC01_TC07_TC09_Discovery()
    {
        using var h = new Harness();
        (int Code, string Output, string Error) first = await h.Run(
            "companies",
            "search",
            "--search",
            "Variable",
            "--json"
        );
        Assert.True(first.Code == 0, first.Error);
        using var json = JsonDocument.Parse(first.Output);
        Assert.Contains("Variable", json.RootElement.GetProperty("data").ToString(), StringComparison.Ordinal);
        Assert.True(json.RootElement.TryGetProperty("attribution", out _));
        (int Code, string Output, string Error) second = await h.Run("companies", "search", "--json");
        Assert.Equal(0, second.Code);
        Assert.Single(h.Requests);
        Assert.Contains("lean=false", h.Requests[0], StringComparison.Ordinal);
        (int Code, string Output, string Error) table = await h.Run("companies", "search");
        Assert.Equal(0, table.Code);
        Assert.Contains("[red]Co[/]", table.Output, StringComparison.Ordinal);
    }

    /// <summary>TC01/04/12: exact membership and explicit full replacement, no stale settings.</summary>
    [Fact]
    public async Task T003_TC01_TC04_TC12_Selection()
    {
        using var h = new Harness();
        Assert.Equal(0, (await h.Run("companies", "search", "--search", "Signup")).Code);
        (int Code, string Output, string Error) selected = await h.Run(
            "profile",
            "select",
            "--area",
            "DK1",
            "--company",
            "co",
            "--product",
            "signup",
            "--grid",
            "grid",
            "--group",
            "g",
            "--agreement-start",
            "2026-01-01",
            "--fixed-price",
            "0.7",
            "--json"
        );
        Assert.True(selected.Code == 0, selected.Error);
        var store = new ProfileStore(h.Path);
        Profile previous = Assert.IsType<Profile>(store.Read());
        DateTimeOffset? previousUpdated = store.ReadUpdatedAt();
        Assert.Equal(0.7m, previous.FixedPrice);
        Assert.Equal("g", previous.CustomerGroup);
        foreach (
            string[] options in new string[][]
            {
                ["--company", "wrong", "--product", "var", "--grid", "grid"],
                ["--company", "co", "--product", "wrong", "--grid", "grid"],
                ["--company", "co", "--product", "var", "--grid", "grid", "--fixed-price", "1"],
                ["--company", "co", "--product", "signup", "--grid", "grid"],
                ["--company", "co", "--product", "period", "--grid", "grid", "--fixed-price", "1"],
                ["--company", "co", "--product", "var", "--grid", "wrong"],
                ["--company", "co", "--product", "var", "--grid", "grid", "--group", "wrong"],
                ["--company", "co", "--product", "var", "--grid", "grid", "--area", "DK2"],
            }
        )
        {
            string[] areaOptions = options.Contains("--area", StringComparer.Ordinal) ? [] : ["--area", "DK1"];
            Assert.NotEqual(0, (await h.Run(["profile", "select", .. areaOptions, .. options])).Code);
            Assert.Equal(previous, store.Read());
            Assert.Equal(previousUpdated, store.ReadUpdatedAt());
        }
        Assert.Equal(
            0,
            (
                await h.Run(
                    "profile",
                    "select",
                    "--area",
                    "DK1",
                    "--company",
                    "co",
                    "--product",
                    "var",
                    "--grid",
                    "grid"
                )
            ).Code
        );
        Profile next = Assert.IsType<Profile>(store.Read());
        Assert.Null(next.FixedPrice);
        Assert.Null(next.AgreementStart);
        Assert.Null(next.CustomerGroup);
        Assert.Equal(
            0,
            (
                await h.Run(
                    "profile",
                    "select",
                    "--area",
                    "DK1",
                    "--company",
                    "co",
                    "--product",
                    "period",
                    "--grid",
                    "grid"
                )
            ).Code
        );
        (int Code, string Output, string Error) shown = await h.Run("profile", "show", "--json");
        Assert.Equal(0, shown.Code);
        Assert.Contains("period", shown.Output, StringComparison.Ordinal);
        Assert.Equal(3, h.Requests.Count); // DK1 companies, grid, DK2 companies (invalid grid/area).
    }

    /// <summary>TC02/10: reads/clear/help require no transport or HTTP.</summary>
    [Fact]
    public async Task T003_TC02_TC10_ProfileAndHelp()
    {
        using var h = new Harness();
        (int Code, string Output, string Error) shown = await h.Run("profile", "show", "--json");
        Assert.Equal(0, shown.Code);
        Assert.Contains("No provider/agreement selected", shown.Output, StringComparison.Ordinal);
        Assert.Equal(0, (await h.Run("profile", "clear")).Code);
        foreach (
            string[] args in new string[][]
            {
                ["--help"],
                ["profile", "select", "--help"],
                ["prices", "range", "--help"],
                ["grid", "find", "--help"],
            }
        )
        {
            (int Code, string Output, string Error) help = await h.Run(args);
            Assert.True(help.Code == 0, help.Error);
            Assert.Contains("USAGE", help.Output, StringComparison.Ordinal);
        }
        Assert.Empty(h.Requests);
    }

    /// <summary>TC03: location candidates never mutate state; anonymous fallback stays usable.</summary>
    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"id\":\"a\",\"name\":\"A\"},{\"id\":\"b\",\"name\":\"B\"}]")]
    [InlineData("unauthorized")]
    public async Task T003_TC03_GridFallback(string body)
    {
        using var h = new Harness();
        h.Respond = r => new HttpResponseMessage(
            r.RequestUri!.AbsolutePath.EndsWith("find", StringComparison.Ordinal) && body == "unauthorized"
                ? HttpStatusCode.Unauthorized
                : HttpStatusCode.OK
        )
        {
            Content = new StringContent(
                r.RequestUri.AbsolutePath.EndsWith("find", StringComparison.Ordinal) ? body
                : r.RequestUri.AbsolutePath == "/api/companies" ? Companies
                : Suppliers
            ),
        };
        (int Code, string Output, string Error) found = await h.Run("grid", "find", "--postal-code", "8000", "--json");
        if (body == "unauthorized")
        {
            Assert.NotEqual(0, found.Code);
            Assert.Contains("grid list", found.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("key", found.Output, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Equal(0, found.Code);
            Assert.Contains("explicit", found.Output, StringComparison.Ordinal);
        }
        Assert.Null(new ProfileStore(h.Path).Read());
        (int Code, string Output, string Error) listed = await h.Run("grid", "list", "--json");
        Assert.Equal(0, listed.Code);
        Assert.Contains("customerGroups", listed.Output, StringComparison.Ordinal);
        Assert.Contains("DK1", listed.Output, StringComparison.Ordinal);
        Assert.Equal(
            0,
            (
                await h.Run(
                    "profile",
                    "select",
                    "--area",
                    "DK1",
                    "--company",
                    "co",
                    "--product",
                    "var",
                    "--grid",
                    "grid"
                )
            ).Code
        );
        Assert.Equal("grid", new ProfileStore(h.Path).Read()?.SupplierId);
        if (body != "unauthorized")
        {
            Assert.Equal(0, (await h.Run("grid", "find", "--latitude", "56.1", "--longitude", "10.2")).Code);
            Assert.Contains("lat=56.1&long=10.2", h.Requests[^1], StringComparison.Ordinal);
        }
    }

    private const string PriceRow =
        """{"date":"2026-03-29T10:00:00Z","price":{"value":-0.8,"vat":-0.2,"total":-1.0,"unit":"kr/kWh"},"forecast":true,"resolution":"1h","details":{"unknownComponent":null}}""";

    /// <summary>TC02/04/05/07/09: faithful prices and effective options with persisted cache.</summary>
    [Fact]
    public async Task T003_TC02_TC04_TC05_TC07_TC09_Prices()
    {
        using var h = new Harness();
        h.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"price\":" + PriceRow + "}"),
        };
        (int Code, string Output, string Error) reference = await h.Run("prices", "now", "--json");
        Assert.True(reference.Code == 0, reference.Error);
        using (var json = JsonDocument.Parse(reference.Output))
        {
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("selection").ValueKind);
            Assert.Contains(
                "reference-only",
                json.RootElement.GetProperty("warnings").ToString(),
                StringComparison.Ordinal
            );
            Assert.Equal(-1m, json.RootElement.GetProperty("data")[0].GetProperty("total").GetDecimal());
            Assert.True(json.RootElement.GetProperty("data")[0].GetProperty("forecast").GetBoolean());
            Assert.True(
                json.RootElement.GetProperty("data")[0].GetProperty("details").TryGetProperty("unknownComponent", out _)
            );
        }
        var profile = new Profile(
            "co",
            "Co",
            "signup",
            "Signup",
            "fixed",
            "DK1",
            "grid",
            "Grid",
            "g",
            new DateOnly(2026, 1, 1),
            0.7m
        )
        {
            SupplierArea = "DK1",
            ProductArea = "DK1",
        };
        new ProfileStore(h.Path).ReplaceCompleteSelection(profile);
        (int Code, string Output, string Error) selected = await h.Run("prices", "now", "--forecast");
        Assert.Equal(0, selected.Code);
        Assert.Contains("DKK/kWh", selected.Output, StringComparison.Ordinal);
        Assert.Contains("VAT", selected.Output, StringComparison.Ordinal);
        Assert.Contains("-1.0", selected.Output, StringComparison.Ordinal);
        Assert.Contains("forecast", selected.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unknownComponent", selected.Output, StringComparison.Ordinal);
        string query = h.Requests[^1];
        foreach (
            string part in new[]
            {
                "productId=signup",
                "supplierId=grid",
                "customerGroupId=g",
                "electricityPrice=0.7",
                "agreementStart=2026-01-01",
                "forecast=true",
            }
        )
        {
            Assert.Contains(part, query, StringComparison.Ordinal);
        }
        Assert.Equal(0, (await h.Run("prices", "now", "--forecast", "--json")).Code);
        Assert.Equal(2, h.Requests.Count);
        Assert.Equal(0, (await h.Run("profile", "clear")).Code);
        Assert.Null(new ProfileStore(h.Path).Read());
    }

    /// <summary>TC05/06: full ranges, Copenhagen DST days and explicit half-open offsets.</summary>
    [Theory]
    [InlineData("2026-03-29T10:00:00Z", 23)]
    [InlineData("2026-10-25T10:00:00Z", 25)]
    public async Task T003_TC05_TC06_DayRanges(string instant, int hours)
    {
        using var h = new Harness
        {
            Clock = new TestClock(DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture)),
        };
        h.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"prices\":[]}") };
        (int Code, string Output, string Error) today = await h.Run("prices", "today", "--json");
        Assert.True(today.Code == 0, today.Error);
        string query = Uri.UnescapeDataString(h.Requests[^1]);
        Assert.Contains("lean=false", query, StringComparison.Ordinal);
        string from = query.Split("from=")[1].Split('&')[0];
        string to = query.Split("to=")[1].Split('&')[0];
        Assert.Equal(
            hours,
            (
                DateTimeOffset.Parse(to, System.Globalization.CultureInfo.InvariantCulture)
                - DateTimeOffset.Parse(from, System.Globalization.CultureInfo.InvariantCulture)
            ).TotalHours
        );
        (int Code, string Output, string Error) tomorrow = await h.Run("prices", "tomorrow", "--forecast", "--json");
        Assert.Equal(0, tomorrow.Code);
        Assert.Contains("unpublished", tomorrow.Output, StringComparison.Ordinal);
        Assert.Contains("forecast=true", h.Requests[^1], StringComparison.Ordinal);
        Assert.Contains("from=" + to, Uri.UnescapeDataString(h.Requests[^1]), StringComparison.Ordinal);
        h.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "{\"prices\":["
                    + PriceRow
                    + ","
                    + PriceRow.Replace("10:00:00", "11:00:00", StringComparison.Ordinal)
                    + "]}"
            ),
        };
        (int Code, string Output, string Error) range = await h.Run(
            "prices",
            "range",
            "--from",
            "2026-03-29T12:00:00+02:00",
            "--to",
            "2026-03-29T13:00:00+02:00",
            "--json"
        );
        Assert.Equal(0, range.Code);
        using var json = JsonDocument.Parse(range.Output);
        Assert.Equal(1, json.RootElement.GetProperty("data").GetArrayLength());
        int count = h.Requests.Count;
        foreach (
            string[] args in new string[][]
            {
                ["--from", "2026-03-29", "--to", "2026-03-30"],
                ["--from", "2026-03-29T12:00:00", "--to", "2026-03-30T12:00:00Z"],
                ["--from", "2026-03-30T12:00:00Z", "--to", "2026-03-29T12:00:00Z"],
            }
        )
        {
            Assert.NotEqual(0, (await h.Run(["prices", "range", .. args])).Code);
        }
        Assert.Equal(count, h.Requests.Count);
    }

    /// <summary>TC08/09: errors are actionable, JSON stays parseable and quotas survive invocations.</summary>
    [Theory]
    [InlineData(429, "Retry after")]
    [InlineData(401, "unsupported")]
    [InlineData(500, "HTTP 500")]
    public async Task T003_TC08_TC09_Errors(int status, string message)
    {
        using var h = new Harness();
        h.Respond = _ =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)status);
            response.Headers.TryAddWithoutValidation("Retry-After", "600");
            return response;
        };
        (int Code, string Output, string Error) first = await h.Run("companies", "search", "--json");
        Assert.NotEqual(0, first.Code);
        using var json = JsonDocument.Parse(first.Output);
        Assert.Contains(
            message,
            json.RootElement.GetProperty("error").GetProperty("message").GetString(),
            StringComparison.OrdinalIgnoreCase
        );
        Assert.DoesNotContain("Exception", first.Output, StringComparison.Ordinal);
        if (status == 429)
        {
            (int Code, string Output, string Error) second = await h.Run("companies", "search");
            Assert.NotEqual(0, second.Code);
            Assert.Contains("2026-03-29T10:10:00", second.Error, StringComparison.Ordinal);
            Assert.Single(h.Requests);
        }
    }

    /// <summary>TC08: cancellation, timeout, invalid arguments and storage failures are controlled.</summary>
    [Fact]
    public async Task T003_TC08_CancellationAndInvalid()
    {
        using var h = new Harness { Token = new CancellationToken(true) };
        (int Code, string Output, string Error) cancelled = await h.Run("companies", "search");
        Assert.NotEqual(0, cancelled.Code);
        Assert.Contains("cancelled", cancelled.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(h.Requests);
        h.Token = CancellationToken.None;
        h.Respond = _ => throw new TaskCanceledException();
        (int Code, string Output, string Error) timeout = await h.Run("companies", "search");
        Assert.NotEqual(0, timeout.Code);
        Assert.Contains("deadline", timeout.Error, StringComparison.OrdinalIgnoreCase);
        (int Code, string Output, string Error) invalid = await h.Run("prices", "range", "--bogus");
        Assert.NotEqual(0, invalid.Code);
        Assert.Contains("help", invalid.Error, StringComparison.OrdinalIgnoreCase);
        string broken = System.IO.Path.Combine(h.Path, "nested.db");
        (int Code, string Output, string Error) storage = await h.Run("profile", "show", "--database", broken);
        Assert.NotEqual(0, storage.Code);
    }

    /// <summary>TC04/08/12: no implicit area or ignored options; bad inputs preserve selection.</summary>
    [Fact]
    public async Task T003_TC04_TC08_TC12_ExplicitOptions()
    {
        using var h = new Harness();
        foreach (
            string[] args in new string[][]
            {
                ["profile", "select", "--company", "co", "--product", "var", "--grid", "grid"],
                ["profile", "show", "--fixed-price", "1"],
                ["companies", "search", "--forecast"],
                ["grid", "list", "--from", "2026-03-29T00:00:00Z"],
                ["prices", "now", "--product", "ignored"],
            }
        )
        {
            (int Code, string Output, string Error) result = await h.Run(args);
            Assert.NotEqual(0, result.Code);
            Assert.NotEmpty(result.Error);
        }
        Assert.Null(new ProfileStore(h.Path).Read());
        Assert.Empty(h.Requests);
    }

    /// <summary>TC12: changed verified IDs/settings replace atomically; corrupt prior row is preserved.</summary>
    [Theory]
    [InlineData("blob")]
    [InlineData("json")]
    [InlineData("timestamp")]
    public async Task T003_TC12_ChangedSelectionAndCorruptRow(string corruptKind)
    {
        using var h = new Harness();
        var old = new Profile(
            "old",
            "Old",
            "old-product",
            "Old",
            "variable",
            "DK1",
            "old-grid",
            "Old",
            null,
            null,
            null
        )
        {
            SupplierArea = "DK1",
            ProductArea = "DK1",
        };
        var store = new ProfileStore(h.Path);
        store.Save(old);
        h.Respond = r => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                r.RequestUri!.AbsolutePath == "/api/companies"
                    ? Companies.Replace("\"co\"", "\"new\"", StringComparison.Ordinal)
                    : Suppliers
                        .Replace("grid", "new-grid", StringComparison.Ordinal)
                        .Replace("DK1", "DK2", StringComparison.Ordinal)
            ),
        };
        string[] selection =
        [
            "profile",
            "select",
            "--area",
            "DK2",
            "--company",
            "new",
            "--product",
            "signup",
            "--grid",
            "new-grid",
            "--group",
            "g",
            "--agreement-start",
            "2026-02-01",
            "--fixed-price",
            "-0.1",
        ];
        Assert.Equal(0, (await h.Run(selection)).Code);
        Profile next = Assert.IsType<Profile>(store.Read());
        Assert.Equal("new", next.CompanySlug);
        Assert.Equal("new-grid", next.SupplierId);
        Assert.Equal("DK2", next.PriceArea);
        Assert.Equal("g", next.CustomerGroup);
        Assert.Equal(new DateOnly(2026, 2, 1), next.AgreementStart);
        Assert.Equal(-0.1m, next.FixedPrice);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={h.Path};Pooling=False");
        await connection.OpenAsync();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        if (corruptKind == "blob")
        {
            command.CommandText = "UPDATE profile SET value=x'7B7D'";
        }
        else if (corruptKind == "json")
        {
            command.CommandText = "UPDATE profile SET value='not-json'";
        }
        else
        {
            command.CommandText = "UPDATE profile SET updated=-1";
        }
        await command.ExecuteNonQueryAsync();
        command.CommandText = "SELECT typeof(value) || ':' || hex(value) || ':' || quote(updated) FROM profile";
        object? before = await command.ExecuteScalarAsync();
        Assert.NotEqual(0, (await h.Run(selection)).Code);
        Assert.Equal(before, await command.ExecuteScalarAsync());
    }

    /// <summary>TC01/04/12: cross-company products and missing type metadata cannot be selected.</summary>
    [Theory]
    [InlineData("other-product", "co")]
    [InlineData("var", "unknown")]
    public async Task T003_TC01_TC04_TC12_CatalogueValidation(string product, string company)
    {
        using var h = new Harness();
        string companies =
            Companies.TrimEnd(']')
            + ","
            + """{"slug":"other","name":"Other","products":[{"id":"other-product","name":"Other","productType":"variable"}]},{"slug":"unknown","name":"Unknown","products":[{"id":"var","name":"Unknown"}]}]""";
        h.Respond = r => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(r.RequestUri!.AbsolutePath == "/api/companies" ? companies : Suppliers),
        };
        (int Code, string Output, string Error) result = await h.Run(
            "profile",
            "select",
            "--area",
            "DK1",
            "--company",
            company,
            "--product",
            product,
            "--grid",
            "grid"
        );
        Assert.NotEqual(0, result.Code);
        Assert.Null(new ProfileStore(h.Path).Read());
        Assert.NotEmpty(result.Error);
    }

    /// <summary>TC07/10: even help with JSON is a parseable envelope and never creates transport.</summary>
    [Fact]
    public async Task T003_TC07_TC10_JsonHelpNoTransport()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = await CliApplication.RunAsync(
            ["prices", "range", "--help", "--json"],
            () => throw new InvalidOperationException("Help must not create transport"),
            output,
            error
        );
        Assert.Equal(0, code);
        using var json = JsonDocument.Parse(output.ToString());
        Assert.Contains(
            "--from",
            json.RootElement.GetProperty("data").GetProperty("text").GetString(),
            StringComparison.Ordinal
        );
        Assert.Empty(error.ToString());
    }

    private sealed class WaitingHandler(TaskCompletionSource started) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    /// <summary>TC08: cancellation propagates through the real coordinated HTTP path.</summary>
    [Fact]
    public async Task T003_TC08_InFlightCancellation()
    {
        using var directory = new TestDirectory();
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Task<int> run = CliApplication.RunAsync(
            ["companies", "search", "--database", directory.Path],
            () => new WaitingHandler(started),
            output,
            error,
            cancellationToken: cancellation.Token
        );
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cancellation.CancelAsync();
        Assert.Equal(130, await run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("cancelled", error.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(output.ToString());
    }

    /// <summary>TC04/05/07: invariant numbers with confirmed future and unknown full components.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T003_TC04_TC05_TC07_InvariantFuture(bool structured)
    {
        using var h = new Harness();
        System.Globalization.CultureInfo previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("da-DK");
            Assert.Equal(
                0,
                (
                    await h.Run(
                        "profile",
                        "select",
                        "--area",
                        "DK1",
                        "--company",
                        "co",
                        "--product",
                        "signup",
                        "--grid",
                        "grid",
                        "--fixed-price",
                        "0.7",
                        "--agreement-start",
                        "2026-01-01"
                    )
                ).Code
            );
            string row = PriceRow
                .Replace("2026-03-29", "2026-03-30", StringComparison.Ordinal)
                .Replace("true", "false", StringComparison.Ordinal)
                .Replace("\"vat\":-0.2", "\"vat\":null", StringComparison.Ordinal);
            h.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"prices\":[" + row + "]}"),
            };
            (int Code, string Output, string Error) result = await h.Run(
                structured ? ["prices", "tomorrow", "--json"] : ["prices", "tomorrow"]
            );
            Assert.Equal(0, result.Code);
            if (structured)
            {
                using var json = JsonDocument.Parse(result.Output);
                JsonElement price = json.RootElement.GetProperty("data")[0];
                Assert.False(price.GetProperty("forecast").GetBoolean());
                Assert.Equal(JsonValueKind.Null, price.GetProperty("vat").ValueKind);
                Assert.Equal(-0.8m, price.GetProperty("value").GetDecimal());
            }
            else
            {
                Assert.Contains("-0.8", result.Output, StringComparison.Ordinal);
                Assert.Contains("unknown", result.Output, StringComparison.Ordinal);
                Assert.Contains("confirmed", result.Output, StringComparison.Ordinal);
            }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }
}
