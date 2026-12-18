using Stroem.Core;

namespace Stroem.Cli;

/// <summary>Coordinates command operations through persistent cache and quota services.</summary>
public sealed class CommandRuntime(Func<HttpMessageHandler> transport, TextWriter output, TimeProvider clock)
{
    private readonly CommandOutput _writer = new(output);

    /// <summary>Executes an operation.</summary>
    public async Task<int> ExecuteAsync(string operation, CliSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        CommandOptions.Validate(settings);
        cancellationToken.ThrowIfCancellationRequested();
        var store = new ProfileStore(settings.Database, clock);
        if (operation is "show" or "clear")
        {
            if (operation == "clear")
            {
                store.Clear();
            }
            WriteProfile(settings, store.Read(), store.ReadUpdatedAt());
            return 0;
        }
        using var service = new StroemService(
            settings.Database,
            new Uri("https://stromligning.dk"),
            transport(),
            clock
        );
        if (settings is SearchSettings search)
        {
            await SearchAsync(service, search, cancellationToken).ConfigureAwait(false);
        }
        else if (settings is SelectionSettings selection)
        {
            Profile profile = await ProfileSelection
                .ValidateAsync(service, selection, cancellationToken)
                .ConfigureAwait(false);
            store.ReplaceCompleteSelection(profile);
            WriteProfile(settings, profile, store.ReadUpdatedAt());
        }
        else if (settings is PriceSettings prices)
        {
            await new PriceCommands(service, store, _writer, clock)
                .RunAsync(operation, prices, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await GridAsync(service, settings, cancellationToken).ConfigureAwait(false);
        }
        return 0;
    }

    private async Task SearchAsync(StroemService service, SearchSettings settings, CancellationToken cancellationToken)
    {
        CacheResult<IReadOnlyList<Company>> result = await service
            .GetCompanyDetailsAsync(settings.Area ?? "DK1", cancellationToken)
            .ConfigureAwait(false);
        Company[] matches = result
            .Value.Select(c =>
                c with
                {
                    Products = c.Products.Where(p => Matches(settings.Search, c.Slug, c.Name, p.Id, p.Name)).ToArray(),
                }
            )
            .Where(c => c.Products.Count > 0)
            .ToArray();
        var envelope = new DataEnvelope(
            matches,
            null,
            new
            {
                result.Source,
                result.FetchedAt,
                result.ExpiresAt,
                result.FromCache,
                area = settings.Area ?? "DK1",
            },
            []
        );
        _writer.Write(
            settings.Json,
            envelope,
            ["Company ID / name", "Agreement ID / name", "Type / fixed kind"],
            matches.SelectMany(c =>
                c.Products.Select(p =>
                    new[]
                    {
                        $"{c.Slug} / {c.Name}",
                        $"{p.Id} / {p.Name}",
                        $"{p.ProductType ?? "unknown"} / {p.FixedPriceKind ?? "unknown"}",
                    }
                )
            )
        );
    }

    private async Task GridAsync(StroemService service, CliSettings settings, CancellationToken cancellationToken)
    {
        IReadOnlyList<Supplier> suppliers;
        object provenance;
        if (settings is LocationSettings location)
        {
            suppliers = await service
                .FindSuppliersAsync(location.PostalCode, location.Latitude, location.Longitude, cancellationToken)
                .ConfigureAwait(false);
            provenance = new { source = "API location lookup (not cached)", fetchedAt = clock.GetUtcNow() };
        }
        else
        {
            CacheResult<IReadOnlyList<Supplier>> result = await service
                .GetSuppliersAsync(cancellationToken)
                .ConfigureAwait(false);
            suppliers = result.Value;
            provenance = new
            {
                result.Source,
                result.FetchedAt,
                result.ExpiresAt,
                result.FromCache,
            };
        }
        var envelope = new DataEnvelope(
            suppliers,
            null,
            provenance,
            [
                "Candidates only; explicit selection required: profile select --company ID --product ID --grid ID --area DK1|DK2. No automatic selection.",
            ]
        );
        _writer.Write(
            settings.Json,
            envelope,
            ["Grid ID / name", "Area", "Groups ID / name"],
            suppliers.Select(s =>
                new[]
                {
                    $"{s.Id} / {s.Name}",
                    s.PriceArea ?? "unknown",
                    string.Join(", ", s.CustomerGroups?.Select(g => $"{g.Id} / {g.Name}") ?? []),
                }
            )
        );
    }

    private void WriteProfile(CliSettings settings, Profile? profile, DateTimeOffset? updated)
    {
        string[] warnings = profile is null
            ? ["No provider/agreement selected. No grid selected; prices are reference-only."]
            : ["Local selection only; this does not change your real electricity contract."];
        var envelope = new DataEnvelope(
            profile,
            profile,
            new { source = "local profile", updatedAt = updated },
            warnings
        );
        _writer.Write(
            settings.Json,
            envelope,
            ["Company", "Agreement", "Area", "Grid", "Group / start / fixed DKK/kWh excl. VAT"],
            profile is null
                ? []
                :
                [
                    new[]
                    {
                        $"{profile.CompanySlug} / {profile.CompanyName}",
                        $"{profile.ProductId} / {profile.ProductName}",
                        profile.PriceArea,
                        $"{profile.SupplierId} / {profile.SupplierName}",
                        $"{profile.CustomerGroup ?? "unspecified"} / {profile.AgreementStart} / {profile.FixedPrice?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}",
                    },
                ]
        );
    }

    private static bool Matches(string? search, params string[] values) =>
        search is null || values.Any(value => value.Contains(search, StringComparison.OrdinalIgnoreCase));
}
