using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;

namespace Stroem.Cli;

internal sealed class CliHelpProvider(ICommandAppSettings settings) : HelpProvider(settings)
{
    private const string PriceNotes =
        "Prices are DKK/kWh with VAT breakdown, not an invoice. --area accepts DK1 or DK2; reference prices default to DK1.\n"
        + "--forecast includes forecasts identified separately from confirmed prices.";

    private static readonly IReadOnlyDictionary<(string? Group, string Command), string> _notes = new Dictionary<
        (string?, string),
        string
    >
    {
        [("companies", "search")] =
            "The catalogue is fetched from the Strømligning API through the local cache (HTTP on cache miss or expiry). Filtering is local by name or ID.",
        [("grid", "list")] =
            "Lists grid IDs, areas and customer-group IDs for manual selection. Supplier data is fetched from the Strømligning API through the local cache (HTTP on cache miss or expiry).",
        [("grid", "find")] =
            "This command never selects automatically. Use profile select --grid <ID> for manual selection.\n"
            + "Location inputs (--postal-code or both coordinates) are not stored. The API location lookup is not cached.",
        [("profile", "select")] =
            "Replace the complete local selection using exact IDs; required IDs are validated. Find IDs with companies search, grid list or grid find.\n"
            + "--agreement-start is required for signup-fixed pricing. --fixed-price is the signup-fixed DKK/kWh rate excluding VAT and is disallowed for variable or period pricing.\n"
            + "This does not change your real contract.",
        [("profile", "clear")] =
            "Clears only the local selection, not your real contract. Afterwards profile show reports no selection.",
        [("prices", "now")] = PriceNotes,
        [("prices", "today")] = PriceNotes + "\nToday is a DST-aware half-open day in Europe/Copenhagen.",
        [("prices", "tomorrow")] =
            PriceNotes
            + "\nTomorrow is a DST-aware half-open day in Europe/Copenhagen; unpublished prices are not inferred.",
        [("prices", "range")] =
            PriceNotes
            + "\nThe historical or future range is half-open [from, to); --from and --to require explicit ISO 8601 offsets.",
    };

    public override IEnumerable<IRenderable> GetHeader(ICommandModel model, ICommandInfo? command)
    {
        if (command is null)
        {
            yield return new Text(
                "Explore anonymous Strømligning electricity discovery and prices with local SQLite selection state. Provider, agreement, grid and price data are fetched from the Strømligning API and cached locally (HTTP on cache miss or expiry); supplier location lookups are not cached. Filtering the fetched catalogue is local. Find grid candidates, manage your local selection and read prices. Nothing changes your real contract.\n\n"
            );
        }
        foreach (IRenderable item in base.GetHeader(model, command))
        {
            yield return item;
        }
    }

    public override IEnumerable<IRenderable> GetFooter(ICommandModel model, ICommandInfo? command)
    {
        foreach (IRenderable item in base.GetFooter(model, command))
        {
            yield return item;
        }
        if (command is null)
        {
            yield return new Text(
                "\nUse stroem <group> --help or stroem <group> <command> --help for details.\n"
                    + "Use --json for automation: one success/error envelope; help text is returned in data.text.\n"
                    + "See the README for details.\n"
            );
        }
        else if (_notes.TryGetValue((command.Parent?.Name, command.Name), out string? notes))
        {
            yield return new Text($"\nNOTES:\n{notes}\n");
        }
    }
}
