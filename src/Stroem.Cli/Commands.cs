using System.ComponentModel;
using Spectre.Console.Cli;

namespace Stroem.Cli;

/// <summary>Common offline/output options.</summary>
public class CliSettings : CommandSettings
{
    /// <summary>SQLite database path.</summary>
    [CommandOption("--database <PATH>")]
    [Description("SQLite path; default per-user stroem/state.db.")]
    public string? Database { get; init; }

    /// <summary>Structured output.</summary>
    [CommandOption("--json")]
    [Description("Emit a JSON envelope with selection, provenance, warnings and attribution.")]
    public bool Json { get; init; }
}

/// <summary>Price area options.</summary>
public class AreaSettings : CliSettings
{
    /// <summary>Region.</summary>
    [CommandOption("--area <AREA>")]
    [Description("DK1 or DK2; required for select, default DK1 for catalogue/reference prices.")]
    public string? Area { get; init; }
}

/// <summary>Local catalogue filter.</summary>
public sealed class SearchSettings : AreaSettings
{
    /// <summary>Name or ID substring.</summary>
    [CommandOption("--search <TEXT>")]
    [Description("Filter provider/agreement names and IDs locally.")]
    public string? Search { get; init; }
}

/// <summary>Explicit complete local selection.</summary>
public sealed class SelectionSettings : AreaSettings
{
    /// <summary>Exact company slug.</summary>
    [CommandOption("--company <ID>")]
    [Description("Exact company slug from companies search.")]
    public string? Company { get; init; }

    /// <summary>Exact agreement ID.</summary>
    [CommandOption("--product <ID>")]
    [Description("Exact agreement ID from companies search.")]
    public string? Product { get; init; }

    /// <summary>Exact grid supplier ID.</summary>
    [CommandOption("--grid <ID>")]
    [Description("Manual selection by exact grid ID from grid list/find.")]
    public string? Grid { get; init; }

    /// <summary>Grid customer group.</summary>
    [CommandOption("--group <ID>")]
    [Description("Exact customer group ID from grid list; never chosen automatically.")]
    public string? Group { get; init; }

    /// <summary>Agreement start.</summary>
    [CommandOption("--agreement-start <DATE>")]
    [Description("Agreement start yyyy-MM-dd; required for signup-fixed.")]
    public string? AgreementStart { get; init; }

    /// <summary>Customer signup rate.</summary>
    [CommandOption("--fixed-price <DKK>")]
    [Description(
        "Your signup-fixed DKK/kWh excluding VAT; not a catalogue comparison rate. Disallowed for variable/period pricing."
    )]
    public decimal? FixedPrice { get; init; }
}

/// <summary>Location candidates, not selection.</summary>
public sealed class LocationSettings : CliSettings
{
    /// <summary>Postal code.</summary>
    [CommandOption("--postal-code <CODE>")]
    [Description("Supply postal code OR both coordinates. Location is not stored.")]
    public string? PostalCode { get; init; }

    /// <summary>Latitude.</summary>
    [CommandOption("--latitude <NUMBER>")]
    [Description("Latitude in decimal degrees; supply with --longitude, not --postal-code.")]
    public decimal? Latitude { get; init; }

    /// <summary>Longitude.</summary>
    [CommandOption("--longitude <NUMBER>")]
    [Description("Longitude in decimal degrees; supply with --latitude, not --postal-code.")]
    public decimal? Longitude { get; init; }
}

/// <summary>Current or calendar price options.</summary>
public class PriceSettings : AreaSettings
{
    /// <summary>Include forecasts.</summary>
    [CommandOption("--forecast")]
    [Description("Include forecasts, identified separately from confirmed prices.")]
    public bool Forecast { get; init; }
}

/// <summary>Half-open explicit price range.</summary>
public sealed class RangeSettings : PriceSettings
{
    /// <summary>Inclusive start.</summary>
    [CommandOption("--from <INSTANT>")]
    [Description("Inclusive ISO 8601 start with offset, e.g. 2026-03-29T00:00:00Z.")]
    public string? From { get; init; }

