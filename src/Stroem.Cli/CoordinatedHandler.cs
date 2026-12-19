using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Stroem.Core;

namespace Stroem.Cli;

/// <summary>Coordinates requests through durable local route quotas.</summary>
public sealed class CoordinatedHandler : DelegatingHandler
{
    private readonly LocalDatabase _database;
    private readonly TimeProvider _clock;

    /// <summary>Creates a quota-coordinating handler.</summary>
    public CoordinatedHandler(string? path, HttpMessageHandler innerHandler, TimeProvider? clock = null) : base(innerHandler)
    {
        _database = new LocalDatabase(path);
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        string route = request.RequestUri!.AbsolutePath;
        using FileStream routeLock = await AcquireRouteLockAsync(route, cancellationToken).ConfigureAwait(false);
        long sequence = Reserve(route, cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(100));
        HttpResponseMessage response = await base.SendAsync(request, timeout.Token).ConfigureAwait(false);
        try { Observe(route, sequence, response, _clock.GetUtcNow()); }
        catch { response.Dispose(); throw; }
        return response;
    }

    private async Task<FileStream> AcquireRouteLockAsync(string route, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_database.LockDirectory);
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(route)));
        string path = Path.Combine(_database.LockDirectory, name + ".lock");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken).ConfigureAwait(false); }
        }
    }

    private static DateTimeOffset RetryAt(HttpResponseMessage response, DateTimeOffset now, DateTimeOffset reset)
    {
        if (!response.Headers.TryGetValues("Retry-After", out IEnumerable<string>? values)) { return reset; }
        string? value = values.FirstOrDefault();
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) && seconds > 0) { return now.AddSeconds(seconds); }
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date) && date > now ? date : reset;
    }

    private long Reserve(string route, CancellationToken cancellationToken)
    {
        long? heldServerReset = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (long sequence, long end, DateTimeOffset sampled, long? serverReset) = ReserveWindow(route, heldServerReset);
            cancellationToken.ThrowIfCancellationRequested();
            DateTimeOffset now = _clock.GetUtcNow();
            cancellationToken.ThrowIfCancellationRequested();
            if (now < sampled) { throw new RateLimitException(sampled); }
            if (now.UtcTicks < end) { return sequence; }
            heldServerReset = serverReset;
        }
    }

    private (long Sequence, long WindowEnd, DateTimeOffset Sampled, long? ServerReset) ReserveWindow(string route, long? heldServerReset)
    {
        using SqliteConnection connection = _database.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        DateTimeOffset now = _clock.GetUtcNow();
        long length = TimeSpan.FromMinutes(15).Ticks;
        long end = (now.UtcTicks / length + 1) * length;
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO quota(route,blocked,window_end,count) VALUES($route,0,$end,0) ON CONFLICT(route) DO NOTHING";
        command.Parameters.AddWithValue("$route", route);
        command.Parameters.AddWithValue("$end", end);
        command.ExecuteNonQuery();
        command.CommandText = "SELECT blocked, window_end, count, sequence, server_remaining, server_reset FROM quota WHERE route=$route";
        long blocked;
        long windowEnd;
        long count;
        long sequence;
        long? remaining;
        long reset;
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            reader.Read();
            blocked = reader.GetInt64(0);
            windowEnd = reader.GetInt64(1);
            count = reader.GetInt64(2);
            sequence = reader.GetInt64(3);
            remaining = reader.IsDBNull(4) ? null : reader.GetInt64(4);
            reset = reader.GetInt64(5);
        }
        if (windowEnd > end) { throw new RateLimitException(new DateTimeOffset(windowEnd - length, TimeSpan.Zero)); }
        if (windowEnd < end) { count = 0; }
        if (reset <= now.UtcTicks) { remaining = null; }
        // A re-reservation in a new local window keeps the same server slot until its reset.
        bool holdsServerSlot = heldServerReset == reset && remaining.HasValue;
        long deadline = Math.Max(Math.Max(blocked, count >= 15 ? end : 0), remaining == 0 && !holdsServerSlot ? reset : 0);
        if (deadline > now.UtcTicks) { throw new RateLimitException(new DateTimeOffset(deadline, TimeSpan.Zero)); }
        command.CommandText = "UPDATE quota SET window_end=$end,count=$count,sequence=$sequence,server_remaining=$remaining WHERE route=$route";
        command.Parameters.AddWithValue("$count", count + 1);
        command.Parameters.AddWithValue("$sequence", sequence + 1);
        command.Parameters.AddWithValue("$remaining", remaining.HasValue ? Math.Max(0, remaining.Value - (holdsServerSlot ? 0 : 1)) : DBNull.Value);
        command.ExecuteNonQuery();
        transaction.Commit();
        return (sequence + 1, end, now, remaining.HasValue ? reset : null);
    }

    private static (long Blocked, long? Remaining, long Reset) ParseFeedback(HttpResponseMessage response, DateTimeOffset now)
    {
        int? resetSeconds = ReadNonNegativeHeader(response, "RateLimit-Reset");
        DateTimeOffset reset = resetSeconds > 0
            ? now.AddSeconds(resetSeconds.Value)
            : new DateTimeOffset((now.UtcTicks / TimeSpan.FromMinutes(15).Ticks + 1) * TimeSpan.FromMinutes(15).Ticks, TimeSpan.Zero);
        long? remaining = ReadNonNegativeHeader(response, "RateLimit-Remaining");
        long blocked = response.StatusCode == HttpStatusCode.TooManyRequests ? RetryAt(response, now, reset).UtcTicks : 0;
        return (blocked, remaining, reset.UtcTicks);
    }

    private static int? ReadNonNegativeHeader(HttpResponseMessage response, string name)
    {
        return response.Headers.TryGetValues(name, out IEnumerable<string>? values) &&
            int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value >= 0 ? value : null;
    }

    private void Observe(string route, long sequence, HttpResponseMessage response, DateTimeOffset now)
    {
        (long blocked, long? remaining, long resetTicks) = ParseFeedback(response, now);
        using SqliteConnection connection = _database.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT sequence,server_remaining,server_reset FROM quota WHERE route=$route";
        command.Parameters.AddWithValue("$route", route);
        long currentSequence;
        long? currentRemaining;
        long currentReset;
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            reader.Read();
            currentSequence = reader.GetInt64(0);
            currentRemaining = reader.IsDBNull(1) ? null : reader.GetInt64(1);
            currentReset = reader.GetInt64(2);
        }
        if (remaining.HasValue)
        {
            long available = Math.Max(0, remaining.Value - (currentSequence - sequence));
            if (currentReset <= now.UtcTicks) { currentRemaining = null; }
            currentRemaining = Math.Min(currentRemaining ?? available, available);
            currentReset = Math.Max(currentReset, resetTicks);
        }
        command.CommandText = "UPDATE quota SET blocked=MAX(blocked,$blocked),server_remaining=$remaining,server_reset=$reset WHERE route=$route";
        command.Parameters.AddWithValue("$blocked", blocked);
        command.Parameters.AddWithValue("$remaining", currentRemaining.HasValue ? currentRemaining.Value : DBNull.Value);
        command.Parameters.AddWithValue("$reset", currentReset);
        command.ExecuteNonQuery();
        transaction.Commit();
    }
}
