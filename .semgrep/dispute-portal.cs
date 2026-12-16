// Examples for .semgrep/dispute-portal.yaml. Each "ruleid" line must be flagged by that rule and each "ok" line must
// not; `semgrep --test .semgrep` fails otherwise. Never compiled.
using System;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Npgsql;

public class Examples
{
    // ruleid: money-is-whole-cents
    public decimal Amount { get; set; }

    // ruleid: money-is-whole-cents
    private double _balance;

    // ok: money-is-whole-cents
    public long AmountInCents { get; set; }

    // ok: money-is-whole-cents
    private double _lagSeconds;

    public void Times(TimeProvider clock)
    {
        // ruleid: time-from-timeprovider
        var now = DateTimeOffset.UtcNow;
        // ruleid: time-from-timeprovider
        var local = DateTime.Now;
        // ok: time-from-timeprovider
        var fromClock = clock.GetUtcNow();
    }

    public void Ids()
    {
        // ruleid: ids-are-uuidv7
        var random = Guid.NewGuid();
        // ok: ids-are-uuidv7
        var ordered = Guid.CreateVersion7();
    }

    public void Sql(DbContext db, NpgsqlConnection connection, string name)
    {
        // ruleid: sql-from-strings
        db.Database.ExecuteSqlRaw("DELETE FROM disputes WHERE reference = '" + name + "'");
        // ruleid: sql-from-strings
        using var concatenated = new NpgsqlCommand("SELECT * FROM disputes WHERE reference = '" + name + "'", connection);
        // ruleid: sql-from-strings
        using var interpolated = new NpgsqlCommand($"SELECT * FROM disputes WHERE reference = '{name}'", connection);
        // ok: sql-from-strings
        db.Database.ExecuteSql($"DELETE FROM disputes WHERE reference = {name}");
        // ok: sql-from-strings
        using var parameterised = new NpgsqlCommand("SELECT * FROM disputes WHERE reference = @reference", connection);
    }

    public void Hashes(byte[] data, byte[] key)
    {
        // ruleid: no-weak-hash
        var weak = MD5.HashData(data);
        // ruleid: no-weak-hash
        using var sha1 = SHA1.Create();
        // ok: no-weak-hash
        var strong = HMACSHA256.HashData(key, data);
    }

    public void Randomness()
    {
        // ruleid: no-predictable-random
        var number = Random.Shared.Next();
        // ok: no-predictable-random
        var secret = RandomNumberGenerator.GetBytes(32);
    }
}

internal static partial class LogExamples
{
    // ruleid: no-client-text-in-logs
    [LoggerMessage(Level = LogLevel.Information, Message = "Dispute lodged: {Description}")]
    public static partial void LodgedWithText(ILogger logger, string description);

    // ruleid: no-client-text-in-logs
    [LoggerMessage(Level = LogLevel.Warning, Message = "Refund of {AmountMinor} for {Merchant} failed")]
    public static partial void RefundFailed(ILogger logger, long amountMinor, string merchant);

    // ok: no-client-text-in-logs
    [LoggerMessage(Level = LogLevel.Information, Message = "Dispute {Reference} lodged ({DisputeId})")]
    public static partial void Lodged(ILogger logger, string reference, Guid disputeId);

    // ok: no-client-text-in-logs
    public static string Shown(string merchant) => $"Payment to {merchant}";
}

