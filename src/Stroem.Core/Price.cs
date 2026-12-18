using System.Text.Json;

namespace Stroem.Core;

/// <summary>A price interval; absent components are unknown.</summary>
/// <param name="Date">UTC instant.</param><param name="Value">Price excluding VAT.</param><param name="Vat">VAT.</param><param name="Total">Price including VAT.</param><param name="Resolution">Resolution.</param><param name="Forecast">Forecast indicator.</param><param name="Details">Optional components.</param>
public sealed record Price(DateTimeOffset Date, decimal? Value, decimal? Vat, decimal? Total, string? Resolution, bool? Forecast, JsonElement? Details)
{
    /// <summary>Lean numeric price with VAT semantics as supplied, when full breakdown is unavailable.</summary>
    public decimal? LeanPrice { get; init; }
    /// <summary>Unit, when supplied.</summary>
    public string? Unit { get; init; }
}

/// <summary>Optional price calculation inputs.</summary>
public sealed class PriceOptions
{
    /// <summary>DK1 or DK2.</summary>
    public string? PriceArea { get; init; }
    /// <summary>Selected agreement ID.</summary>
    public string? ProductId { get; init; }
    /// <summary>Grid supplier ID.</summary>
    public string? SupplierId { get; init; }
    /// <summary>Grid customer group ID.</summary>
    public string? CustomerGroupId { get; init; }
    /// <summary>Fixed electricity price excluding VAT.</summary>
    public decimal? ElectricityPrice { get; init; }
    /// <summary>Agreement start date.</summary>
    public DateOnly? AgreementStart { get; init; }
    /// <summary>Request compact range data; false requests full breakdowns.</summary>
    public bool Lean { get; init; } = true;
    /// <summary>Optional server aggregation interval.</summary>
    public string? Aggregation { get; init; }
    /// <summary>Include forecast intervals.</summary>
    public bool? Forecast { get; init; }
}
