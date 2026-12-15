using System.Text.Json;
using System.Text.Json.Nodes;
using DisputePortal.Contracts;
using DisputePortal.Contracts.Disputes;

namespace DisputePortal.Contracts.Tests;

/// <summary>
/// The dispute event on the wire is exactly the published example in docs/events. A property renamed, removed or
/// retyped fails here, which is the moment to decide whether it is a new version (ADR-0005).
/// </summary>
public sealed class DisputeEventV1Tests
{
    private static readonly DisputeEventV1 Example = new(
        EventId: Guid.Parse("0193f1a2-5a1e-7000-8000-0000000e0001"),
        EventType: "ResolutionDateChanged",
        DisputeId: Guid.Parse("0193f1a2-5a1e-7000-8000-00000000a001"),
        Reference: "DSP-2026-000123",
        CustomerId: Guid.Parse("0193f1a2-5a1e-7000-8000-00000000d001"),
        Sequence: 3,
        Status: "InReview",
        Outcome: null,
        ResolutionDueAt: new DateTimeOffset(2027, 1, 20, 22, 0, 0, TimeSpan.Zero),
        ClientTitle: "We need a little more time",
        Channel: "Workbench",
        OccurredAt: new DateTimeOffset(2026, 12, 11, 8, 30, 0, TimeSpan.Zero));

    [Fact]
    public void The_message_matches_the_published_example()
    {
        var written = JsonNode.Parse(JsonSerializer.Serialize(Example, ContractJson.Options));
        var published = JsonNode.Parse(File.ReadAllText(ExamplePath));

        JsonNode.DeepEquals(written, published).ShouldBeTrue(
            $"The contract no longer matches docs/events/dispute-event-v1.json.\nWritten:   {written}\nPublished: {published}");
    }

    [Fact]
    public void The_published_example_reads_back_as_the_same_event()
    {
        var read = JsonSerializer.Deserialize<DisputeEventV1>(File.ReadAllText(ExamplePath), ContractJson.Options);

        read.ShouldBe(Example);
    }

    [Fact]
    public void A_consumer_can_read_a_message_with_a_property_added_later()
    {
        // Adding an optional property is the one compatible change, so readers of v1 must tolerate it.
        var extended = JsonNode.Parse(File.ReadAllText(ExamplePath))!.AsObject();
        extended["addedInALaterRelease"] = "ignored";

        JsonSerializer.Deserialize<DisputeEventV1>(extended.ToJsonString(), ContractJson.Options).ShouldBe(Example);
    }

    [Fact]
    public void The_contract_has_no_property_that_could_hold_personal_details_or_money()
    {
        // The threat model allows a reference, never amounts, merchants, card digits or free text. A new property
        // with one of these names needs a deliberate decision, not a quiet addition.
        string[] forbidden = ["amount", "merchant", "card", "description", "text", "question", "answer", "name", "phone", "email"];

        // Decided on purpose: AnswerDueAt is the date an answer is due, never the answer itself, so a client can be
        // told by SMS when to reply. Any other name that matches still fails.
        string[] decided = ["answerdueat"];

        var names = typeof(DisputeEventV1).GetProperties().Select(p => p.Name.ToLowerInvariant()).ToList();

        names.ShouldNotBeEmpty();
        names.Where(name => forbidden.Any(name.Contains) && !decided.Contains(name)).ShouldBeEmpty();
        typeof(DisputeEventV1).GetProperty("AnswerDueAt")!.PropertyType.ShouldBe(typeof(DateTimeOffset?));
    }

    private static string ExamplePath => Path.Combine(AppContext.BaseDirectory, "Examples", "dispute-event-v1.json");
}
