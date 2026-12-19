using System.Text.Json;
using Microsoft.Data.Sqlite;
using Stroem.Core;

namespace Stroem.Cli;

/// <summary>Cached anonymous API access.</summary>
internal sealed class CachedClient
{
    private static readonly JsonSerializerOptions _jsonOptions = new() { RespectNullableAnnotations = true };
    private readonly LocalDatabase _database;
    private readonly StroemClient _client;
    private readonly TimeProvider _clock;

    /// <summary>Creates a cache client.</summary>
    public CachedClient(string? path, StroemClient client, TimeProvider? clock = null)
    {
        _database = new LocalDatabase(path);
        _client = client;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Gets a region's companies.</summary>
    public Task<CacheResult<IReadOnlyList<Company>>> GetCompaniesAsync(string region, CancellationToken cancellationToken = default)
    {
        if (region is not ("DK1" or "DK2")) { throw new ArgumentException("Region must be DK1 or DK2.", nameof(region)); }
        return GetAsync("companies:" + region, () => _client.GetCompaniesAsync(region, cancellationToken), (_, now) => now.AddHours(24), cancellationToken);
    }

    /// <summary>Gets detailed companies separately from the lean catalogue.</summary>
    public Task<CacheResult<IReadOnlyList<Company>>> GetCompanyDetailsAsync(string region, CancellationToken cancellationToken = default)
    {
        if (region is not ("DK1" or "DK2")) { throw new ArgumentException("Region must be DK1 or DK2.", nameof(region)); }
        return GetAsync("companies-full:" + region, () => _client.GetCompanyDetailsAsync(region, cancellationToken), (_, now) => now.AddHours(24), cancellationToken);
    }

    /// <summary>Gets grid suppliers.</summary>
    public Task<CacheResult<IReadOnlyList<Supplier>>> GetSuppliersAsync(CancellationToken cancellationToken = default)
        => GetAsync("suppliers", () => _client.GetSuppliersAsync(cancellationToken), (_, now) => now.AddHours(24), cancellationToken);

    /// <summary>Gets the current price.</summary>
    public Task<CacheResult<Price>> GetCurrentPriceAsync(PriceOptions options, CancellationToken cancellationToken = default)
    {
        Validate(options);
        return GetAsync("current:" + JsonSerializer.Serialize(options), () => _client.GetCurrentPriceAsync(options, cancellationToken), CurrentExpiry, cancellationToken);
    }

    /// <summary>Gets a price range.</summary>
    public Task<CacheResult<IReadOnlyList<Price>>> GetPricesAsync(DateTimeOffset start, DateTimeOffset end, PriceOptions options, CancellationToken cancellationToken = default)
    {
        Validate(options);
        if (start >= end) { throw new ArgumentException("The end must be after the start."); }
        string key = JsonSerializer.Serialize(new { Start = start.UtcTicks, End = end.UtcTicks, Options = options });
        return GetAsync("range:" + key, () => _client.GetPricesAsync(start, end, options, cancellationToken), (_, now) => now.AddMinutes(5), cancellationToken);
    }

    private static void Validate(PriceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.PriceArea is not null and not ("DK1" or "DK2")) { throw new ArgumentException("Price area must be DK1 or DK2.", nameof(options)); }
    }

    private static DateTimeOffset CurrentExpiry(Price price, DateTimeOffset now)
    {
        if (price.Date > now) { return now; }
        TimeSpan interval = price.Resolution switch { "15m" => TimeSpan.FromMinutes(15), "1h" => TimeSpan.FromHours(1), _ => TimeSpan.Zero };
        DateTimeOffset end = price.Date + interval;
        return end < now.AddMinutes(15) ? end : now.AddMinutes(15);
    }

    private async Task<CacheResult<T>> GetAsync<T>(string key, Func<Task<T>> fetch, Func<T, DateTimeOffset, DateTimeOffset> expiry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = _clock.GetUtcNow();
        CacheResult<T>? cached = Read<T>(key, now);
        now = _clock.GetUtcNow();
        if (cached is not null && IsFresh(cached, now)) { return cached; }
        T result = await fetch().ConfigureAwait(false);
        now = _clock.GetUtcNow();
        var entry = new CacheResult<T>(result, now, expiry(result, now), "stroem-api", false);
        Write(key, entry);
        return entry;
    }

