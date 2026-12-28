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
        string deploymentId = string.IsNullOrEmpty(input.DeploymentId) ? envelope.Id : input.DeploymentId;
        if (!IsValidDeploymentId(deploymentId))
            return Fail("invalid_deployment_id", "$.deploymentId");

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
                Groups = new[] { validated },
            },
        };
        return new DeploymentComposeResult { Ok = true, Request = request };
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
}
