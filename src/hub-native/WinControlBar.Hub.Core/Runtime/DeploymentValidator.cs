using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinControlBar.Hub.Core.Json;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Validation;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>
/// App management-plane body validator. Every deployment body is a closed
/// object; v4 groups are revalidated with the shared
/// <see cref="ControlV4Validator"/> and then checked against the effective
/// catalog capabilities. These methods do not perform CAS or persist state.
/// </summary>
public static class DeploymentValidator
{
    public const int MaxGroupsPerDeployment = ControlV4Validator.MaxGroupsPerProvider;
    public const int MaxApprovedByScalars = 128;
    public const string ApprovedAtFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    public const string ApprovedAtFractionalFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'";

    private static readonly Regex DeploymentIdRegex =
        new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);

    private static readonly Regex ProviderIdRegex =
        new(@"\A[a-z0-9][a-z0-9._-]{0,47}\z", RegexOptions.CultureInvariant);

    private static readonly Regex ApprovedAtRegex =
        new(@"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?Z\z", RegexOptions.CultureInvariant);

    private static readonly string[] PutRequired =
        { "deploymentId", "revision", "baseRevision", "approvedAt", "blueprint" };

    private static readonly string[] PutAllowed =
        { "deploymentId", "revision", "baseRevision", "approvedAt", "approvedBy", "blueprint" };

    private static readonly string[] ProviderRequired = { "id", "title", "order" };
    private static readonly string[] BlueprintRequired = { "provider", "groups" };
    private static readonly string[] RollbackRequired = { "baseRevision", "toRevision" };
    private static readonly string[] RetireRequired = { "baseRevision" };

    public static DeploymentPutRequest ValidatePut(
        string deploymentId,
        byte[] rawBody,
        CatalogCapabilities? catalog = null)
    {
        ValidateDeploymentId(deploymentId);
        using JsonDocument doc = StrictJson.Parse(rawBody);
        JsonElement root = ExpectObject(doc.RootElement, "$", PutRequired, PutAllowed);

        JsonElement idElement = root.GetProperty("deploymentId");
        string bodyDeploymentId = ExpectPlainText(idElement, "$.deploymentId", 64, allowEmpty: false);
        if (!string.Equals(bodyDeploymentId, deploymentId, StringComparison.Ordinal))
            throw HubApiException.Validation(
                "deployment_id_mismatch", "$.deploymentId",
                "body deploymentId must equal the path deploymentId");

        long revision = ExpectInteger(root.GetProperty("revision"), "$.revision", 1, long.MaxValue);
        long baseRevision = ExpectInteger(root.GetProperty("baseRevision"), "$.baseRevision", 0, long.MaxValue);
        if (baseRevision == long.MaxValue || revision != baseRevision + 1)
        {
            throw HubApiException.Validation(
                "invalid_revision", "$.revision",
                "revision must equal baseRevision + 1");
        }

        string approvedAt = ExpectApprovedAt(root.GetProperty("approvedAt"), "$.approvedAt");

        string? approvedBy = null;
        if (root.TryGetProperty("approvedBy", out JsonElement approvedByElement))
        {
            approvedBy = ExpectPlainText(
                approvedByElement, "$.approvedBy", MaxApprovedByScalars, allowEmpty: false);
        }

        DeploymentBlueprint blueprint = ValidateBlueprint(
            root.GetProperty("blueprint"), catalog ?? CatalogCapabilities.CompiledDefault);

        return new DeploymentPutRequest
        {
            DeploymentId = deploymentId,
            Revision = revision,
            BaseRevision = baseRevision,
            ApprovedAt = approvedAt,
            ApprovedBy = approvedBy,
            Blueprint = blueprint,
        };
    }

    public static RollbackRequest ValidateRollback(string deploymentId, byte[] rawBody)
    {
        ValidateDeploymentId(deploymentId);
        using JsonDocument doc = StrictJson.Parse(rawBody);
        JsonElement root = ExpectObject(doc.RootElement, "$", RollbackRequired, RollbackRequired);
        long baseRevision = ExpectInteger(root.GetProperty("baseRevision"), "$.baseRevision", 1, long.MaxValue);
        long toRevision = ExpectInteger(root.GetProperty("toRevision"), "$.toRevision", 1, long.MaxValue);
        if (toRevision == baseRevision)
        {
            throw HubApiException.Validation(
                "invalid_revision", "$.toRevision",
                "toRevision must differ from baseRevision");
        }
        return new RollbackRequest { BaseRevision = baseRevision, ToRevision = toRevision };
    }

    public static RetireRequest ValidateRetire(string deploymentId, byte[] rawBody)
    {
        ValidateDeploymentId(deploymentId);
        using JsonDocument doc = StrictJson.Parse(rawBody);
        JsonElement root = ExpectObject(doc.RootElement, "$", RetireRequired, RetireRequired);
        long baseRevision = ExpectInteger(root.GetProperty("baseRevision"), "$.baseRevision", 1, long.MaxValue);
        return new RetireRequest { BaseRevision = baseRevision };
    }

    public static void ValidateDeploymentId(string deploymentId)
    {
        if (string.IsNullOrEmpty(deploymentId) || !DeploymentIdRegex.IsMatch(deploymentId))
        {
            throw HubApiException.Validation(
                "invalid_id", "$.deploymentId",
                "deploymentId must match ^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$");
        }
    }

    private static DeploymentBlueprint ValidateBlueprint(JsonElement value, CatalogCapabilities catalog)
    {
        string path = "$.blueprint";
        JsonElement obj = ExpectObject(value, path, BlueprintRequired, BlueprintRequired);
        ProviderBinding provider = ValidateProvider(obj.GetProperty("provider"), path + ".provider");

        JsonElement groupsElement = obj.GetProperty("groups");
        if (groupsElement.ValueKind != JsonValueKind.Array)
            throw HubApiException.Validation("invalid_type", path + ".groups");
        int count = groupsElement.GetArrayLength();
        if (count < 1 || count > MaxGroupsPerDeployment)
        {
            throw HubApiException.Validation(
                "too_many_groups",
                path + ".groups",
                $"groups must contain 1..{MaxGroupsPerDeployment} entries");
        }

        var groups = new List<ControlGroupV4>(count);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (JsonElement groupElement in groupsElement.EnumerateArray())
        {
            string groupPath = path + ".groups[" + index.ToString(CultureInfo.InvariantCulture) + "]";
            ControlGroupV4 group;
            try
            {
                group = ControlV4Validator.ValidateGroup(groupElement);
            }
            catch (ControlV4Exception ex)
            {
                throw new HubApiException(422, ex.Code, ex.Detail.Length > 0 ? ex.Detail : ex.Code, MapPath(groupPath, ex.Path));
            }

            if (!seenIds.Add(group.Id))
                throw HubApiException.Validation("duplicate_id", groupPath + ".id", "duplicate group id");

            if (!catalog.AllowsTemplate(group.Template))
                throw HubApiException.Validation("unknown_template", groupPath + ".template", "template is not in the effective v4 catalog");

            for (int itemIndex = 0; itemIndex < group.Items.Count; itemIndex++)
            {
                if (!catalog.AllowsPrimitive(group.Items[itemIndex].Kind))
                {
                    throw HubApiException.Validation(
                        "unknown_primitive",
                        groupPath + ".items[" + itemIndex.ToString(CultureInfo.InvariantCulture) + "].kind",
                        "primitive is not in the effective v4 catalog");
                }
            }

            groups.Add(group);
            index++;
        }

        return new DeploymentBlueprint
        {
            Provider = provider,
            Groups = groups.AsReadOnly(),
        };
    }

    private static ProviderBinding ValidateProvider(JsonElement value, string path)
    {
        JsonElement obj = ExpectObject(value, path, ProviderRequired, ProviderRequired);

        JsonElement idElement = obj.GetProperty("id");
        if (idElement.ValueKind != JsonValueKind.String ||
            !ProviderIdRegex.IsMatch(idElement.GetString() ?? ""))
        {
            throw HubApiException.Validation(
                "invalid_provider_id", path + ".id",
                "provider id must match ^[a-z0-9][a-z0-9._-]{0,47}$");
        }
        string id = idElement.GetString()!;
        string title = ExpectPlainText(obj.GetProperty("title"), path + ".title", 64, allowEmpty: false);
        long order = ExpectInteger(obj.GetProperty("order"), path + ".order", -1000, 1000);
        return new ProviderBinding { Id = id, Title = title, Order = (int)order };
    }

    private static JsonElement ExpectObject(
        JsonElement value,
        string path,
        IReadOnlyList<string> required,
        IReadOnlyList<string> allowed)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw HubApiException.Validation("invalid_type", path);

        foreach (string key in required)
        {
            if (!value.TryGetProperty(key, out _))
                throw HubApiException.Validation("missing_field", path + "." + key);
        }
        foreach (JsonProperty property in value.EnumerateObject())
        {
            bool ok = false;
            foreach (string key in allowed)
            {
                if (string.Equals(key, property.Name, StringComparison.Ordinal))
                {
                    ok = true;
                    break;
                }
            }
            if (!ok)
                throw HubApiException.Validation("unknown_field", path + "." + property.Name);
        }
        return value;
    }

    private static long ExpectInteger(JsonElement value, string path, long min, long max)
    {
        if (value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt64(out long number) ||
            number < min || number > max)
        {
            throw HubApiException.Validation("invalid_number", path);
        }
        return number;
    }

    private static string ExpectApprovedAt(JsonElement value, string path)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw HubApiException.Validation("invalid_type", path);
        string text = value.GetString() ?? "";
        if (text.Length > 40 || !ApprovedAtRegex.IsMatch(text) ||
            !DateTimeOffset.TryParseExact(
                text,
                new[] { ApprovedAtFormat, ApprovedAtFractionalFormat },
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out _))
        {
            throw HubApiException.Validation(
                "invalid_timestamp", path,
                "approvedAt must be an RFC3339 UTC timestamp ending in Z");
        }
        return text;
    }

    private static string ExpectPlainText(JsonElement value, string path, int maxScalars, bool allowEmpty)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw HubApiException.Validation("invalid_type", path);
        string text = value.GetString() ?? "";
        if (!allowEmpty && text.Length == 0)
            throw HubApiException.Validation("invalid_text", path);

        int scalars = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
                scalars++;
                continue;
            }
            if (char.IsSurrogate(ch))
                throw HubApiException.Validation("invalid_text", path);

            int cp = ch;
            if (IsBidi(cp) || cp < 0x20 || (cp >= 0x7F && cp <= 0x9F) || cp == 0x2028 || cp == 0x2029)
                throw HubApiException.Validation("invalid_text", path);
            scalars++;
        }
        if (scalars > maxScalars)
            throw HubApiException.Validation("text_too_long", path);
        return text;
    }

    private static bool IsBidi(int cp) =>
        cp == 0x061C || cp == 0x200E || cp == 0x200F ||
        (cp >= 0x202A && cp <= 0x202E) ||
        (cp >= 0x2066 && cp <= 0x2069);

    private static string MapPath(string basePath, string validatorPath)
    {
        if (validatorPath.StartsWith("$", StringComparison.Ordinal))
            return basePath + validatorPath[1..];
        return basePath;
    }
}
