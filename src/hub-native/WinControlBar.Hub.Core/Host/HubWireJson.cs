using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using WinControlBar.Hub.Core.Models;

namespace WinControlBar.Hub.Core.Host;

internal static class HubWireJson
{
    public static readonly UTF8Encoding Utf8NoBom = new(false);
    public static readonly JsonWriterOptions Compact = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static byte[] Build(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, Compact))
        {
            write(writer);
        }
        return buffer.WrittenSpan.ToArray();
    }

    public static byte[] ErrorBytes(
        int status,
        string code,
        string message,
        string? path,
        IReadOnlyDictionary<string, object?>? extra,
        out Dictionary<string, string> headers)
    {
        var outHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        byte[] body = Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteStartObject("error");
            writer.WriteString("code", code);
            writer.WriteString("message", string.IsNullOrEmpty(message) ? code : message);
            if (!string.IsNullOrEmpty(path)) writer.WriteString("path", path);
            if (extra is not null)
            {
                foreach (KeyValuePair<string, object?> pair in extra)
                {
                    if (string.Equals(pair.Key, "allow", StringComparison.Ordinal))
                    {
                        if (pair.Value is not null) outHeaders["Allow"] = Convert.ToString(pair.Value, CultureInfo.InvariantCulture) ?? "";
                        continue;
                    }
                    if (string.Equals(pair.Key, "retry_after", StringComparison.Ordinal))
                    {
                        outHeaders["Retry-After"] = "1";
                    }
                    writer.WritePropertyName(pair.Key);
                    WriteLooseValue(writer, pair.Value);
                }
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        });
        headers = outHeaders;
        return body;
    }

    public static byte[] ErrorBytes(HubApiException exception, out Dictionary<string, string> headers) =>
        ErrorBytes(exception.Status, exception.Code, exception.Message, exception.Path, exception.Extra, out headers);

    public static void WriteLooseValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                return;
            case string s:
                writer.WriteStringValue(s);
                return;
            case bool b:
                writer.WriteBooleanValue(b);
                return;
            case int i:
                writer.WriteNumberValue(i);
                return;
            case long l:
                writer.WriteNumberValue(l);
                return;
            case short sh:
                writer.WriteNumberValue(sh);
                return;
            case byte by:
                writer.WriteNumberValue(by);
                return;
            case double d when double.IsFinite(d):
                writer.WriteNumberValue(d);
                return;
            case float f when float.IsFinite(f):
                writer.WriteNumberValue(f);
                return;
            case decimal m:
                writer.WriteNumberValue(m);
                return;
            case JsonElement el:
                el.WriteTo(writer);
                return;
            case IReadOnlyDictionary<string, object?> dict:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, object?> pair in dict)
                {
                    writer.WritePropertyName(pair.Key);
                    WriteLooseValue(writer, pair.Value);
                }
                writer.WriteEndObject();
                return;
            case IDictionary<string, object?> dict:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, object?> pair in dict)
                {
                    writer.WritePropertyName(pair.Key);
                    WriteLooseValue(writer, pair.Value);
                }
                writer.WriteEndObject();
                return;
            case System.Collections.IEnumerable sequence when value is not string:
                writer.WriteStartArray();
                foreach (object? item in sequence) WriteLooseValue(writer, item);
                writer.WriteEndArray();
                return;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
                return;
        }
    }

    public static string CanonicalSha256(byte[] rawJson)
    {
        using JsonDocument doc = JsonDocument.Parse(rawJson, new JsonDocumentOptions
        {
            MaxDepth = 32,
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
        });
        byte[] canonical = Build(writer => WriteCanonical(writer, doc.RootElement));
        return Convert.ToHexString(SHA256.HashData(canonical)).ToLowerInvariant();
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                writer.WriteStartObject();
                foreach (JsonProperty property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }
                writer.WriteEndObject();
                return;
            }
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in element.EnumerateArray()) WriteCanonical(writer, item);
                writer.WriteEndArray();
                return;
            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString() ?? "");
                return;
            case JsonValueKind.Number:
                if (element.TryGetInt64(out long integer))
                    writer.WriteNumberValue(integer);
                else
                    writer.WriteNumberValue(element.GetDouble());
                return;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                return;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                return;
            default:
                writer.WriteNullValue();
                return;
        }
    }
}
