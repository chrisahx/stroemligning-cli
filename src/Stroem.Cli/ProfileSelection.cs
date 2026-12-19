using System.Globalization;
using Stroem.Core;

namespace Stroem.Cli;

internal static class ProfileSelection
{
    public static async Task<Profile> ValidateAsync(
        StroemService service,
        SelectionSettings settings,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Area);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Company);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Product);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Grid);
        DateOnly? start = ParseStart(settings.AgreementStart);
        CacheResult<IReadOnlyList<Company>> companies = await service
            .GetCompanyDetailsAsync(settings.Area, cancellationToken)
            .ConfigureAwait(false);
        Company company = companies.Value.SingleOrDefault(c => c.Slug == settings.Company)
            ?? throw new ArgumentException("Unknown company ID. Use companies search.");
        Product product = company.Products.SingleOrDefault(p => p.Id == settings.Product)
            ?? throw new ArgumentException("Agreement ID does not belong to this company. Use companies search.");
        ValidateFixed(product, settings, start);
        CacheResult<IReadOnlyList<Supplier>> suppliers = await service
            .GetSuppliersAsync(cancellationToken)
            .ConfigureAwait(false);
        Supplier supplier = suppliers.Value.SingleOrDefault(s => s.Id == settings.Grid)
            ?? throw new ArgumentException("Unknown grid ID. Use grid list.");
        if (supplier.PriceArea != settings.Area)
        {
            throw new ArgumentException(
                "Grid area is unknown or incompatible with --area; choose a verified grid/area from grid list."
            );
        }
        if (settings.Group is not null && supplier.CustomerGroups?.Any(g => g.Id == settings.Group) != true)
        {
            throw new ArgumentException("Unknown customer group for this grid. Use grid list.");
        }
        return new Profile(
            company.Slug,
            company.Name,
            product.Id,
            product.Name,
            product.ProductType,
            settings.Area,
            supplier.Id,
            supplier.Name,
            settings.Group,
            start,
            settings.FixedPrice
        )
        {
            SupplierArea = supplier.PriceArea,
            ProductArea = settings.Area,
        };
    }

    private static DateOnly? ParseStart(string? value)
    {
        if (value is null)
        {
            return null;
        }
        if (
            !DateOnly.TryParseExact(
                value,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateOnly parsed
            )
        )
        {
            throw new ArgumentException("Use --agreement-start yyyy-MM-dd.");
        }
        return parsed;
    }

    private static void ValidateFixed(Product product, SelectionSettings settings, DateOnly? start)
    {
        if (product.ProductType == "variable")
        {
            if (settings.FixedPrice is not null)
            {
                throw new ArgumentException("Variable agreements cannot use --fixed-price.");
            }
            return;
        }
        if (product.ProductType != "fixed")
        {
            throw new ArgumentException("Agreement type metadata is unavailable; cannot safely select this agreement.");
        }
        ValidateFixedKind(product.FixedPriceKind, settings, start);
    }

    private static void ValidateFixedKind(string? kind, SelectionSettings settings, DateOnly? start)
    {
        if (kind == "signup")
        {
            if (settings.FixedPrice is null || start is null)
            {
                throw new ArgumentException(
                    "Signup-fixed agreements require your --fixed-price (excluding VAT) and --agreement-start; catalogue comparison rates are not your rate."
                );
            }
            return;
        }
        if (kind == "period")
        {
            if (settings.FixedPrice is not null)
            {
                throw new ArgumentException("Period-fixed agreements use API period pricing; omit --fixed-price.");
            }
            return;
        }
        throw new ArgumentException(
            "Fixed agreement kind is unavailable; cannot safely select without verified signup/period metadata."
        );
    }
}
