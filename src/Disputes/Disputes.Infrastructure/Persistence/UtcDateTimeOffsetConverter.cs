using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DisputePortal.Disputes.Infrastructure.Persistence;

/// <summary>
/// Converts every <see cref="DateTimeOffset"/> to UTC before it is written. PostgreSQL's <c>timestamptz</c> stores an
/// instant without its original offset, and Npgsql refuses non-UTC values rather than guess. The domain is free to work
/// in South African time where that reads naturally, such as deadlines; values read back are the same instant in UTC.
/// </summary>
internal sealed class UtcDateTimeOffsetConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(
    value => value.ToUniversalTime(),
    value => value);
