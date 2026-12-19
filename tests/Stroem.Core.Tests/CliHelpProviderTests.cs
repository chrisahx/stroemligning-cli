using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Stroem.Cli;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Extended help behavior.</summary>
public sealed class CliHelpProviderTests
{
    /// <summary>Verify help behavior.</summary>
    [Fact]
    public async Task T002_TC01_Root_guidance()
    {
        string text = await Help("--help");
        Assert.Contains("anonymous Strømligning", text);
        Assert.Contains("stroem <group> <command> --help", text);
        Assert.Contains("data.text", text);
        Assert.Contains("--json", text);
    }

    /// <summary>Verify help behavior.</summary>
    [Theory]
    [InlineData("profile", "select", "Replace the complete local selection", "real contract")]
    [InlineData("prices", "range", "half-open [from, to)", "explicit ISO 8601 offsets")]
    [InlineData("grid", "find", "never selects automatically", "profile select --grid <ID>")]
    public async Task T002_TC02_Command_notes(string group, string command, string first, string second)
    {
        string text = await Help(group, command, "--help");
        Assert.Contains("NOTES:", text);
        Assert.Contains(first, text);
        Assert.Contains(second, text);
        if (command == "select")
        {
            Assert.Contains("required IDs", text);
        }
    }

    /// <summary>Verify help behavior.</summary>
    [Fact]
    public async Task T002_TC03_Show_has_no_notes()
    {
        string text = await Help("profile", "show", "--help");
        Assert.DoesNotContain("NOTES:", text);
    }

    /// <summary>Verify help behavior.</summary>
    [Theory]
    [InlineData("companies", "search", "Search providers and agreements by name or ID", "companies search --json")]
    [InlineData("prices", "now", "Current full price", "prices now --area DK1")]
    public async Task T002_TC04_Default_help_remains(string group, string command, string description, string example)
    {
        string text = await Help(group, command, "--help");
        Assert.Contains(description, text);
        Assert.Contains("OPTIONS:", text);
        Assert.Contains("EXAMPLES:", text);
        Assert.Contains(example, text);
    }

    /// <summary>Verify help behavior.</summary>
    [Fact]
    public async Task T002_TC05_Json_contains_notes()
    {
        string output = await Help("profile", "select", "--help", "--json");
        using var document = JsonDocument.Parse(output);
        string text = document.RootElement.GetProperty("data").GetProperty("text").GetString()!;
        Assert.Contains("NOTES:", text);
        Assert.Contains("Replace the complete local selection", text);
    }

    /// <summary>T002-TC06: cache-backed catalogue and direct location lookup provenance.</summary>
    [Fact]
    public async Task T002_TC06_Catalogue_help_describes_api_and_cache()
    {
        string search = string.Join(
            ' ',
            (await Help("companies", "search", "--help")).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        );
        string grid = string.Join(
            ' ',
            (await Help("grid", "list", "--help")).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        );
        string root = string.Join(
            ' ',
            (await Help("--help")).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        );
        string find = string.Join(
            ' ',
            (await Help("grid", "find", "--help")).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        );
        Assert.Contains("Search providers and agreements by name or ID", search);
        Assert.Contains("NOTES:", search);
        Assert.Contains("Strømligning API through the local cache", search);
        Assert.Contains("HTTP on cache miss or expiry", search);
        Assert.Contains("Filtering is local", search);
        Assert.DoesNotContain("without HTTP", search);
        Assert.Contains("NOTES:", grid);
        Assert.Contains("Strømligning API through the local cache", grid);
        Assert.Contains("HTTP on cache miss or expiry", grid);
        Assert.DoesNotContain("local database", grid);
        Assert.Contains("Strømligning API", root);
        Assert.Contains("cached locally", root);
        Assert.Contains("Filtering the fetched catalogue is local", root);
        Assert.DoesNotContain("Search providers and agreements locally", root);
        Assert.Contains("API location lookup is not cached", find);
    }

    private static async Task<string> Help(params string[] args)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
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
