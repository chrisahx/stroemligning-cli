using Stroem.Cli;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Temporary directory canonicalization tests.</summary>
public sealed class TestDirectoryTests
{
    /// <summary>Canonicalizes a link at the root or in its ancestors.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T005_TC01_TC02_SymlinkRootAndAncestor(bool child)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        using var scratch = new TestDirectory();
        string root = System.IO.Path.GetDirectoryName(scratch.Path)!;
        string real = System.IO.Path.Combine(root, "real");
        string alias = System.IO.Path.Combine(root, "alias");
        Directory.CreateDirectory(System.IO.Path.Combine(real, "child"));
        Directory.CreateSymbolicLink(alias, real);
        string input = child ? System.IO.Path.Combine(alias, "child") : alias;
        using var directory = new TestDirectory(input);
        string expectedRoot = child ? System.IO.Path.Combine(real, "child") : real;
        Assert.Equal(expectedRoot, Directory.GetParent(System.IO.Path.GetDirectoryName(directory.Path)!)!.FullName);
        var profile = new Profile(
            "company",
            "Company",
            "product",
            "Product",
            "fixed",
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
        Assert.Equal(profile, new ProfileStore(directory.Path).Read());
    }

    /// <summary>Fixtures own only their unique directories.</summary>
    [Fact]
    public void T005_TC03_UniqueAndOwnedCleanup()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        using var scratch = new TestDirectory();
        string root = System.IO.Path.GetDirectoryName(scratch.Path)!;
        string sentinel = System.IO.Path.Combine(root, "sentinel");
        File.WriteAllText(sentinel, "keep");
        string alias = System.IO.Path.Combine(root, "alias");
        Directory.CreateSymbolicLink(alias, root);
        var first = new TestDirectory(alias);
        using var second = new TestDirectory(alias);
        string firstDir = System.IO.Path.GetDirectoryName(first.Path)!;
        string secondDir = System.IO.Path.GetDirectoryName(second.Path)!;
        Assert.NotEqual(firstDir, secondDir);
        first.Dispose();
        Assert.False(Directory.Exists(firstDir));
        Assert.True(Directory.Exists(secondDir));
        Assert.True(Directory.Exists(root));
        Assert.True(Directory.Exists(alias));
        Assert.Equal("keep", File.ReadAllText(sentinel));
    }
}
