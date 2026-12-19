using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stroem.Core;

/// <summary>Anonymous API client.</summary>
/// <param name="httpClient">Transport with base address.</param>
/// <param name="clock">Optional time source.</param>
public sealed class StroemClient(HttpClient httpClient, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true };

    /// <summary>Quota deadlines can be imported and exported for external coordination.</summary>
    public QuotaPolicy Quota { get; } = new(clock);

    /// <summary>Lists companies for a region.</summary>
    public Task<IReadOnlyList<Company>> GetCompaniesAsync(string region, CancellationToken cancellationToken = default)
    {
        if (region is not ("DK1" or "DK2")) { throw new ArgumentException("Region must be DK1 or DK2.", nameof(region)); }
        return GetAsync<Company>($"/api/companies?region={Uri.EscapeDataString(region)}&lean=true", cancellationToken);
    }
    /// <summary>Lists companies with detailed agreement metadata for a region.</summary>
    public Task<IReadOnlyList<Company>> GetCompanyDetailsAsync(string region, CancellationToken cancellationToken = default)
    {
        if (region is not ("DK1" or "DK2")) { throw new ArgumentException("Region must be DK1 or DK2.", nameof(region)); }
        return GetAsync<Company>($"/api/companies?region={Uri.EscapeDataString(region)}&lean=false", cancellationToken);
    }
    /// <summary>Lists grid suppliers.</summary>
    public Task<IReadOnlyList<Supplier>> GetSuppliersAsync(CancellationToken cancellationToken = default) => GetAsync<Supplier>("/api/suppliers", cancellationToken);

    /// <summary>Locates grid suppliers by postal code or coordinates.</summary>
    public Task<IReadOnlyList<Supplier>> FindSuppliersAsync(string? postalCode = null, decimal? latitude = null, decimal? longitude = null, CancellationToken cancellationToken = default)
    {
        string query = LocationQuery(postalCode, latitude, longitude);
        return GetAsync<Supplier>($"/api/suppliers/find?{query}", cancellationToken);
    }

    private static string LocationQuery(string? postalCode, decimal? latitude, decimal? longitude)
    {
        if (!string.IsNullOrWhiteSpace(postalCode) && latitude is null && longitude is null)
        {
            return $"postalCode={Uri.EscapeDataString(postalCode)}";
        }
        if (string.IsNullOrWhiteSpace(postalCode) && latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180)
        {
            return FormattableString.Invariant($"lat={latitude}&long={longitude}");
        }
        throw new ArgumentException("Supply a postal code or a valid latitude and longitude pair.");
    }

    /// <summary>Gets the current full price.</summary>
    public async Task<Price> GetCurrentPriceAsync(PriceOptions options, CancellationToken cancellationToken = default)
    {
        string query = PriceQuery(options);
        JsonElement result = await GetJsonAsync<JsonElement>($"/api/prices/now?{query}", cancellationToken).ConfigureAwait(false);
        return ParseResponse(() => ParsePrice(result.GetProperty("price")));
    }
    /// <summary>Gets a half-open price range.</summary>
    public async Task<IReadOnlyList<Price>> GetPricesAsync(DateTimeOffset start, DateTimeOffset end, PriceOptions options, CancellationToken cancellationToken = default)
    {
        if (start >= end) { throw new ArgumentException("The end must be after the start."); }
        string query = PriceQuery(options);
        string from = Uri.EscapeDataString(start.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        string to = Uri.EscapeDataString(end.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        JsonElement result = await GetJsonAsync<JsonElement>($"/api/prices?{query}&lean={options.Lean.ToString().ToLowerInvariant()}&from={from}&to={to}", cancellationToken).ConfigureAwait(false);
        return ParseResponse<IReadOnlyList<Price>>(() => (options.Lean ? result : result.GetProperty("prices")).EnumerateArray().Select(ParsePrice).Where(p => p.Date >= start && p.Date < end).ToArray());
    }

    private static T ParseResponse<T>(Func<T> parse)
    {
        try { return parse(); }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            throw new ApiException("API returned an invalid price response.");
        }
    }

    private static string PriceQuery(PriceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.PriceArea is not null and not ("DK1" or "DK2")) { throw new ArgumentException("Price area must be DK1 or DK2.", nameof(options)); }
        var values = new List<string>();
        void Add(string name, string? value) { if (value is not null) { values.Add($"{name}={Uri.EscapeDataString(value)}"); } }
        Add("aggregation", options.Aggregation);
        Add("priceArea", options.PriceArea);
        Add("productId", options.ProductId);
        Add("supplierId", options.SupplierId);
        Add("customerGroupId", options.CustomerGroupId);
        Add("electricityPrice", options.ElectricityPrice?.ToString(CultureInfo.InvariantCulture));
        Add("agreementStart", options.AgreementStart?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add("forecast", options.Forecast is null ? null : options.Forecast.Value ? "true" : "false");
        return string.Join("&", values);
    }

    private static Price ParsePrice(JsonElement row)
    {
        JsonElement amount = row.GetProperty("price");
        decimal? Number(JsonElement element, string property) => element.TryGetProperty(property, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value.GetDecimal() : null;
        string? resolution = row.TryGetProperty("resolution", out JsonElement res) ? res.GetString() : null;
        bool? forecast = row.TryGetProperty("forecast", out JsonElement flag) && flag.ValueKind != JsonValueKind.Null ? flag.GetBoolean() : null;
        JsonElement? details = row.TryGetProperty("details", out JsonElement component) ? component.Clone() : null;
        DateTimeOffset date = ParseDate(row.GetProperty("date"));
        if (amount.ValueKind != JsonValueKind.Object)
        {
            return new Price(date, null, null, null, resolution, forecast, details) { LeanPrice = amount.GetDecimal() };
        }
        string? unit = amount.TryGetProperty("unit", out JsonElement unitElement) ? unitElement.GetString() : null;
        return new Price(date, Number(amount, "value"), Number(amount, "vat"), Number(amount, "total"), resolution, forecast, details) { Unit = unit };
    }

    private static DateTimeOffset ParseDate(JsonElement element)
    {
        string? value = element.GetString();
        if (value is null || value.Length < 17 || value[10] != 'T' ||
            !(value.EndsWith('Z') || (value.Length >= 22 && value[^6] is '+' or '-' && value[^3] == ':')))
        {
            throw new FormatException("Price timestamps must include an explicit UTC offset.");
        }
        return element.GetDateTimeOffset();
    }

    private async Task<IReadOnlyList<T>> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        List<T> items = await GetJsonAsync<List<T>>(path, cancellationToken).ConfigureAwait(false);
        foreach (T item in items)
        {
            if (item is null ||
                item is Company company && company.Products.Any(product => product is null) ||
                item is Supplier supplier && supplier.CustomerGroups?.Any(group => group is null) == true)
            {
                throw new ApiException("API returned a catalogue containing null entries.");
            }
        }
        return items;
    }

    private async Task<T> GetJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        if (httpClient.DefaultRequestHeaders.Authorization is not null)
        {
            throw new InvalidOperationException("The anonymous client cannot use an HttpClient with an Authorization header.");
        }
        string route = path.Split('?')[0];
        await Quota.AcquireAsync(route, cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.UserAgent.ParseAdd("Stroem.Core/1.0");
        HttpResponseMessage response;
        try { response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false); }
        catch { Quota.Release(route); throw; }
        using (response)
        {
            DateTimeOffset deadline = Quota.Observe(route, response);
            EnsureSuccess(response, deadline);
            try
            {
                return await response.Content.ReadFromJsonAsync<T>(_jsonOptions, cancellationToken).ConfigureAwait(false) ?? throw new ApiException("Empty response.");
            }
            catch (JsonException)
            {
                throw new ApiException("API returned invalid JSON.", response.StatusCode);
            }
        }
    }
    private static void EnsureSuccess(HttpResponseMessage response, DateTimeOffset deadline)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests) { throw new RateLimitException(deadline); }
        if (response.StatusCode == HttpStatusCode.Unauthorized) { throw new UnsupportedFeatureException(); }
        if (!response.IsSuccessStatusCode) { throw new ApiException($"API returned HTTP {(int)response.StatusCode}.", response.StatusCode); }
    }

}

