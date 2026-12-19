using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Stroem.Cli;

/// <summary>Explicit electricity agreement and grid selection.</summary>
/// <param name="CompanySlug">Company slug.</param><param name="CompanyName">Company name.</param><param name="ProductId">Product ID.</param><param name="ProductName">Product name.</param><param name="ProductType">Product type.</param><param name="PriceArea">Price area.</param><param name="SupplierId">Grid supplier ID.</param><param name="SupplierName">Grid supplier name.</param><param name="CustomerGroup">Customer group ID.</param><param name="AgreementStart">Agreement start.</param><param name="FixedPrice">Fixed price.</param>
public sealed record Profile(string CompanySlug, string CompanyName, string ProductId, string ProductName, string? ProductType, string PriceArea, string SupplierId, string SupplierName, string? CustomerGroup, DateOnly? AgreementStart, decimal? FixedPrice)
{
    /// <summary>Price area explicitly verified for the grid supplier.</summary>
    public string? SupplierArea { get; init; }
    /// <summary>Price area explicitly verified for the product.</summary>
    public string? ProductArea { get; init; }
}

/// <summary>Stores an explicit profile in SQLite.</summary>
public sealed class ProfileStore
{
    private readonly LocalDatabase _database;
    private readonly TimeProvider _clock;

    /// <summary>Opens the default per-user database or an explicit path.</summary>
    public ProfileStore(string? path = null, TimeProvider? clock = null) { _database = new LocalDatabase(path); _clock = clock ?? TimeProvider.System; }

    /// <summary>Returns when the selection was last saved, or null if missing.</summary>
    public DateTimeOffset? ReadUpdatedAt()
    {
        using SqliteConnection connection = _database.Open();
        using SqliteCommand command = connection.CreateCommand();
        return ReadRow(command)?.UpdatedAt;
    }

    /// <summary>Reads the profile, or null when none is selected.</summary>
    public Profile? Read()
    {
        using SqliteConnection connection = _database.Open();
        using SqliteCommand command = connection.CreateCommand();
        return ReadRow(command)?.Profile;
    }

    /// <summary>Intentionally replaces the complete selection; callers must verify catalogue IDs.</summary>
    public void ReplaceCompleteSelection(Profile profile) => SaveCore(profile, true);

    /// <summary>Atomically replaces the profile.</summary>
    public void Save(Profile profile) => SaveCore(profile, false);

    private void SaveCore(Profile profile, bool completeReplacement)
    {
        Validate(profile);
        using SqliteConnection connection = _database.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        Profile? previous = ReadRow(command)?.Profile;
        if (!completeReplacement) { ValidateReplacement(previous, profile); }
        command.CommandText = "INSERT INTO profile(id,value,updated) VALUES(1,$value,$updated) ON CONFLICT(id) DO UPDATE SET value=excluded.value,updated=excluded.updated";
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(profile));
        command.Parameters.AddWithValue("$updated", _clock.GetUtcNow().UtcTicks);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private static (Profile Profile, DateTimeOffset UpdatedAt)? ReadRow(SqliteCommand command)
    {
        command.CommandText = "SELECT value, updated FROM profile WHERE id=1";
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) { return null; }
        if (reader.GetValue(0) is not string json) { throw new InvalidDataException("The stored profile is not text."); }
        if (reader.GetValue(1) is not long ticks || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            throw new InvalidDataException("The stored profile timestamp is invalid.");
        }
        return (DeserializeProfile(json), new DateTimeOffset(ticks, TimeSpan.Zero));
    }

    private static Profile DeserializeProfile(string json)
    {
        Profile profile = JsonSerializer.Deserialize<Profile>(json) ?? throw new InvalidDataException("The stored profile is null.");
        try { Validate(profile); }
        catch (ArgumentException error) { throw new InvalidDataException("The stored profile is invalid.", error); }
        return profile;
    }

    private static void Validate(Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.CompanySlug);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.CompanyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.ProductId);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.ProductName);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.SupplierId);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.SupplierName);
        if (profile.PriceArea is not ("DK1" or "DK2") || profile.SupplierArea != profile.PriceArea || profile.ProductArea != profile.PriceArea)
        {
            throw new ArgumentException("Product and supplier must be explicitly verified for the selected price area.", nameof(profile));
        }
    }

    private static void ValidateReplacement(Profile? previous, Profile profile)
    {
        if (previous is null) { return; }
        ValidateAgreementChange(previous, profile);
        ValidateSupplierChange(previous, profile);
    }

    private static void ValidateAgreementChange(Profile previous, Profile profile)
    {
        bool changed = previous.CompanySlug != profile.CompanySlug || previous.ProductId != profile.ProductId || previous.PriceArea != profile.PriceArea;
        if (changed && (profile.AgreementStart is not null || profile.FixedPrice is not null))
        {
            throw new ArgumentException("Clear agreement settings when changing the agreement.", nameof(profile));
        }
    }

    private static void ValidateSupplierChange(Profile previous, Profile profile)
    {
        bool changed = previous.SupplierId != profile.SupplierId || previous.PriceArea != profile.PriceArea;
        if (changed && profile.CustomerGroup is not null)
        {
            throw new ArgumentException("Clear the customer group when changing the supplier.", nameof(profile));
        }
    }

    /// <summary>Removes the selected profile.</summary>
    public void Clear()
    {
        using SqliteConnection connection = _database.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "DELETE FROM profile WHERE id = 1";
        command.ExecuteNonQuery();
    }

}