    private static bool IsFresh<T>(CacheResult<T> entry, DateTimeOffset now)
        => entry.FetchedAt <= now && entry.ExpiresAt > now && (entry.Value is not Price price || price.Date <= now);

    private CacheResult<T>? Read<T>(string key, DateTimeOffset now)
    {
        using SqliteConnection connection = _database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT value, fetched, expires, source FROM cache WHERE key=$key AND expires>$now";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$now", now.UtcTicks);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) { return null; }
        T value = Deserialize<T>(reader.GetString(0));
        return new(value, new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero), new DateTimeOffset(reader.GetInt64(2), TimeSpan.Zero), reader.GetString(3), true);
    }

    private static T Deserialize<T>(string json)
    {
        try
        {
            ValidatePriceDates<T>(json);
            T value = JsonSerializer.Deserialize<T>(json, _jsonOptions) ?? throw new InvalidDataException("The cached value is null.");
            ValidateCached(value);
            return value;
        }
        catch (JsonException error) { throw new InvalidDataException("The cached value is invalid.", error); }
    }

    private static void ValidatePriceDates<T>(string json)
    {
        if (typeof(T) != typeof(Price) && typeof(T) != typeof(IReadOnlyList<Price>)) { return; }
        using var document = JsonDocument.Parse(json);
        if (typeof(T) == typeof(Price)) { ValidatePriceDate(document.RootElement); }
        else
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array) { throw new InvalidDataException("The cached price list is invalid."); }
            foreach (JsonElement row in document.RootElement.EnumerateArray()) { ValidatePriceDate(row); }
        }
    }

    private static void ValidatePriceDate(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("Date", out JsonElement date) || date.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("The cached price date is missing.");
        }
        string? value = date.GetString();
        if (!HasExplicitOffset(value)) { throw new InvalidDataException("The cached price date must include an offset."); }
    }

    private static bool HasExplicitOffset(string? value)
    {
        return value is not null && value.Length >= 17 && value[10] == 'T' &&
            (value.EndsWith('Z') || (value.Length >= 22 && value[^6] is '+' or '-' && value[^3] == ':'));
    }

    private static void ValidateCached<T>(T value)
    {
        bool invalid = value switch
        {
            IReadOnlyList<Company> companies => companies.Any(InvalidCompany),
            IReadOnlyList<Supplier> suppliers => suppliers.Any(InvalidSupplier),
            IReadOnlyList<Price> prices => prices.Any(p => p is null || p.Date == default),
            Price price => price.Date == default,
            _ => true
        };
        if (invalid) { throw new InvalidDataException("The cached value is invalid."); }
    }

    private static bool InvalidCompany(Company? company)
        => company is null || company.Slug is null || company.Name is null || company.Products is null ||
            company.Products.Any(product => product is null || product.Id is null || product.Name is null);

    private static bool InvalidSupplier(Supplier? supplier)
        => supplier is null || supplier.Id is null || supplier.Name is null ||
            supplier.CustomerGroups?.Any(group => group is null || group.Id is null || group.Name is null) == true;

    private void Write<T>(string key, CacheResult<T> entry)
    {
        using SqliteConnection connection = _database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "INSERT INTO cache(key,value,fetched,expires,source) VALUES($key,$value,$fetched,$expires,$source) ON CONFLICT(key) DO UPDATE SET value=excluded.value,fetched=excluded.fetched,expires=excluded.expires,source=excluded.source";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(entry.Value));
        command.Parameters.AddWithValue("$fetched", entry.FetchedAt.UtcTicks);
        command.Parameters.AddWithValue("$expires", entry.ExpiresAt.UtcTicks);
        command.Parameters.AddWithValue("$source", entry.Source);
        command.ExecuteNonQuery();
    }


}

/// <summary>Data and its provenance.</summary>
/// <param name="Value">Returned data.</param><param name="FetchedAt">Fetch time.</param><param name="ExpiresAt">Expiry time.</param><param name="Source">Original source.</param><param name="FromCache">Whether read from cache.</param>
public sealed record CacheResult<T>(T Value, DateTimeOffset FetchedAt, DateTimeOffset ExpiresAt, string Source, bool FromCache);
