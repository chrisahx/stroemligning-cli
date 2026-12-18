using Stroem.Cli;
using Xunit;

namespace Stroem.Core.Tests;

/// <summary>SQLite selection persistence tests.</summary>
public sealed class ProfileTests
{
    /// <summary>T003-TC12: an explicit complete replacement can change all settings atomically.</summary>
    [Fact]
    public void T003_TC12_CompleteReplacement()
    {
        using var directory = new TestDirectory();
        var store = new ProfileStore(directory.Path);
        var previous = new Profile("old", "Old", "old-product", "Old product", "variable", "DK1", "old-grid", "Old grid", null, null, null) { SupplierArea = "DK1", ProductArea = "DK1" };
        var replacement = new Profile("new", "New", "new-product", "New product", "fixed", "DK2", "new-grid", "New grid", "group", new DateOnly(2026, 1, 1), 0.7m) { SupplierArea = "DK2", ProductArea = "DK2" };
        store.Save(previous);
        store.ReplaceCompleteSelection(replacement);
        Assert.Equal(replacement, new ProfileStore(directory.Path).Read());
        Assert.Throws<ArgumentException>(() => store.ReplaceCompleteSelection(replacement with { SupplierArea = "DK1" }));
        Assert.Equal(replacement, store.Read());
    }

    /// <summary>TC01: selection persists across independent stores.</summary>
    [Fact]
    public void T002_TC01_ProfileRoundTrip()
    {
        using var directory = new TestDirectory();
        string path = directory.Path;
        var first = new ProfileStore(path);
        Assert.Null(first.Read());
        var profile = new Profile("company", "Company", "product", "Product", "fixed", "DK1", "grid", "Grid", "group", new DateOnly(2026, 1, 1), 0.42m) { SupplierArea = "DK1", ProductArea = "DK1" };
        first.Save(profile);
        Assert.Equal(profile, new ProfileStore(path).Read());
    }

    /// <summary>TC01: selection save time is durable and disappears on clear.</summary>
    [Fact]
    public void T002_TC01_UpdatedTimestamp()
    {
        using var directory = new TestDirectory();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        var store = new ProfileStore(directory.Path, clock);
        Assert.Null(store.ReadUpdatedAt());
        var profile = new Profile("company", "Company", "product", "Product", null, "DK1", "grid", "Grid", null, null, null) { SupplierArea = "DK1", ProductArea = "DK1" };
        store.Save(profile);
        DateTimeOffset saved = Assert.IsType<DateTimeOffset>(new ProfileStore(directory.Path).ReadUpdatedAt());
        Assert.Equal(clock.GetUtcNow(), saved);
        store.Clear();
        Assert.Null(store.ReadUpdatedAt());
    }

    /// <summary>TC15: BLOB profile values cannot be read as missing or overwritten.</summary>
    [Fact]
    public void T002_TC15_BlobProfileCannotBeReadOrReplaced()
    {
        using var directory = new TestDirectory();
        var store = new ProfileStore(directory.Path);
        Assert.Null(store.Read());
        Assert.Null(store.ReadUpdatedAt());
        var profile = new Profile("company", "Company", "old", "Old", null, "DK1", "grid", "Grid", null, null, null) { SupplierArea = "DK1", ProductArea = "DK1" };
        store.Save(profile);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        connection.Open();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE profile SET value=x'7B7D'";
        command.ExecuteNonQuery();
        Assert.Throws<InvalidDataException>(() => store.Read());
        Assert.Throws<InvalidDataException>(() => store.ReadUpdatedAt());
        Assert.Throws<InvalidDataException>(() => store.Save(profile with { ProductId = "new" }));
        command.CommandText = "SELECT typeof(value) || ':' || hex(value) FROM profile WHERE id=1";
        Assert.Equal("blob:7B7D", command.ExecuteScalar());
    }

    /// <summary>TC15: replacement never overwrites a stored BLOB.</summary>
    [Fact]
    public void T002_TC15_SaveRejectsBlob()
    {
        using var directory = new TestDirectory();
        var store = new ProfileStore(directory.Path);
        var profile = new Profile("company", "Company", "old", "Old", null, "DK1", "grid", "Grid", null, null, null) { SupplierArea = "DK1", ProductArea = "DK1" };
        store.Save(profile);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        connection.Open();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE profile SET value=x'7B7D'";
        command.ExecuteNonQuery();
        command.CommandText = "SELECT typeof(value) || ':' || hex(value) || ':' || quote(updated) FROM profile";
        object? before = command.ExecuteScalar();
        Assert.StartsWith("blob:7B7D:", Assert.IsType<string>(before), StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => store.Save(profile with { ProductId = "new" }));
        Assert.Equal(before, command.ExecuteScalar());
    }

