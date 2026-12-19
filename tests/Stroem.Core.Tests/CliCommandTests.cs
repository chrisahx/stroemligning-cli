using System.Diagnostics;
using System.Reflection;
using Stroem.Cli;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Executable command coverage.</summary>
public sealed class CliCommandTests
{
    /// <summary>T003-TC10: help lists the command groups.</summary>
    [Fact]
    public async Task T003_TC10_Help_describes_discovery_profile_and_prices()
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        process.StartInfo.ArgumentList.Add(typeof(Profile).Assembly.Location);
        process.StartInfo.ArgumentList.Add("--help");
        Assert.True(process.Start());
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        Assert.Contains("profile", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("prices", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("companies", output, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>T003-TC02: clearing a profile persists across invocations.</summary>
    [Fact]
    public async Task T003_TC02_Clear_persists()
    {
        using var directory = new TestDirectory();
        var profile = new Profile(
            "company",
            "Company",
            "product",
            "Product",
            "variable",
            "DK1",
            "grid",
            "Grid",
            null,
            null,
            null
        )
        {
            SupplierArea = "DK1",
            ProductArea = "DK1",
        };
        new ProfileStore(directory.Path).Save(profile);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        process.StartInfo.ArgumentList.Add(typeof(Profile).Assembly.Location);
        foreach (string argument in new[] { "profile", "clear", "--database", directory.Path })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }
        Assert.True(process.Start());
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        Assert.Null(new ProfileStore(directory.Path).Read());
    }

    /// <summary>T003-TC02: an empty profile is explicitly identified.</summary>
    [Fact]
    public async Task T003_TC02_Empty_profile_is_explicit()
    {
        using var directory = new TestDirectory();
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        process.StartInfo.ArgumentList.Add(typeof(Profile).Assembly.Location);
        foreach (string argument in new[] { "profile", "show", "--database", directory.Path })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }
        Assert.True(process.Start());
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        Assert.Contains("no provider/agreement selected", output, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Installer contract: --version reports the assembly version and touches no state.</summary>
    [Fact]
    public async Task Version_reports_the_assembly_informational_version()
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        process.StartInfo.ArgumentList.Add(typeof(Profile).Assembly.Location);
        process.StartInfo.ArgumentList.Add("--version");
        Assert.True(process.Start());
        string output = await process.StandardOutput.ReadToEndAsync();
        string errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        string expected = typeof(CliApplication)
            .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];
        Assert.Equal(expected, output.Trim());
        Assert.Matches(@"^\d+\.\d+\.\d+", output.Trim());
        Assert.Equal(string.Empty, errors);
    }
}
