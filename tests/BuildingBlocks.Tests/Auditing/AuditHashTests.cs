using System.Security.Cryptography;
using System.Text;
using DisputePortal.BuildingBlocks.Auditing;
using static DisputePortal.BuildingBlocks.Tests.Auditing.AuditChain;

namespace DisputePortal.BuildingBlocks.Tests.Auditing;

public sealed class AuditHashTests
{
    // The expected values below were produced independently (Python's hashlib over the same JSON text), so this test
    // also shows that an auditor can verify the chain with their own tools, without our code.
    private const string ExpectedCanonicalJson =
        """{"action":"DisputeSubmitted","actorId":"client-123","actorType":"Client","data":{"amount":"12550","reason":"NotRecognised"},"entityId":"0193b6a0-0000-7000-8000-000000000001","entityType":"Dispute","occurredAt":"2026-12-10T08:00:00.000000Z"}""";

    private const string ExpectedHash = "99de756eef3d87cb00318a7a8421218ad17010ea22ba56a520bf9f546cb0effe";

    [Fact]
    public void Canonical_format_and_hash_match_the_pinned_values()
    {
        // Data is added out of order on purpose: the canonical form sorts it.
        var record = Record(Start, data: new Dictionary<string, string> { ["reason"] = "NotRecognised", ["amount"] = "12550" });

        Encoding.UTF8.GetString(AuditHash.CanonicalJson(record)).ShouldBe(ExpectedCanonicalJson);
        Convert.ToHexStringLower(record.Hash).ShouldBe(ExpectedHash);
    }

    [Fact]
    public void Hash_covers_the_previous_hash_followed_by_the_content()
    {
        var first = Record(Start);
        var second = Record(Start.AddMinutes(1), "CaseClaimed", prevHash: first.Hash);

        var expected = SHA256.HashData([.. first.Hash, .. AuditHash.CanonicalJson(second)]);

        second.Hash.ShouldBe(expected);
        second.PrevHash.ShouldBe(first.Hash);
    }

    [Fact]
    public void The_order_data_was_added_in_does_not_change_the_hash()
    {
        var one = Record(Start, data: new Dictionary<string, string> { ["a"] = "1", ["b"] = "2", ["B"] = "3" });
        var other = Record(Start, data: new Dictionary<string, string> { ["B"] = "3", ["b"] = "2", ["a"] = "1" });

        one.Hash.ShouldBe(other.Hash);
    }

    [Fact]
    public void Time_is_stored_in_utc_and_truncated_to_the_microseconds_postgresql_keeps()
    {
        // 08:00 UTC expressed in South African time, plus 7 ticks (700 nanoseconds) that PostgreSQL would drop.
        var southAfrican = Start.AddTicks(7);
        var utc = Start.ToUniversalTime();

        var stored = Record(southAfrican);

        stored.OccurredAt.ShouldBe(utc);
        stored.OccurredAt.Offset.ShouldBe(TimeSpan.Zero);
        stored.Hash.ShouldBe(Record(utc).Hash);
    }

    [Theory]
    [InlineData(nameof(AuditRecord.Action), "DisputeUpheld")]
    [InlineData(nameof(AuditRecord.ActorId), "someone-else")]
    [InlineData(nameof(AuditRecord.ActorType), "Agent")]
    [InlineData(nameof(AuditRecord.EntityType), "Payment")]
    public void Every_text_field_is_covered_by_the_hash(string property, string newValue)
    {
        var chain = Build(1);

        Tamper(chain[0], property, newValue);

        AuditHash.Verify(chain).IsIntact.ShouldBeFalse();
    }

    [Fact]
    public void The_entity_time_and_data_are_covered_by_the_hash()
    {
        var entity = Build(1);
        Tamper(entity[0], nameof(AuditRecord.EntityId), Guid.NewGuid());

        var time = Build(1);
        Tamper(time[0], nameof(AuditRecord.OccurredAt), time[0].OccurredAt.AddSeconds(1));

        var data = Build(1);
        Tamper(data[0], nameof(AuditRecord.Data), new Dictionary<string, string> { ["step"] = "edited" });

        AuditHash.Verify(entity).IsIntact.ShouldBeFalse();
        AuditHash.Verify(time).IsIntact.ShouldBeFalse();
        AuditHash.Verify(data).IsIntact.ShouldBeFalse();
    }

    [Fact]
    public void An_untouched_chain_is_intact()
    {
        var result = AuditHash.Verify(Build(5));

        result.ShouldBe(AuditVerification.Intact);
        result.FirstBrokenSeq.ShouldBeNull();
    }

    [Fact]
    public void An_empty_chain_is_intact() =>
        AuditHash.Verify([]).IsIntact.ShouldBeTrue();

    [Fact]
    public void An_edited_record_is_reported_by_its_sequence_number()
    {
        var chain = Build(5);

        Tamper(chain[2], nameof(AuditRecord.Data), new Dictionary<string, string> { ["step"] = "edited" });

        var result = AuditHash.Verify(chain);
        result.IsIntact.ShouldBeFalse();
        result.FirstBrokenSeq.ShouldBe(3);
        result.Problem.ShouldBe("The record's content does not match its hash.");
    }

    [Fact]
    public void A_forged_record_with_a_recalculated_hash_breaks_the_link_to_the_next_record()
    {
        // A careful attacker recalculates the hash of the record they changed. The next record still holds the
        // original hash, so the chain breaks there instead.
        var chain = Build(5);
        var forged = Record(chain[2].OccurredAt, chain[2].Action, new Dictionary<string, string> { ["step"] = "forged" }, chain[1].Hash);
        Tamper(forged, nameof(AuditRecord.Seq), chain[2].Seq);
        chain[2] = forged;

        var result = AuditHash.Verify(chain);
        result.FirstBrokenSeq.ShouldBe(4);
        result.Problem.ShouldBe("The link to the previous record does not match.");
    }

    [Fact]
    public void A_deleted_record_breaks_the_link_of_the_one_after_it()
    {
        var chain = Build(5);

        chain.RemoveAt(1);

        AuditHash.Verify(chain).FirstBrokenSeq.ShouldBe(3);
    }

    [Fact]
    public void Deleting_the_first_record_is_detected()
    {
        var chain = Build(3);

        chain.RemoveAt(0);

        AuditHash.Verify(chain).FirstBrokenSeq.ShouldBe(2);
    }

    [Fact]
    public void Records_in_the_wrong_order_are_detected()
    {
        var chain = Build(4);

        (chain[1], chain[2]) = (chain[2], chain[1]);

        AuditHash.Verify(chain).IsIntact.ShouldBeFalse();
    }

    [Fact]
    public void Removing_the_newest_records_cannot_be_detected_by_the_chain_alone()
    {
        // A known limit of any hash chain: cutting off the end leaves a shorter chain that is still valid. Two other
        // controls cover it: the database rejects deletes on the audit table, and the nightly signed fingerprint of
        // each day's records shows how long every chain should be.
        var chain = Build(5);

        chain.RemoveRange(3, 2);

        AuditHash.Verify(chain).IsIntact.ShouldBeTrue();
    }

    [Fact]
    public void Arguments_are_required()
    {
        Should.Throw<ArgumentNullException>(() => AuditHash.Compute(null!));
        Should.Throw<ArgumentNullException>(() => AuditHash.CanonicalJson(null!));
        Should.Throw<ArgumentNullException>(() => AuditHash.Verify(null!));
    }
}
