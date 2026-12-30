using System.Text.Json;
using System.Text.Json.Serialization;

namespace PayProof.Api.Endpoints;

/// <summary>
/// Every time we store is UTC, but SQL Server's datetime2 does not remember that. Without the
/// "Z" at the end, a browser would read the value as local time and show it hours wrong.
/// </summary>
public sealed class UtcDateTimeConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetDateTime().ToUniversalTime();

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime());
}
