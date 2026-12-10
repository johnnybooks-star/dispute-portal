using System.Text.Json;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DisputePortal.Disputes.Infrastructure.Persistence;

/// <summary>Stores a string dictionary (event data, audit data) in a jsonb column.</summary>
internal static class JsonDictionary
{
    public static readonly ValueConverter<IReadOnlyDictionary<string, string>, string> Converter = new(
        value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
        json => JsonSerializer.Deserialize<Dictionary<string, string>>(json, (JsonSerializerOptions?)null) ?? new Dictionary<string, string>());

    public static readonly ValueComparer<IReadOnlyDictionary<string, string>> Comparer = new(
        (left, right) => AreEqual(left, right),
        value => value.Aggregate(0, (hash, pair) => HashCode.Combine(hash, pair.Key, pair.Value)),
        value => new Dictionary<string, string>(value));

    private static bool AreEqual(IReadOnlyDictionary<string, string>? left, IReadOnlyDictionary<string, string>? right) =>
        ReferenceEquals(left, right) ||
        (left is not null && right is not null && left.Count == right.Count &&
         left.All(pair => right.TryGetValue(pair.Key, out var value) && value == pair.Value));
}