    /// <summary>Exclusive end.</summary>
    [CommandOption("--to <INSTANT>")]
    [Description("Exclusive ISO 8601 end with explicit offset.")]
    public string? To { get; init; }
}

/// <summary>Runs companies.</summary>
public sealed class CompanySearch(CommandRuntime runtime) : AsyncCommand<SearchSettings>
{
    /// <inheritdoc/>
    protected override Task<int> ExecuteAsync(
        CommandContext context,
        SearchSettings settings,
        CancellationToken cancellationToken
    ) => runtime.ExecuteAsync("companies", settings, cancellationToken);
}

/// <summary>Runs grid.</summary>
public sealed class GridList(CommandRuntime runtime) : AsyncCommand<CliSettings>
{
    /// <inheritdoc/>
    protected override Task<int> ExecuteAsync(
        CommandContext context,
        CliSettings settings,
        CancellationToken cancellationToken
    ) => runtime.ExecuteAsync("grid", settings, cancellationToken);
}

/// <summary>Runs find.</summary>
public sealed class GridFind(CommandRuntime runtime) : AsyncCommand<LocationSettings>
{
    /// <inheritdoc/>
    protected override Task<int> ExecuteAsync(
        CommandContext context,
        LocationSettings settings,
        CancellationToken cancellationToken
    ) => runtime.ExecuteAsync("find", settings, cancellationToken);
}

/// <summary>Runs show.</summary>
public sealed class ShowProfile(CommandRuntime runtime) : AsyncCommand<CliSettings>
{
    /// <inheritdoc/>
    protected override Task<int> ExecuteAsync(
        CommandContext context,
        CliSettings settings,
        CancellationToken cancellationToken
    ) => runtime.ExecuteAsync("show", settings, cancellationToken);
}

/// <summary>Runs clear.</summary>
public sealed class ClearProfile(CommandRuntime runtime) : AsyncCommand<CliSettings>
{
    /// <inheritdoc/>
    protected override Task<int> ExecuteAsync(
        CommandContext context,
        CliSettings settings,
        CancellationToken cancellationToken
    ) => runtime.ExecuteAsync("clear", settings, cancellationToken);
}

/// <summary>Runs select.</summary>
public sealed class SelectProfile(CommandRuntime runtime) : AsyncCommand<SelectionSettings>
{
    /// <inheritdoc/>
    protected override Task<int> ExecuteAsync(
        CommandContext context,
        SelectionSettings settings,
        CancellationToken cancellationToken
    ) => runtime.ExecuteAsync("select", settings, cancellationToken);
}

/// <summary>Runs now.</summary>
public sealed class PriceNow(CommandRuntime runtime) : AsyncCommand<PriceSettings>
{
    /// <inheritdoc/>
    protected override Task<int> ExecuteAsync(
        CommandContext context,
        PriceSettings settings,
        CancellationToken cancellationToken
    ) => runtime.ExecuteAsync("now", settings, cancellationToken);
}

/// <summary>Runs today.</summary>
public sealed class PriceToday(CommandRuntime runtime) : AsyncCommand<PriceSettings>
{
    /// <inheritdoc/>
    protected override Task<int> ExecuteAsync(
        CommandContext context,
        PriceSettings settings,
        CancellationToken cancellationToken
    ) => runtime.ExecuteAsync("today", settings, cancellationToken);
}

/// <summary>Runs tomorrow.</summary>
public sealed class PriceTomorrow(CommandRuntime runtime) : AsyncCommand<PriceSettings>
{
    /// <inheritdoc/>
    protected override Task<int> ExecuteAsync(
        CommandContext context,
        PriceSettings settings,
        CancellationToken cancellationToken
    ) => runtime.ExecuteAsync("tomorrow", settings, cancellationToken);
}

/// <summary>Runs range.</summary>
public sealed class PriceRange(CommandRuntime runtime) : AsyncCommand<RangeSettings>
{
    /// <inheritdoc/>
    protected override Task<int> ExecuteAsync(
        CommandContext context,
        RangeSettings settings,
        CancellationToken cancellationToken
    ) => runtime.ExecuteAsync("range", settings, cancellationToken);
}
