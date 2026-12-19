namespace Stroem.Cli;

internal static class CommandOptions
{
    public static void Validate(CliSettings settings)
    {
        if (settings is AreaSettings { Area: not null and not ("DK1" or "DK2") })
        {
            throw new ArgumentException("--area must be DK1 or DK2.");
        }
        if (settings is SelectionSettings { Area: null })
        {
            throw new ArgumentException(
                "Complete selection requires explicit --area DK1|DK2, --company, --product and --grid IDs."
            );
        }
    }
}
