using System.Text.Json;
using Spectre.Console;

namespace Stroem.Cli;

/// <summary>Data contract shared by all successful outputs.</summary>
internal sealed record DataEnvelope(
    object? Data,
    Profile? Selection,
    object? Provenance,
    IReadOnlyList<string> Warnings
)
{
    public string Attribution { get; init; } = "Data: Strømligning https://stromligning.dk — CC BY-NC 4.0";
}

/// <summary>Stable data envelopes and safe human output.</summary>
internal sealed class CommandOutput(TextWriter writer)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public void Write(bool json, DataEnvelope envelope, string[] columns, IEnumerable<string[]> rows)
    {
        if (json)
        {
            writer.WriteLine(JsonSerializer.Serialize(envelope, _json));
            return;
        }
        IAnsiConsole console = AnsiConsole.Create(
            new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(writer),
                Ansi = AnsiSupport.No,
                Interactive = InteractionSupport.No,
            }
        );
        foreach (string warning in envelope.Warnings)
        {
            console.WriteLine(warning);
        }
        var table = new Table();
        foreach (string column in columns)
        {
            table.AddColumn(new TableColumn(new Text(column)));
        }
        foreach (string[] row in rows)
        {
            table.AddRow(row.Select(value => new Text(value)).ToArray());
        }
        console.Write(table);
        console.WriteLine(envelope.Attribution);
    }
}