    /// <summary>TC15: malformed timestamps cannot be read as missing or overwritten.</summary>
    [Theory]
    [InlineData("blob")]
    [InlineData("text")]
    [InlineData("negative")]
    [InlineData("overflow")]
    public void T002_TC15_InvalidTimestamp(string kind)
    {
        using var directory = new TestDirectory();
        var store = new ProfileStore(directory.Path);
        var profile = new Profile("company", "Company", "old", "Old", null, "DK1", "grid", "Grid", null, null, null) { SupplierArea = "DK1", ProductArea = "DK1" };
        store.Save(profile);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        connection.Open();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE profile SET updated=$updated";
        object invalid = kind switch { "blob" => new byte[] { 0x30, 0x31 }, "text" => "bad", "negative" => -1L, _ => 3155378976000000000L };
        command.Parameters.AddWithValue("$updated", invalid);
        command.ExecuteNonQuery();
        command.CommandText = "SELECT typeof(updated) || ':' || quote(updated) || ':' || hex(value) FROM profile";
        object? before = command.ExecuteScalar();
        Assert.Throws<InvalidDataException>(() => store.ReadUpdatedAt());
        Assert.Throws<InvalidDataException>(() => store.Read());
        Assert.Throws<InvalidDataException>(() => store.Save(profile with { ProductId = "new" }));
        Assert.Equal(before, command.ExecuteScalar());
    }

    /// <summary>TC03: invalid selection cannot replace a valid profile.</summary>
    [Fact]
    public void T002_TC03_InvalidProfileIsAtomic()
    {
        using var directory = new TestDirectory();
        string path = directory.Path;
        var store = new ProfileStore(path);
        var profile = new Profile("company", "Company", "product", "Product", "fixed", "DK1", "grid", "Grid", "group", null, null) { SupplierArea = "DK1", ProductArea = "DK1" };
        store.Save(profile);
        Assert.Throws<ArgumentException>(() => store.Save(profile with { PriceArea = "DK3" }));
        Assert.Throws<ArgumentException>(() => store.Save(profile with { ProductId = "" }));
        Assert.Throws<ArgumentException>(() => store.Save(profile with { SupplierArea = "DK2" }));
        Assert.Equal(profile, store.Read());
    }

    /// <summary>TC02: changing agreement or grid cannot silently retain old settings.</summary>
    [Fact]
    public void T002_TC02_RejectsStaleOptions()
    {
        using var directory = new TestDirectory();
        var store = new ProfileStore(directory.Path);
        var original = new Profile("company", "Company", "old", "Old", "fixed", "DK1", "grid", "Grid", "group", new DateOnly(2026, 1, 1), 0.42m) { SupplierArea = "DK1", ProductArea = "DK1" };
        store.Save(original);
        Assert.Throws<ArgumentException>(() => store.Save(original with { ProductId = "new" }));
        Assert.Throws<ArgumentException>(() => store.Save(original with { SupplierId = "new-grid" }));
        Assert.Equal(original, store.Read());
    }

