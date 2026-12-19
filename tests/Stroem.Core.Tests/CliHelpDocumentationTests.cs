using System.Diagnostics;
using System.Text.Json;
using Stroem.Cli;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Executable help documentation coverage.</summary>
public sealed class CliHelpDocumentationTests
{
    /// <summary>T001-TC01: root help describes every branch.</summary>
    [Fact]
    public async Task T001_TC01_Root_describes_branches()
    {
        string output = await Help("--help");
        Assert.Contains("Discover providers and agreements", output);
        Assert.Contains("Discover grid suppliers", output);
        Assert.Contains("Manage the local selection", output);
        Assert.Contains("Inspect electricity prices", output);
    }

    /// <summary>T001-TC02: every help level renders its own examples.</summary>
    [Theory]
    [InlineData("", "", "companies search --help")]
    [InlineData("companies", "", "companies search --json")]
    [InlineData("grid", "", "grid list --json")]
    [InlineData("profile", "", "profile show")]
    [InlineData("prices", "", "prices now")]
    [InlineData("companies", "search", "companies search --json")]
    [InlineData("grid", "list", "grid list --json")]
    [InlineData("grid", "find", "grid find --postal-code 2100")]
    [InlineData("profile", "show", "profile show")]
    [InlineData("profile", "clear", "profile clear")]
    [InlineData("profile", "select", "profile select --area DK1")]
    [InlineData("prices", "now", "prices now --area DK1")]
    [InlineData("prices", "today", "prices today --area DK1")]
    [InlineData("prices", "tomorrow", "prices tomorrow --area DK2")]
    [InlineData("prices", "range", "prices range --from")]
    public async Task T001_TC02_Help_renders_examples(string branch, string command, string example)
    {
        ArgumentNullException.ThrowIfNull(branch);
        string[] args = new[] { branch, command, "--help" }.Where(s => s.Length > 0).ToArray();
        string output = await Help(args);
        Assert.Contains("EXAMPLES:", output);
        Assert.Contains(example, string.Join(' ', output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        if (branch.Length == 0)
        {
            Assert.Contains("prices now", output);
        }
    }

    /// <summary>T001-TC03: formerly undocumented options have descriptions.</summary>
    [Fact]
    public async Task T001_TC03_Options_are_described()
    {
        string select = await Help("profile", "select", "--help");
        Assert.Contains("Exact company slug from companies search", select);
        Assert.Contains("Exact agreement ID from companies search", select);
        string find = await Help("grid", "find", "--help");
        Assert.Contains("Latitude in decimal degrees", find);
        Assert.Contains("Longitude in decimal degrees", find);
        Assert.Contains("not --postal-code", find);
    }

    /// <summary>T001-TC04: JSON help wraps the rendered example.</summary>
    [Fact]
    public async Task T001_TC04_Json_help_contains_example()
    {
        string output = await Help("prices", "range", "--help", "--json");
        using var document = JsonDocument.Parse(output);
        string text = document.RootElement.GetProperty("data").GetProperty("text").GetString()!;
        Assert.Contains("EXAMPLES:", text);
        Assert.Contains("prices range --from", text);
        Assert.DoesNotContain("NOTES:", text);
    }

    private static async Task<string> Help(params string[] args)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        process.StartInfo.ArgumentList.Add(typeof(Profile).Assembly.Location);
        foreach (string arg in args)
        {
            process.StartInfo.ArgumentList.Add(arg);
        }
        Assert.True(process.Start());
        string output = await process.StandardOutput.ReadToEndAsync();
        string errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, errors);
        return output;
    }
}
