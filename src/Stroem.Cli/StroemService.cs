using Stroem.Core;

namespace Stroem.Cli;

/// <summary>Coordinated and cached CLI API access.</summary>
public sealed class StroemService : IDisposable
{
    private readonly HttpClient _http;
    private readonly StroemClient _client;
    private readonly CachedClient _cache;

    /// <summary>Creates a service over an anonymous HTTP transport and an optional database path.</summary>
    public StroemService(string? path, Uri baseAddress, HttpMessageHandler transport, TimeProvider? clock = null)
    {
        CoordinatedHandler? coordinator = new(path, transport, clock);
        try
        {
            _http = new HttpClient(coordinator) { BaseAddress = baseAddress };
            coordinator = null;
        }
        finally { coordinator?.Dispose(); }
        try
        {
            _client = new StroemClient(_http, clock);
            _cache = new CachedClient(path, _client, clock);
        }
        catch { _http.Dispose(); throw; }
    }

    /// <summary>Gets companies for a region.</summary>
    public Task<CacheResult<IReadOnlyList<Company>>> GetCompaniesAsync(string region, CancellationToken cancellationToken = default) => _cache.GetCompaniesAsync(region, cancellationToken);
    /// <summary>Gets detailed companies for a region.</summary>
    public Task<CacheResult<IReadOnlyList<Company>>> GetCompanyDetailsAsync(string region, CancellationToken cancellationToken = default) => _cache.GetCompanyDetailsAsync(region, cancellationToken);
    /// <summary>Gets grid suppliers.</summary>
    public Task<CacheResult<IReadOnlyList<Supplier>>> GetSuppliersAsync(CancellationToken cancellationToken = default) => _cache.GetSuppliersAsync(cancellationToken);
    /// <summary>Looks up suppliers without storing the location.</summary>
    public Task<IReadOnlyList<Supplier>> FindSuppliersAsync(string? postalCode = null, decimal? latitude = null, decimal? longitude = null, CancellationToken cancellationToken = default) => _client.FindSuppliersAsync(postalCode, latitude, longitude, cancellationToken);
    /// <summary>Gets current prices.</summary>
    public Task<CacheResult<Price>> GetCurrentPriceAsync(PriceOptions options, CancellationToken cancellationToken = default) => _cache.GetCurrentPriceAsync(options, cancellationToken);
    /// <summary>Gets prices over a half-open range.</summary>
    public Task<CacheResult<IReadOnlyList<Price>>> GetPricesAsync(DateTimeOffset start, DateTimeOffset end, PriceOptions options, CancellationToken cancellationToken = default) => _cache.GetPricesAsync(start, end, options, cancellationToken);
    /// <inheritdoc/>
    public void Dispose() => _http.Dispose();
}