    /// <summary>TC08: an invalid database produces a useful failure without resetting it.</summary>
    [Fact]
    public void T002_TC08_InvalidDatabase()
    {
        using var directory = new TestDirectory();
        string path = directory.Path;
        File.WriteAllText(path, "not sqlite");
        Exception error = Assert.Throws<InvalidOperationException>(() => new ProfileStore(path));
        Assert.Contains("database", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("not sqlite", File.ReadAllText(path));
    }

    /// <summary>TC08: a corrupt profile is not mistaken for a missing selection.</summary>
    [Fact]
    public void T002_TC08_NullProfileIsFailure()
    {
        using var directory = new TestDirectory();
        var store = new ProfileStore(directory.Path);
        var profile = new Profile("company", "Company", "product", "Product", null, "DK1", "grid", "Grid", null, null, null) { SupplierArea = "DK1", ProductArea = "DK1" };
        store.Save(profile);
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE profile SET value='null'";
            command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidDataException>(() => store.Read());
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE profile SET value='{}'";
            command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidDataException>(() => store.Read());
    }

    /// <summary>TC08: an unrelated SQLite database is not adopted or altered.</summary>
    [Fact]
    public void T002_TC08_ForeignDatabase()
    {
        using var directory = new TestDirectory();
        string path = directory.Path;
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE foreign_data(value TEXT); INSERT INTO foreign_data VALUES('preserve')";
            command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(() => new ProfileStore(path));
        using var check = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False");
        check.Open();
        using Microsoft.Data.Sqlite.SqliteCommand verify = check.CreateCommand();
        verify.CommandText = "SELECT value FROM foreign_data";
        Assert.Equal("preserve", verify.ExecuteScalar());
    }

    /// <summary>TC12: a detected symlink alias is rejected before use.</summary>
    [Fact]
    public void T002_TC12_SymlinkPathRejected()
    {
        if (OperatingSystem.IsWindows()) { return; }
        using var directory = new TestDirectory();
        _ = new ProfileStore(directory.Path);
        string root = Path.GetDirectoryName(directory.Path)!;
        string alias = Path.Combine(root, "alias");
        Directory.CreateSymbolicLink(alias, root);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => new ProfileStore(Path.Combine(alias, "state.db")));
        Assert.Contains("symbolic", error.Message, StringComparison.OrdinalIgnoreCase);
        File.Delete(alias);
    }

