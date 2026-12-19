using System.Text;
using Stroem.Cli;

Console.OutputEncoding = new UTF8Encoding(false);
using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler handler = (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += handler;
try
{
    return await CliApplication.RunAsync(
        args,
        () => new HttpClientHandler(),
        Console.Out,
        Console.Error,
        cancellationToken: cancellation.Token
    );
}
finally
{
    Console.CancelKeyPress -= handler;
}
