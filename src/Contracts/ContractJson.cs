using System.Text.Json;
using System.Text.Json.Serialization;

namespace DisputePortal.Contracts;

/// <summary>
/// How integration events are written and read as JSON. Every producer and consumer uses these options, so the bytes
/// on the wire are the same whoever writes them.
/// </summary>
public static class ContractJson
{
    /// <summary>camelCase property names, no indentation, and numbers only as JSON numbers.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
}
