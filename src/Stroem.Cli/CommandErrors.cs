using System.Globalization;
using System.Text.Json;
using Spectre.Console.Cli;
using Stroem.Core;

namespace Stroem.Cli;

internal sealed class CommandErrors(TextWriter output, TextWriter stderr)
{
    public async Task<int> WriteAsync(Exception error, bool json, CancellationToken cancellationToken)
    {
        string message = Message(error, cancellationToken);
        if (json)
        {
            await output
                .WriteLineAsync(
                    JsonSerializer
                        .Serialize(
                            new
                            {
                                data = (object?)null,
                                selection = (object?)null,
                                provenance = (object?)null,
                                warnings = Array.Empty<string>(),
                                attribution = "Data: Strømligning https://stromligning.dk — CC BY-NC 4.0",
                                error = new { message },
                            }
                        )
                        .AsMemory(),
                    CancellationToken.None
                )
                .ConfigureAwait(false);
        }
        else
        {
            await stderr.WriteLineAsync(message.AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
        return cancellationToken.IsCancellationRequested ? 130 : 1;
    }

    private static string Message(Exception error, CancellationToken cancellationToken)
    {
        return error switch
        {
            RateLimitException rate => "Rate limit reached. Retry after "
                + rate.RetryAt.ToString("O", CultureInfo.InvariantCulture)
                + "; no automatic retries.",
            UnsupportedFeatureException =>
                "Feature unsupported anonymously. Use grid list and profile select --grid ID for manual selection.",
            OperationCanceledException when cancellationToken.IsCancellationRequested => "Operation cancelled.",
            OperationCanceledException =>
                "Request deadline exceeded (100 seconds). Try again later; no automatic retry.",
            CommandRuntimeException => error.Message + " See stroem --help or the command's --help.",
            _ => error.Message,
        };
    }
}