/// <summary>Company and its products.</summary>
/// <param name="Slug">Stable slug.</param><param name="Name">Display name.</param><param name="Products">Products.</param>
public sealed record Company([property: JsonRequired] string Slug, [property: JsonRequired] string Name, [property: JsonRequired] IReadOnlyList<Product> Products);
/// <summary>Electricity agreement.</summary>
/// <param name="Id">Stable ID.</param><param name="Name">Display name.</param><param name="ProductType">Type.</param><param name="PaymentType">Payment type.</param><param name="PaymentFrequency">Frequency.</param>
public sealed record Product([property: JsonRequired] string Id, [property: JsonRequired] string Name, string? ProductType, string? PaymentType, string? PaymentFrequency)
{
    /// <summary>Fixed agreement pricing kind, when provided by the full catalogue.</summary>
    public string? FixedPriceKind { get; init; }
}
/// <summary>Grid supplier.</summary>
/// <param name="Id">Stable ID.</param><param name="Name">Display name.</param><param name="CustomerGroups">Customer groups.</param>
public sealed record Supplier([property: JsonRequired] string Id, [property: JsonRequired] string Name, IReadOnlyList<CustomerGroup>? CustomerGroups)
{
    /// <summary>Grid company name.</summary>
    public string? CompanyName { get; init; }
    /// <summary>Grid price area.</summary>
    public string? PriceArea { get; init; }
    /// <summary>Match share when supplied by lookup.</summary>
    public decimal? Share { get; init; }
}
/// <summary>Grid customer group.</summary>
/// <param name="Id">Stable ID.</param><param name="Name">Display name.</param>
public sealed record CustomerGroup([property: JsonRequired] string Id, [property: JsonRequired] string Name)
{
    /// <summary>Whether this is the default group.</summary>
    public bool? Default { get; init; }
    /// <summary>Group description.</summary>
    public string? Description { get; init; }
    /// <summary>Current subscription, when present.</summary>
    public decimal? CurrentMonthlySubscriptionPrice { get; init; }
}
