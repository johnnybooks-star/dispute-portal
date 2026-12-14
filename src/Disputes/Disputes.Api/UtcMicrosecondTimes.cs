using System.Text.Json;
using System.Text.Json.Serialization;

namespace DisputePortal.Disputes.Api;

/// <summary>
/// Writes every time in a response the same way: in UTC, to the microsecond PostgreSQL keeps. Without it, a dispute
/// just lodged (built in memory, at the offset it came with and to a tenth of a microsecond) and the same dispute read
/// back (from the database, in UTC, to the microsecond) describe the same instants in different text, so a retry of a
/// lodging would not return what the first attempt did. Clients show times in South African time whatever the offset.
/// </summary>
internal sealed class UtcMicrosecondTimes : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetDateTimeOffset();

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var utc = value.ToUniversalTime();
        writer.WriteStringValue(utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond)));
    }
}
