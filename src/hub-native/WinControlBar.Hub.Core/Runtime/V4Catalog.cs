using System.Buffers;
using System.Text.Json;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Validation;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>Shared mapping of runtime/validator/authority failures to HubApiException.</summary>
internal static class V4ErrorMapping
{
    private static readonly HashSet<string> ValidationCodes = new(StringComparer.Ordinal)
    {
        "invalid_number", "value_out_of_range", "not_quantized", "invalid_value",
    };

    public static HubApiException FromControl(ControlV4Exception ex) =>
        new(
            ex.Code == "frame_too_large" ? 413 : 422,
            ex.Code,
            ex.Detail.Length > 0 ? ex.Detail : ex.Code,
            string.IsNullOrEmpty(ex.Path) ? null : ex.Path);

    public static HubApiException FromAuthority(V4AuthorityException ex) =>
        new(ValidationCodes.Contains(ex.Code) ? 422 : 409, ex.Code, ex.Code);
}

/// <summary>
/// Effective v4 catalog: compiled default (<c>2026.12.27.1</c>, 8 primitives,
/// 5 templates, max 5 slots) or a validated narrowing catalog file. The hash is
/// the SHA-256 of the canonical compact JSON document (keys sorted ordinal).
/// </summary>
public sealed class V4Catalog
{
    public const int SchemaVersion = ControlV4Validator.SchemaVersion;
    public const string DefaultCatalogVersion = "2026.12.27.1";
    private const int MaxCatalogBytes = ControlV4Validator.MaxCatalogBytes;
    private const int MaxTemplateSlots = ControlV4Validator.MaxSlotsPerTemplate;

    private static readonly Lazy<V4Catalog> LazyDefault = new(BuildDefault, isThreadSafe: true);

    private V4Catalog(ControlCatalogV4 model, byte[] documentBytes, string hash)
    {
        Model = model;
        DocumentBytes = documentBytes;
        Hash = hash;
        Version = model.CatalogVersion;
        Capabilities = CatalogCapabilities.FromCatalog(model);
    }

    public static V4Catalog Default => LazyDefault.Value;

    public string Version { get; }
    public string Hash { get; }
    public ControlCatalogV4 Model { get; }
    public CatalogCapabilities Capabilities { get; }
    internal byte[] DocumentBytes { get; }

    /// <summary>Parses and validates a complete v4 catalog document (≤128 KiB).</summary>
    public static V4Catalog FromBytes(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ControlCatalogV4 model;
        try
        {
            model = ControlV4Validator.ParseCatalog(raw);
        }
        catch (ControlV4Exception ex)
        {
            throw V4ErrorMapping.FromControl(ex);
        }
        byte[] document = SerializeDocument(model);
        if (document.Length > MaxCatalogBytes)
        {
            throw new HubApiException(
                413, "frame_too_large", "v4 catalog document exceeds 128 KiB", "$.catalog");
        }
        return new V4Catalog(model, document, HashDocument(document));
    }

