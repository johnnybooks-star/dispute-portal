using DisputePortal.Disputes.Infrastructure.Persistence;

namespace DisputePortal.Disputes.Infrastructure.Tests;

/// <summary>
/// The audit trail keeps a keyed fingerprint of free text instead of the text. Without the key, a fingerprint cannot
/// be checked against a guess; with the key destroyed, it can never be linked to any text again.
/// </summary>
public sealed class AuditFingerprintTests
{
    private static readonly Guid EventId = Guid.Parse("0193f1a2-0000-7000-8000-00000000e001");

    [Fact]
    public void The_same_text_in_the_same_event_gives_the_same_fingerprint_so_it_can_be_verified() =>
        PostgresDatabase.Fingerprint.Of(EventId, "My number is 082 555 0100.")
            .ShouldBe(PostgresDatabase.Fingerprint.Of(EventId, "My number is 082 555 0100."));

    [Fact]
    public void Without_the_key_a_guess_cannot_be_checked()
    {
        // Someone who reads the audit table but holds a different key (or none) gets a different value for the same
        // guess, so they learn nothing from the fingerprint.
        var other = AuditFingerprint.FromHex(new string('a', 64));

        other.Of(EventId, "My number is 082 555 0100.")
            .ShouldNotBe(PostgresDatabase.Fingerprint.Of(EventId, "My number is 082 555 0100."));
    }

    [Fact]
    public void The_event_id_salts_the_fingerprint() =>
        PostgresDatabase.Fingerprint.Of(Guid.CreateVersion7(), "Same words.")
            .ShouldNotBe(PostgresDatabase.Fingerprint.Of(Guid.CreateVersion7(), "Same words."));

    [Theory]
    [InlineData("00112233")]
    [InlineData("not hex at all, not hex at all, not hex at all, not hex at all!!")]
    [InlineData("")]
    public void A_key_that_is_too_short_or_not_hex_is_refused(string hex) =>
        Should.Throw<ArgumentException>(() => AuditFingerprint.FromHex(hex));
}
