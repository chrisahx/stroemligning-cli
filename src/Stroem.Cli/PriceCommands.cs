using System.Globalization;
using System.Text.RegularExpressions;
using Stroem.Core;

namespace Stroem.Cli;

internal sealed partial class PriceCommands(
    StroemService service,
    ProfileStore store,
    CommandOutput writer,
    TimeProvider clock
)
{
    public async Task RunAsync(string operation, PriceSettings settings, CancellationToken cancellationToken)
    {
        (DateTimeOffset Start, DateTimeOffset End)? window = Window(operation, settings);
        Profile? profile = store.Read();
        PriceOptions options = EffectiveOptions(settings, profile);
        (IReadOnlyList<Price> prices, object provenance) = await FetchAsync(window, options, cancellationToken)
            .ConfigureAwait(false);
        Write(settings, profile, prices, provenance);
    }

    private (DateTimeOffset Start, DateTimeOffset End)? Window(string operation, PriceSettings settings) =>
        operation switch
        {
            "today" => CopenhagenDays.Today(clock),
            "tomorrow" => CopenhagenDays.Tomorrow(clock),
            "range" => ExplicitRange((RangeSettings)settings),
            _ => null,
        };

    private static PriceOptions EffectiveOptions(PriceSettings settings, Profile? profile)
    {
        if (profile is not null && settings.Area is not null && settings.Area != profile.PriceArea)
        {
            throw new ArgumentException(
                "--area conflicts with the saved profile; replace or clear the profile explicitly."
            );
        }
        return new PriceOptions
        {
            PriceArea = profile?.PriceArea ?? settings.Area ?? "DK1",
            ProductId = profile?.ProductId,
            SupplierId = profile?.SupplierId,
            CustomerGroupId = profile?.CustomerGroup,
            AgreementStart = profile?.AgreementStart,
            ElectricityPrice = profile?.FixedPrice,
            Lean = false,
            Forecast = settings.Forecast,
        };
    }

    private async Task<(IReadOnlyList<Price> Prices, object Provenance)> FetchAsync(
        (DateTimeOffset Start, DateTimeOffset End)? window,
        PriceOptions options,
        CancellationToken cancellationToken
    )
    {
        IReadOnlyList<Price> prices;
        object provenance;
        if (window is null)
        {
            CacheResult<Price> result = await service
                .GetCurrentPriceAsync(options, cancellationToken)
                .ConfigureAwait(false);
            prices = [result.Value];
            provenance = new
            {
                result.Source,
                result.FetchedAt,
                result.ExpiresAt,
                result.FromCache,
                options,
            };
        }
        else
        {
            CacheResult<IReadOnlyList<Price>> result = await service
                .GetPricesAsync(window.Value.Start, window.Value.End, options, cancellationToken)
                .ConfigureAwait(false);
            prices = result.Value;
            provenance = new
            {
                result.Source,
                result.FetchedAt,
                result.ExpiresAt,
                result.FromCache,
                options,
                from = window.Value.Start,
                to = window.Value.End,
            };
        }
        return (prices, provenance);
    }

    private void Write(PriceSettings settings, Profile? profile, IReadOnlyList<Price> prices, object provenance)
    {
        var warnings = new List<string>
        {
            "DKK/kWh; full API breakdown, not a fee-inclusive invoice total. Missing components are unknown.",
        };
        if (profile is null)
        {
            warnings.Add("No provider/agreement selected. No grid selected; reference-only prices, not personalized.");
        }
        if (prices.Count == 0)
        {
            warnings.Add("No prices available for this window; future prices may be unpublished. No values inferred.");
        }
        writer.Write(
            settings.Json,
            new DataEnvelope(prices, profile, provenance, warnings),
            ["Instant / status / resolution", "DKK/kWh (VAT labeled) / components"],
            prices.Select(p =>
                new[]
                {
                    $"{p.Date.ToString("O", CultureInfo.InvariantCulture)}\n{(p.Forecast is true ? "forecast" : p.Forecast is false ? "confirmed" : "forecast unknown")} / {p.Resolution ?? "unknown"}",
                    $"excl. VAT {Number(p.Value)}\nVAT {Number(p.Vat)}\nincl. VAT {Number(p.Total)}\nComponents: {p.Details?.GetRawText() ?? "unknown"}",
                }
            )
        );
    }

    private static string Number(decimal? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "unknown";

    private static (DateTimeOffset Start, DateTimeOffset End) ExplicitRange(RangeSettings settings)
    {
        DateTimeOffset start = Instant(settings.From);
        DateTimeOffset end = Instant(settings.To);
        if (start >= end)
        {
            throw new ArgumentException("--to must be after --from; ranges are half-open.");
        }
        return (start, end);
    }

    private static DateTimeOffset Instant(string? value)
    {
        if (
            value is null
            || !OffsetInstant().IsMatch(value)
            || !DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTimeOffset instant
            )
        )
        {
            throw new ArgumentException(
                "--from and --to require ISO 8601 instants with explicit offsets, e.g. 2026-03-29T00:00:00Z."
            );
        }
        return instant;
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T.+(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex OffsetInstant();
}
