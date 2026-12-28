using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinControlBar.App.Services;
using WinControlBar.App.Validation;

namespace WinControlBar.App.Drafting;

/// <summary>Operator binding fields and approval metadata for one draft.</summary>
public sealed record DeploymentApprovalInput
{
    public string? DeploymentId { get; init; }
    public string ProviderId { get; init; } = "";
    public string ProviderTitle { get; init; } = "";
    public int ProviderOrder { get; init; } = ApprovedDeploymentComposer.DefaultProviderOrder;
    public long BaseRevision { get; init; }
    /// <summary>
    /// Active deployment this approval merges into (its groups become the
    /// base, with the draft group replacing or appending). Null means a first
    /// deployment of a new slot containing only the draft group.
    /// </summary>
    public HubDeploymentRecord? ExistingDeployment { get; init; }
    public DateTimeOffset? ApprovedAt { get; init; }
    public string? ApprovedBy { get; init; }
}

public sealed class DeploymentComposeError
{
    public string Code { get; init; } = "";
    public string? Path { get; init; }
    public string? ValidationCode { get; init; }
}

public sealed class DeploymentComposeResult
{
    public bool Ok { get; init; }
    public DeploymentPutRequest? Request { get; init; }
    public DeploymentComposeError? Error { get; init; }
}

public sealed class DeploymentRevisionPlan
{
    public long BaseRevision { get; init; }
    public long NextRevision { get; init; }
}

/// <summary>
/// Pure approval target for one draft, computed from the draft id, the
/// operator-selected Provider id and the current active deployments. The UI
/// and the composer share these rules so the displayed hint and the request
/// can never disagree about slot, base revision or group count.
/// </summary>
public sealed class DeploymentTarget
{
    public string DeploymentId { get; init; } = "";
    public long BaseRevision { get; init; }
    public long NextRevision { get; init; }
    public bool IsMerge { get; init; }
    public bool ReplacesGroup { get; init; }
    public int GroupCount { get; init; }
    public bool ExceedsGroupLimit { get; init; }
    public HubDeploymentRecord? Existing { get; init; }
}

/// <summary>
/// Pure App-side composer that turns one reviewed, validated draft plus the
/// operator's provider binding into a closed-set DeploymentPutRequest. It
/// never touches the draft store, network, UI or a device; the Hub remains
/// the final validator and CAS authority.
/// </summary>
public static class ApprovedDeploymentComposer
{
    public const string DefaultApprovedBy = "local-operator";
    public const int DefaultProviderOrder = 100;
    public const int MinProviderOrder = -1000;
    public const int MaxProviderOrder = 1000;

