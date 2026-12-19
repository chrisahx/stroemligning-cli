using System.Reflection;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Stroem.Cli;

/// <summary>Testable anonymous command application.</summary>
public static class CliApplication
{
    /// <summary>Runs commands with isolated output, transport and clock.</summary>
    public static async Task<int> RunAsync(
        string[] args,
        Func<HttpMessageHandler> transport,
        TextWriter stdout,
        TextWriter stderr,
        TimeProvider? clock = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(transport);
        bool json = args.Contains("--json", StringComparer.Ordinal);
        using var help = new StringWriter();
        var runtime = new CommandRuntime(transport, stdout, clock ?? TimeProvider.System);
        var app = new CommandApp(new Registrar(runtime));
        app.Configure(config =>
        {
            ApplyHelpProvider(config);
            config.SetApplicationName("stroem");
            config.SetApplicationVersion(InformationalVersion());
            config.ConfigureConsole(
                AnsiConsole.Create(
                    new AnsiConsoleSettings
                    {
                        Out = new AnsiConsoleOutput(json ? help : stdout),
                        Ansi = AnsiSupport.No,
                        Interactive = InteractionSupport.No,
                    }
                )
            );
            config.PropagateExceptions();
            config.UseStrictParsing();
            config.Settings.MaximumIndirectExamples = 0;
            config.Settings.ValidateExamples = true;
            config.AddExample("companies", "search", "--help");
            config.AddExample("prices", "now");
            config.AddBranch("companies", b =>
            {
                b.SetDescription("Discover providers and agreements.");
                b.AddExample("companies", "search", "--json");
                b.AddCommand<CompanySearch>("search")
                    .WithDescription("Search providers and agreements by name or ID.")
                    .WithExample("companies", "search", "--json");
            });
            config.AddBranch("grid", b =>
            {
                b.SetDescription("Discover grid suppliers and location candidates.");
                b.AddExample("grid", "list", "--json");
                b.AddCommand<GridList>("list")
                    .WithDescription("List grid IDs, areas and customer group IDs for manual selection.")
                    .WithExample("grid", "list", "--json");
                b.AddCommand<GridFind>("find")
                    .WithDescription(
                        "Find candidates; never selects automatically. Manual selection: profile select --grid ID."
                    )
                    .WithExample("grid", "find", "--postal-code", "2100")
                    .WithExample("grid", "find", "--postal-code", "2100", "--json");
            });
            config.AddBranch("profile", b =>
            {
                b.SetDescription("Manage the local selection without changing your contract.");
                b.AddExample("profile", "show");
                b.AddCommand<ShowProfile>("show")
                    .WithDescription("Read the complete local selection without HTTP.")
                    .WithExample("profile", "show");
                b.AddCommand<ClearProfile>("clear")
                    .WithDescription("Clear the local selection without changing your contract.")
                    .WithExample("profile", "clear");
                b.AddCommand<SelectProfile>("select")
                    .WithDescription(
                        "Replace the complete local selection using exact IDs; does not change your real contract."
                    )
                    .WithExample(
                        "profile",
                        "select",
                        "--area",
                        "DK1",
                        "--company",
                        "company-id",
                        "--product",
                        "product-id",
                        "--grid",
                        "grid-id"
                    );
            });
            config.AddBranch("prices", b =>
            {
                b.SetDescription("Inspect electricity prices and their breakdown.");
                b.AddExample("prices", "now");
                b.AddCommand<PriceNow>("now")
                    .WithDescription("Current full price; DKK/kWh with VAT breakdown, not an invoice.")
                    .WithExample("prices", "now", "--area", "DK1");
                b.AddCommand<PriceToday>("today")
                    .WithDescription("Today in Europe/Copenhagen (DST-aware half-open day).")
                    .WithExample("prices", "today", "--area", "DK1");
                b.AddCommand<PriceTomorrow>("tomorrow")
                    .WithDescription("Tomorrow in Europe/Copenhagen; unpublished prices are not inferred.")
                    .WithExample("prices", "tomorrow", "--area", "DK2");
                b.AddCommand<PriceRange>("range")
                    .WithDescription("Historical or future half-open range; --from/--to require offsets.")
                    .WithExample("prices", "range", "--from", "2026-03-29T00:00:00Z", "--to", "2026-03-30T00:00:00Z");
            });
        });
        try
        {
            int code = await app.RunAsync(args, cancellationToken).ConfigureAwait(false);
            if (json && help.GetStringBuilder().Length > 0)
            {
                new CommandOutput(stdout).Write(
                    true,
                    new DataEnvelope(new { text = help.ToString() }, null, null, []),
                    [],
                    []
                );
            }
            return code;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return await new CommandErrors(stdout, stderr)
                .WriteAsync(error, json, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static void ApplyHelpProvider(IConfigurator config) =>
        config.SetHelpProvider(new CliHelpProvider(config.Settings));

    /// <summary>Assembly informational version without source-revision suffix, reported by --version.</summary>
    private static string InformationalVersion() =>
        typeof(CliApplication)
            .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];

    private sealed class Registrar(CommandRuntime runtime) : ITypeRegistrar
    {
        private readonly Dictionary<Type, List<Func<Resolver, object>>> _factories = [];

        private void Add(Type type, Func<Resolver, object> factory)
        {
            if (!_factories.TryGetValue(type, out List<Func<Resolver, object>>? list))
            {
                list = [];
                _factories.Add(type, list);
            }
            list.Add(factory);
        }

        public void Register(Type service, Type implementation) =>
            Add(service, resolver => resolver.Create(implementation));

        public void RegisterInstance(Type service, object implementation) => Add(service, _ => implementation);

        public void RegisterLazy(Type service, Func<object> factory) => Add(service, _ => factory());

        public ITypeResolver Build() => new Resolver(_factories, runtime);
    }

    private sealed class Resolver(Dictionary<Type, List<Func<Resolver, object>>> factories, CommandRuntime runtime)
        : ITypeResolver
    {
        public object Create(Type type) =>
            Activator.CreateInstance(
                type,
                type.GetConstructors()
                    .OrderByDescending(c => c.GetParameters().Length)
                    .First()
                    .GetParameters()
                    .Select(p => Resolve(p.ParameterType))
                    .ToArray()
            )!;

        public object? Resolve(Type? type)
        {
            if (type is null)
            {
                return null;
            }
            if (type == typeof(CommandRuntime))
            {
                return runtime;
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                Type element = type.GetGenericArguments()[0];
                List<Func<Resolver, object>> list = factories.GetValueOrDefault(element) ?? [];
                var array = Array.CreateInstance(element, list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    array.SetValue(list[i](this), i);
                }
                return array;
            }
            return factories.TryGetValue(type, out List<Func<Resolver, object>>? entries) ? entries[^1](this) : null;
        }
    }
}