    public static V4Catalog FromFile(string path)
    {
        if (string.IsNullOrEmpty(path))
            throw new HubApiException(500, "catalog_unreadable", "v4 catalog path is empty");
        byte[] raw;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[8192];
            int total = 0;
            while (true)
            {
                int read = stream.Read(chunk, 0, chunk.Length);
                if (read == 0)
                    break;
                total += read;
                if (total > MaxCatalogBytes)
                    throw new HubApiException(
                        413, "frame_too_large", "v4 catalog file exceeds 128 KiB", "$.catalog");
                buffer.Write(chunk, 0, read);
            }
            raw = buffer.ToArray();
        }
        catch (HubApiException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                      or NotSupportedException or ArgumentException)
        {
            throw new HubApiException(500, "catalog_unreadable", "cannot read v4 catalog file");
        }
        return FromBytes(raw);
    }

    private static V4Catalog BuildDefault()
    {
        byte[] document = BuildDefaultDocumentBytes();
        ControlCatalogV4 model;
        try
        {
            model = ControlV4Validator.ParseCatalog(document);
        }
        catch (ControlV4Exception ex)
        {
            throw new InvalidOperationException("compiled v4 catalog is invalid: " + ex.Code, ex);
        }
        return new V4Catalog(model, document, HashDocument(document));
    }

    private static string HashDocument(byte[] documentBytes)
    {
        using JsonDocument parsed = JsonDocument.Parse(documentBytes);
        byte[] canonical = CanonicalJson.Write(CanonicalJson.ToTree(parsed.RootElement));
        return CanonicalJson.Sha256Hex(canonical);
    }

    private static byte[] SerializeDocument(ControlCatalogV4 model)
    {
        var buffer = new ArrayBufferWriter<byte>(2048);
        using (var writer = new Utf8JsonWriter(buffer, ModelJson.CompactOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteString("catalogVersion", model.CatalogVersion);
            writer.WriteStartObject("primitives");
            foreach (KeyValuePair<string, ControlPrimitiveV4> primitive in model.Primitives)
            {
                writer.WriteStartObject(primitive.Key);
                writer.WriteString("kernel", primitive.Value.Kernel);
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
            writer.WriteStartObject("templates");
            foreach (KeyValuePair<string, ControlTemplateV4> template in model.Templates)
            {
                writer.WriteStartObject(template.Key);
                writer.WriteStartArray("slots");
                foreach (ControlTemplateSlotV4 slot in template.Value.Slots)
                {
                    writer.WriteStartObject();
                    writer.WriteString("slot", slot.Slot);
                    writer.WriteStartArray("primitive");
                    foreach (string primitive in slot.Primitives)
                        writer.WriteStringValue(primitive);
                    writer.WriteEndArray();
                    writer.WriteBoolean("required", slot.Required);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] BuildDefaultDocumentBytes()
    {
        var buffer = new ArrayBufferWriter<byte>(2048);
        using (var writer = new Utf8JsonWriter(buffer, ModelJson.CompactOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteString("catalogVersion", DefaultCatalogVersion);

            writer.WriteStartObject("primitives");
            WritePrimitive(writer, "v4.button", "button");
            WritePrimitive(writer, "v4.state_button", "state_button");
            WritePrimitive(writer, "v4.split_state_button", "split_state_button");
            WritePrimitive(writer, "v4.icon", "icon");
            WritePrimitive(writer, "v4.text", "text");
            WritePrimitive(writer, "v4.slider", "slider");
            WritePrimitive(writer, "v4.slider_trailing_button", "slider_trailing_button");
            WritePrimitive(writer, "v4.spacer", "spacer");
            writer.WriteEndObject();

            writer.WriteStartObject("templates");
            WriteTemplate(writer, "v4.slider_row",
                Slot("main", true, "v4.slider"),
                Slot("lead", false, "v4.icon"),
                Slot("trail", false, "v4.slider_trailing_button"),
                Slot("value", false, "v4.text"),
                Slot("spacer", false, "v4.spacer"));
            WriteTemplate(writer, "v4.slider_with_state",
                Slot("main", true, "v4.slider"),
                Slot("state", true, "v4.state_button"),
                Slot("lead", false, "v4.icon"),
                Slot("value", false, "v4.text"),
                Slot("spacer", false, "v4.spacer"));
            WriteTemplate(writer, "v4.action_tile",
                Slot("action", true, "v4.button", "v4.state_button"),
                Slot("badge", false, "v4.icon"),
                Slot("label", false, "v4.text"),
                Slot("spacer", false, "v4.spacer"));
            WriteTemplate(writer, "v4.split_tile",
                Slot("action", true, "v4.split_state_button"),
                Slot("badge", false, "v4.icon"),
                Slot("label", false, "v4.text"),
                Slot("spacer", false, "v4.spacer"));
            WriteTemplate(writer, "v4.info_row",
                Slot("lead", true, "v4.icon"),
                Slot("text", true, "v4.text"),
                Slot("action", false, "v4.button"),
                Slot("spacer", false, "v4.spacer"));
            writer.WriteEndObject();

            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static void WritePrimitive(Utf8JsonWriter writer, string id, string kernel)
    {
        writer.WriteStartObject(id);
        writer.WriteString("kernel", kernel);
        writer.WriteEndObject();
    }

    private sealed record SlotDef(string Name, bool Required, string[] Primitives);

    private static SlotDef Slot(string name, bool required, params string[] primitives) =>
        new(name, required, primitives);

    private static void WriteTemplate(Utf8JsonWriter writer, string id, params SlotDef[] slots)
    {
        writer.WriteStartObject(id);
        writer.WriteStartArray("slots");
        foreach (SlotDef slot in slots)
        {
            writer.WriteStartObject();
            writer.WriteString("slot", slot.Name);
            writer.WriteStartArray("primitive");
            foreach (string primitive in slot.Primitives)
                writer.WriteStringValue(primitive);
            writer.WriteEndArray();
            writer.WriteBoolean("required", slot.Required);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
