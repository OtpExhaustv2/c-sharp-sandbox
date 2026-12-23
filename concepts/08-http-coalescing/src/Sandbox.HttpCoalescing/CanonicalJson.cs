using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;

namespace Sandbox.HttpCoalescing
{
    /// <summary>
    /// Rewrites a JSON document so that two spellings of the same data give the same text:
    /// no whitespace, properties sorted by name, strings escaped one way. Array order is kept
    /// because it can carry meaning, and numbers keep their spelling (1.0 is not merged with 1).
    /// </summary>
    internal static class CanonicalJson
    {
        public static bool TryCanonicalize(ReadOnlyMemory<byte> utf8Json, [NotNullWhen(true)] out string? canonical)
        {
            try
            {
                using var document = JsonDocument.Parse(utf8Json);
                using var buffer = new MemoryStream();
                using (var writer = new Utf8JsonWriter(buffer))
                    Write(document.RootElement, writer);

                canonical = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                return true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // Not JSON, or a string that is not valid Unicode: compare the raw bytes instead.
                canonical = null;
                return false;
            }
        }

        private static void Write(JsonElement element, Utf8JsonWriter writer)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    // OrderBy is stable, so duplicate names keep their order ("last one wins").
                    foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(property.Name);
                        Write(property.Value, writer);
                    }
                    writer.WriteEndObject();
                    break;

                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var item in element.EnumerateArray())
                        Write(item, writer);
                    writer.WriteEndArray();
                    break;

                case JsonValueKind.String:
                    writer.WriteStringValue(element.GetString());
                    break;

                default:
                    writer.WriteRawValue(element.GetRawText());
                    break;
            }
        }
    }
}