    /// <summary>TC17: a near-reserved foreign table must not be adopted.</summary>
    [Fact]
    public void T002_TC17_ForeignSqliteXTableIsPreserved()
    {
        using var directory = new TestDirectory();
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE sqliteXdata(value TEXT); INSERT INTO sqliteXdata VALUES('preserve')";
            command.ExecuteNonQuery();
        }
        byte[] before = File.ReadAllBytes(directory.Path);
        Assert.Throws<InvalidOperationException>(() => new ProfileStore(directory.Path));
        Assert.Equal(before, File.ReadAllBytes(directory.Path));
        using var check = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        check.Open();
        using Microsoft.Data.Sqlite.SqliteCommand verify = check.CreateCommand();
        verify.CommandText = "SELECT value FROM sqliteXdata";
        Assert.Equal("preserve", verify.ExecuteScalar());
        verify.CommandText = "PRAGMA application_id";
        Assert.Equal(0L, verify.ExecuteScalar());
        verify.CommandText = "PRAGMA user_version";
        Assert.Equal(0L, verify.ExecuteScalar());
        verify.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name='sqliteXdata' AND type='table' AND sql='CREATE TABLE sqliteXdata(value TEXT)'";
        Assert.Equal(1L, verify.ExecuteScalar());
        verify.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('profile','cache','quota')";
        Assert.Equal(0L, verify.ExecuteScalar());
    }

    /// <summary>TC17: other near-prefix object names remain foreign.</summary>
    [Fact]
    public void T002_TC17_ForeignSqliteDigitTableIsPreserved()
    {
        using var directory = new TestDirectory();
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE sqlite9data(value TEXT); INSERT INTO sqlite9data VALUES('preserve')";
            command.ExecuteNonQuery();
        }
        byte[] before = File.ReadAllBytes(directory.Path);
        Assert.Throws<InvalidOperationException>(() => new ProfileStore(directory.Path));
        Assert.Equal(before, File.ReadAllBytes(directory.Path));
    }

    /// <summary>TC14: foreign-owned empty databases are never adopted.</summary>
    [Fact]
    public void T002_TC14_ForeignOwnedEmptyDatabase()
    {
        using var directory = new TestDirectory();
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA application_id=12345; PRAGMA user_version=0";
            command.ExecuteNonQuery();
        }
        byte[] before = File.ReadAllBytes(directory.Path);
        Assert.Throws<InvalidOperationException>(() => new ProfileStore(directory.Path));
        Assert.Equal(before, File.ReadAllBytes(directory.Path));
        using var check = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        check.Open();
        using Microsoft.Data.Sqlite.SqliteCommand verify = check.CreateCommand();
        verify.CommandText = "PRAGMA application_id";
        Assert.Equal(12345L, verify.ExecuteScalar());
        verify.CommandText = "PRAGMA user_version";
        Assert.Equal(0L, verify.ExecuteScalar());
        verify.CommandText = "SELECT COUNT(*) FROM sqlite_master";
        Assert.Equal(0L, verify.ExecuteScalar());
    }

    /// <summary>TC12: foreign version one must never be treated as our schema.</summary>
    [Fact]
    public void T002_TC12_ForeignVersionOne()
    {
        using var directory = new TestDirectory();
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE profile(id INTEGER PRIMARY KEY, value TEXT NOT NULL, updated INTEGER NOT NULL); INSERT INTO profile VALUES(1,'foreign',123); PRAGMA user_version=1";
            command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(() => new ProfileStore(directory.Path).Clear());
        using var check = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        check.Open();
        using Microsoft.Data.Sqlite.SqliteCommand verify = check.CreateCommand();
        verify.CommandText = "SELECT value FROM profile WHERE id=1";
        Assert.Equal("foreign", verify.ExecuteScalar());
    }

    /// <summary>TC12: even an ownership marker cannot make an incomplete schema valid.</summary>
    [Fact]
    public void T002_TC12_IncompleteOwnedSchema()
    {
        using var directory = new TestDirectory();
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE profile(id INTEGER PRIMARY KEY, value TEXT NOT NULL, updated INTEGER NOT NULL); INSERT INTO profile VALUES(1,'foreign',123); PRAGMA application_id=1398035021; PRAGMA user_version=1";
            command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(() => new ProfileStore(directory.Path).Clear());
        using var check = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        check.Open();
        using Microsoft.Data.Sqlite.SqliteCommand verify = check.CreateCommand();
        verify.CommandText = "SELECT value FROM profile WHERE id=1";
        Assert.Equal("foreign", verify.ExecuteScalar());
    }

    /// <summary>TC08: a newer schema is rejected without changing its version.</summary>
    [Fact]
    public void T002_TC08_NewerSchema()
    {
        using var directory = new TestDirectory();
        _ = new ProfileStore(directory.Path);
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version=2";
            command.ExecuteNonQuery();
        }
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => new ProfileStore(directory.Path));
        Assert.Contains("schema version 2", error.Message, StringComparison.Ordinal);
        using var check = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False");
        check.Open();
        using Microsoft.Data.Sqlite.SqliteCommand verify = check.CreateCommand();
        verify.CommandText = "PRAGMA user_version";
        Assert.Equal(2L, verify.ExecuteScalar());
    }

    /// <summary>TC07: independent concurrent writes preserve a complete selection.</summary>
    [Fact]
    public async Task T002_TC07_ConcurrentProfileWrites()
    {
        using var directory = new TestDirectory();
        Profile[] profiles = Enumerable.Range(0, 20).Select(i => new Profile($"company-{i}", $"Company {i}", $"product-{i}", $"Product {i}", "variable", "DK1", $"grid-{i}", $"Grid {i}", null, null, null) { SupplierArea = "DK1", ProductArea = "DK1" }).ToArray();
        await Task.WhenAll(profiles.Select(profile => Task.Run(() => new ProfileStore(directory.Path).Save(profile))));
        Assert.Contains(new ProfileStore(directory.Path).Read(), profiles);
    }

    /// <summary>TC08: a locked database fails without partially replacing the profile.</summary>
    [Fact]
    public void T002_TC08_LockedWrite()
    {
        using var directory = new TestDirectory();
        var store = new ProfileStore(directory.Path);
        var original = new Profile("company", "Company", "old", "Old", null, "DK1", "grid", "Grid", null, null, null) { SupplierArea = "DK1", ProductArea = "DK1" };
        store.Save(original);
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={directory.Path};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteTransaction transaction = connection.BeginTransaction();
            Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => store.Save(original with { ProductId = "new" }));
        }
        Assert.Equal(original, store.Read());
    }

    /// <summary>TC02: replacement and clear do not retain old settings.</summary>
    [Fact]
    public void T002_TC02_ReplaceAndClear()
    {
        using var directory = new TestDirectory();
        string path = directory.Path;
        var store = new ProfileStore(path);
        var original = new Profile("company", "Company", "old", "Old", "fixed", "DK1", "grid", "Grid", "group", new DateOnly(2026, 1, 1), 0.42m) { SupplierArea = "DK1", ProductArea = "DK1" };
        store.Save(original);
        Profile replacement = original with { ProductId = "new", ProductName = "New", AgreementStart = null, FixedPrice = null };
        store.Save(replacement);
        Assert.Equal(replacement, new ProfileStore(path).Read());
        store.Clear();
        Assert.Null(new ProfileStore(path).Read());
    }
}
