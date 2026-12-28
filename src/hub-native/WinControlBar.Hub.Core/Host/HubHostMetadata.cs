using System.Text.Json;
using WinControlBar.Hub.Core.Contracts;

namespace WinControlBar.Hub.Core.Host;

/// <summary>Non-sensitive provider registry view used by the management status endpoint.</summary>
public sealed record HubProviderStatus(
    string Id,
    bool Online,
    bool Registered,
    long? LeaseEpoch,
    double? LeaseExpiresAt);

/// <summary>Legacy v2 catalog metadata used by discovery and status.</summary>
public sealed record LegacyCatalogInfo(
    bool Available,
    int? SchemaVersion,
    string? CatalogVersion,
    string? CatalogHash)
{
    public static LegacyCatalogInfo Unavailable { get; } = new(false, null, null, null);
}

public static class HubHostMetadata
{
    public static LegacyCatalogInfo ReadLegacyCatalog(ILegacyRuntime? legacy)
    {
        if (legacy is null) return LegacyCatalogInfo.Unavailable;
        try
        {
            HubHttpResponse health = legacy.GetHealth();
            if (health.StatusCode != 200 || health.Body is null || health.Body.Length == 0)
                return LegacyCatalogInfo.Unavailable;

            using JsonDocument doc = JsonDocument.Parse(health.Body, new JsonDocumentOptions
            {
                MaxDepth = 16,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
            });
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return LegacyCatalogInfo.Unavailable;

            bool available = root.TryGetProperty("catalogAvailable", out JsonElement availableEl) &&
                             availableEl.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                             availableEl.GetBoolean();
            int? schema = null;
            if (root.TryGetProperty("schemaVersion", out JsonElement schemaEl) &&
                schemaEl.ValueKind == JsonValueKind.Number && schemaEl.TryGetInt32(out int parsedSchema))
            {
                schema = parsedSchema;
            }
            string? version = ReadString(root, "catalogVersion");
            string? hash = ReadString(root, "catalogHash");
            return available
                ? new LegacyCatalogInfo(true, schema, version, hash)
                : new LegacyCatalogInfo(false, null, null, null);
        }
        catch
        {
            return LegacyCatalogInfo.Unavailable;
        }
    }

    private static string? ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
            return null;
        return element.GetString();
    }
}