    private static readonly Regex DeploymentIdRegex =
        new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);
    private static readonly Regex ProviderIdRegex =
        new(@"\A[a-z0-9][a-z0-9._-]{0,47}\z", RegexOptions.CultureInvariant);

    public static bool IsValidDeploymentId(string? id) =>
        id != null && DeploymentIdRegex.IsMatch(id);

    public static bool IsValidProviderId(string? id) =>
        id != null && ProviderIdRegex.IsMatch(id);

    /// <summary>
    /// Computes base/next revision for a slot. <paramref name="currentActiveRevision"/>
    /// null means the slot is not active yet (first deployment: base 0, next 1).
    /// Returns null when the input is negative or the next revision would overflow.
    /// </summary>
    public static DeploymentRevisionPlan? ResolveRevision(long? currentActiveRevision)
    {
        if (currentActiveRevision is null)
            return new DeploymentRevisionPlan { BaseRevision = 0, NextRevision = 1 };
        long current = currentActiveRevision.Value;
        if (current < 0 || current >= long.MaxValue)
            return null;
        return new DeploymentRevisionPlan { BaseRevision = current, NextRevision = current + 1 };
    }

    /// <summary>
    /// First active deployment bound to <paramref name="providerId"/> in list
    /// order. Hub guarantees a provider is bound to at most one active
    /// deployment; simply taking the first keeps stale/duplicate lists
    /// deterministic.
    /// </summary>
    public static HubDeploymentRecord? FindActiveForProvider(
        IReadOnlyList<HubDeploymentRecord>? activeDeployments, string? providerId)
    {
        if (activeDeployments == null || string.IsNullOrEmpty(providerId)) return null;
        foreach (HubDeploymentRecord? record in activeDeployments)
        {
            if (record == null || !record.IsActive) continue;
            if (string.Equals(record.Blueprint?.Provider?.Id, providerId, StringComparison.Ordinal))
                return record;
        }
        return null;
    }

    /// <summary>
    /// Deterministic target selection:
    /// 1. an active deployment whose deploymentId equals the draft id wins
    ///    (same slot: update/rebind it and replace or append the draft group);
    /// 2. otherwise an active deployment already bound to the selected
    ///    Provider id is targeted (merge the draft group into that slot);
    /// 3. otherwise the draft creates a new slot (base 0, revision 1).
    /// Retired/inactive records are ignored because they are never returned by
    /// the active list; a draft id that happens to be a retired slot reaches
    /// the Hub as a new slot and fails there with deployment_retired.
    /// Returns null only when the draft id is not a valid deployment id or an
    /// existing slot's revision cannot advance.
    /// </summary>
    public static DeploymentTarget? ResolveTarget(
        ControlDraftRecord? draft,
        string? providerId,
        IReadOnlyList<HubDeploymentRecord>? activeDeployments)
    {
        if (draft?.Envelope == null) return null;
        string draftId = draft.Envelope.Id ?? "";
        if (!IsValidDeploymentId(draftId)) return null;

        HubDeploymentRecord? existing = null;
        if (activeDeployments != null)
        {
            foreach (HubDeploymentRecord? record in activeDeployments)
            {
                if (record == null || !record.IsActive) continue;
                if (string.Equals(record.DeploymentId, draftId, StringComparison.Ordinal))
                {
                    existing = record;
                    break;
                }
            }
            if (existing == null && !string.IsNullOrEmpty(providerId))
                existing = FindActiveForProvider(activeDeployments, providerId);
        }

        if (existing == null)
        {
            return new DeploymentTarget
            {
                DeploymentId = draftId,
                BaseRevision = 0,
                NextRevision = 1,
                IsMerge = false,
                ReplacesGroup = false,
                GroupCount = 1,
            };
        }

        if (existing.Revision < 1 || existing.Revision >= long.MaxValue) return null;
        IReadOnlyList<ControlGroupV4>? groups = existing.Blueprint?.Groups;
        int existingCount = groups?.Count ?? 0;
        bool replaces = false;
        if (groups != null)
        {
            foreach (ControlGroupV4? group in groups)
            {
                if (group != null && string.Equals(group.Id, draftId, StringComparison.Ordinal))
                {
                    replaces = true;
                    break;
                }
            }
        }
        int count = existingCount + (replaces ? 0 : 1);
        return new DeploymentTarget
        {
            DeploymentId = existing.DeploymentId,
            BaseRevision = existing.Revision,
            NextRevision = existing.Revision + 1,
            IsMerge = true,
            ReplacesGroup = replaces,
            GroupCount = count,
            ExceedsGroupLimit = count > ControlV4Validator.MaxGroupsPerProvider,
            Existing = existing,
        };
    }

    public static DeploymentComposeResult Compose(ControlDraftRecord? draft, DeploymentApprovalInput? input)
    {
        if (draft?.Envelope == null || input == null)
            return Fail("invalid_draft", "$");
        ControlDraftEnvelope envelope = draft.Envelope;
        if (draft.Status != ControlDraftStatus.ReadyForReview)
            return Fail("draft_not_ready", "$.state");
        if (draft.Validation == null)
            return Fail("draft_not_validated", "$.validation");
        if (!draft.Validation.Ok)
            return Fail("draft_validation_failed", "$.validation");
        if (envelope.DraftSchemaVersion != ControlGroupDraftStore.DraftSchemaVersion)
            return Fail("invalid_draft", "$.draftSchemaVersion");

        // A draft id that cannot be a deployment id is an explicit error; it is
        // never silently rewritten to a different id, which could hide or
        // overwrite another deployment.
        if (!IsValidDeploymentId(envelope.Id))
            return Fail("invalid_deployment_id", "$.deploymentId");
        HubDeploymentRecord? existingDeployment = input.ExistingDeployment;
        string deploymentId;
        if (existingDeployment != null)
        {
            if (!existingDeployment.IsActive)
                return Fail("deployment_retired", "$.existingDeployment.status");
            if (!IsValidDeploymentId(existingDeployment.DeploymentId))
                return Fail("invalid_deployment_id", "$.existingDeployment.deploymentId");
            if (!string.IsNullOrEmpty(input.DeploymentId) &&
                !string.Equals(input.DeploymentId, existingDeployment.DeploymentId, StringComparison.Ordinal))
            {
                return Fail("invalid_deployment_id", "$.deploymentId");
            }
            deploymentId = existingDeployment.DeploymentId;
        }
        else
        {
            deploymentId = string.IsNullOrEmpty(input.DeploymentId) ? envelope.Id : input.DeploymentId;
            if (!IsValidDeploymentId(deploymentId))
                return Fail("invalid_deployment_id", "$.deploymentId");
        }

        if (!IsValidProviderId(input.ProviderId))
            return Fail("invalid_provider_id", "$.blueprint.provider.id");
        if (string.IsNullOrWhiteSpace(input.ProviderTitle) ||
            !IsValidPlainText(input.ProviderTitle, 64))
        {
            return Fail("invalid_provider_title", "$.blueprint.provider.title");
        }
        if (input.ProviderOrder < MinProviderOrder || input.ProviderOrder > MaxProviderOrder)
            return Fail("invalid_order", "$.blueprint.provider.order");

        if (input.BaseRevision < 0 || input.BaseRevision >= long.MaxValue)
            return Fail("invalid_revision", "$.baseRevision");
        long revision = input.BaseRevision + 1;
        if (revision < 1)
            return Fail("invalid_revision", "$.revision");
        if (existingDeployment != null &&
            (existingDeployment.Revision < 1 || input.BaseRevision != existingDeployment.Revision))
        {
            return Fail("invalid_revision", "$.baseRevision");
        }

        string approvedBy = input.ApprovedBy ?? DefaultApprovedBy;
        if (string.IsNullOrWhiteSpace(approvedBy) || !IsValidPlainText(approvedBy, 128))
            return Fail("invalid_approved_by", "$.approvedBy");
        DateTimeOffset approvedAt = (input.ApprovedAt ?? DateTimeOffset.UtcNow).ToUniversalTime();
        string approvedAtText = approvedAt.ToString(
            "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        byte[] groupBytes;
        try
        {
            groupBytes = SerializeDraftGroup(envelope);
        }
        catch (Exception)
        {
            return Fail("validation_failed", "$");
        }
        if (groupBytes.Length > ControlV4Validator.MaxFrameBytes)
            return Fail("validation_failed", "$");

        ControlGroupV4 validated;
        try
        {
            validated = ControlV4Validator.ValidateGroup(groupBytes);
        }
        catch (ControlV4Exception ex)
        {
            return Fail("validation_failed", SafePath(ex.Path), ex.Code);
        }
        catch (Exception)
        {
            return Fail("validation_failed", "$");
        }
        if (validated == null ||
            !string.Equals(validated.Id, envelope.Id, StringComparison.Ordinal) ||
            !string.Equals(validated.Title, envelope.Title, StringComparison.Ordinal) ||
            !string.Equals(validated.Template, envelope.Template, StringComparison.Ordinal) ||
            validated.Items.Count != (envelope.Items?.Count ?? 0))
        {
            return Fail("validation_failed", "$");
        }
        foreach (ControlItemV4 item in validated.Items)
        {
            if (item.StateRev != 0)
                return Fail("validation_failed", "$.items");
        }

        IReadOnlyList<ControlGroupV4> groups;
        if (existingDeployment != null)
        {
            DeploymentComposeResult? mergeError = BuildMergedGroups(existingDeployment, validated, out groups);
            if (mergeError != null) return mergeError;
        }
        else
        {
            groups = new[] { validated };
        }

        var provider = new DeploymentProviderBinding
        {
            Id = input.ProviderId,
            Title = input.ProviderTitle,
            Order = input.ProviderOrder,
        };
        var request = new DeploymentPutRequest
        {
            DeploymentId = deploymentId,
            Revision = revision,
            BaseRevision = input.BaseRevision,
            ApprovedAt = approvedAtText,
            ApprovedBy = approvedBy,
            Blueprint = new DeploymentBlueprintPayload
            {
                Provider = provider,
                Groups = groups,
            },
        };
        try
        {
            if (DeploymentRequestJson.Serialize(request).Length > ControlV4Validator.MaxFrameBytes)
                return Fail("payload_too_large", "$");
        }
        catch (Exception)
        {
            return Fail("validation_failed", "$");
        }
        return new DeploymentComposeResult { Ok = true, Request = request };
    }

    /// <summary>
    /// Rebuilds the existing deployment's blueprint groups from the validated
    /// DTOs (preserving ids/titles/templates/items/stateRev/ackOpId/props) and
    /// substitutes the new draft group at the same position when the group id
    /// matches, otherwise appends it at the end. Existing groups are never
    /// dropped or reordered.
    /// </summary>
    private static DeploymentComposeResult? BuildMergedGroups(
        HubDeploymentRecord existing,
        ControlGroupV4 draftGroup,
        out IReadOnlyList<ControlGroupV4> groups)
    {
        groups = Array.Empty<ControlGroupV4>();
        DeploymentBlueprintPayload? blueprint = existing.Blueprint;
        if (blueprint == null)
            return Fail("invalid_existing_deployment", "$.existingDeployment.blueprint");
        IReadOnlyList<ControlGroupV4>? existingGroups = blueprint.Groups;
        if (existingGroups == null || existingGroups.Count < 1)
            return Fail("invalid_existing_deployment", "$.existingDeployment.blueprint.groups");
        if (existingGroups.Count > ControlV4Validator.MaxGroupsPerProvider)
            return Fail("too_many_groups", "$.blueprint.groups");

        bool replaces = false;
        foreach (ControlGroupV4? group in existingGroups)
        {
            if (group != null && string.Equals(group.Id, draftGroup.Id, StringComparison.Ordinal))
            {
                replaces = true;
                break;
            }
        }
        if (!replaces && existingGroups.Count >= ControlV4Validator.MaxGroupsPerProvider)
            return Fail("too_many_groups", "$.blueprint.groups");

        var merged = new List<ControlGroupV4>(existingGroups.Count + 1);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (ControlGroupV4? existingGroup in existingGroups)
        {
            string path = "$.existingDeployment.blueprint.groups[" +
                index.ToString(CultureInfo.InvariantCulture) + "]";
            if (existingGroup == null)
                return Fail("invalid_existing_deployment", path);
            ControlGroupV4 validated;
            try
            {
                byte[] bytes = SerializeExistingGroup(existingGroup);
                if (bytes.Length > ControlV4Validator.MaxFrameBytes)
                    return Fail("validation_failed", path, "frame_too_large");
                validated = ControlV4Validator.ValidateGroup(bytes);
            }
            catch (ControlV4Exception ex)
            {
                return Fail("validation_failed", SafePath(ex.Path), ex.Code);
            }
            catch (Exception)
            {
                return Fail("validation_failed", path);
            }
            if (validated == null ||
                !string.Equals(validated.Id, existingGroup.Id, StringComparison.Ordinal) ||
                !string.Equals(validated.Title, existingGroup.Title, StringComparison.Ordinal) ||
                !string.Equals(validated.Template, existingGroup.Template, StringComparison.Ordinal) ||
                validated.Items.Count != (existingGroup.Items?.Count ?? 0))
            {
                return Fail("invalid_existing_deployment", path);
            }
            for (int itemIndex = 0; itemIndex < validated.Items.Count; itemIndex++)
            {
                ControlItemV4? originalItem = existingGroup.Items?[itemIndex];
                if (originalItem == null || validated.Items[itemIndex].StateRev != originalItem.StateRev)
                    return Fail("invalid_existing_deployment", path);
            }
            if (!seen.Add(validated.Id))
                return Fail("duplicate_id", path + ".id");
            if (string.Equals(validated.Id, draftGroup.Id, StringComparison.Ordinal))
                merged.Add(draftGroup);
            else
                merged.Add(validated);
            index++;
        }
        if (!replaces) merged.Add(draftGroup);
        groups = merged.AsReadOnly();
        return null;
    }

    private static DeploymentComposeResult Fail(string code, string? path, string? validationCode = null) =>
        new()
        {
            Ok = false,
            Error = new DeploymentComposeError
            {
                Code = code,
                Path = path,
                ValidationCode = validationCode,
            },
        };

    private static string SafePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 256 || path[0] != '$') return "$";
        foreach (char ch in path)
        {
            bool safe = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') ||
                        (ch >= '0' && ch <= '9') || ch is '$' or '.' or '[' or ']' or '_';
            if (!safe) return "$";
        }
        return path;
    }

    private static bool IsValidPlainText(string? value, int maxScalars)
    {
        if (string.IsNullOrEmpty(value)) return false;
        int scalars = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            if (char.IsHighSurrogate(ch))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                    return false;
                i++;
                scalars++;
                if (scalars > maxScalars) return false;
                continue;
            }
            if (char.IsLowSurrogate(ch)) return false;
            int cp = ch;
            if (cp < 0x20) return false;
            if ((cp >= 0x7F && cp <= 0x9F) || cp == 0x2028 || cp == 0x2029) return false;
            if (IsBidi(cp)) return false;
            scalars++;
            if (scalars > maxScalars) return false;
        }
        return scalars > 0 && scalars <= maxScalars;
    }

    private static bool IsBidi(int cp) =>
        cp == 0x061C ||
        cp == 0x200E || cp == 0x200F ||
        (cp >= 0x202A && cp <= 0x202E) ||
        (cp >= 0x2066 && cp <= 0x2069);

    /// <summary>
    /// Rebuilds the closed v4 group document (without draftSchemaVersion) for
    /// the authoritative validator. Every item is written with stateRev 0.
    /// </summary>
    private static byte[] SerializeDraftGroup(ControlDraftEnvelope envelope)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("id", envelope.Id ?? "");
            writer.WriteString("title", envelope.Title ?? "");
            writer.WriteString("template", envelope.Template ?? "");
            writer.WriteStartArray("items");
            IReadOnlyList<ControlDraftItem>? items = envelope.Items;
            if (items == null)
            {
                writer.WriteNullValue();
            }
            else
            {
                foreach (ControlDraftItem? item in items)
                {
                    if (item == null)
                    {
                        writer.WriteNullValue();
                        continue;
                    }
                    writer.WriteStartObject();
                    writer.WriteString("id", item.Id ?? "");
                    writer.WriteString("slot", item.Slot ?? "");
                    writer.WriteString("kind", item.Kind ?? "");
                    writer.WriteNumber("stateRev", 0);
                    writer.WritePropertyName("props");
                    DeploymentRequestJson.WriteProps(writer, item.Props ?? new ControlPropsV4());
                    writer.WriteEndObject();
                }
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>
    /// Rebuilds one existing blueprint group as closed v4 JSON so it passes
    /// the authoritative validator again before being carried in a new
    /// deployment revision. Initial stateRev and optional ackOpId from the
    /// deployment record are preserved verbatim.
    /// </summary>
    private static byte[] SerializeExistingGroup(ControlGroupV4 group)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("id", group.Id ?? "");
            writer.WriteString("title", group.Title ?? "");
            writer.WriteString("template", group.Template ?? "");
            writer.WriteStartArray("items");
            IReadOnlyList<ControlItemV4>? items = group.Items;
            if (items == null)
            {
                writer.WriteNullValue();
            }
            else
            {
                foreach (ControlItemV4? item in items)
                {
                    if (item == null)
                    {
                        writer.WriteNullValue();
                        continue;
                    }
                    writer.WriteStartObject();
                    writer.WriteString("id", item.Id ?? "");
                    writer.WriteString("slot", item.Slot ?? "");
                    writer.WriteString("kind", item.Kind ?? "");
                    writer.WriteNumber("stateRev", item.StateRev);
                    if (item.AckOpId != null)
                        writer.WriteString("ackOpId", item.AckOpId);
                    writer.WritePropertyName("props");
                    DeploymentRequestJson.WriteProps(writer, item.Props ?? new ControlPropsV4());
                    writer.WriteEndObject();
                }
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }
}
