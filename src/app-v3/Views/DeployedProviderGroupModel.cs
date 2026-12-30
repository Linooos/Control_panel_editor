using WinControlBar.App.Services;
using WinControlBar.App.Validation;

namespace WinControlBar.App.Views;

/// <summary>
/// One provider bucket for the deployed section: every published group of the
/// provider, ordered as in the live provider view, plus the single matched
/// active deployment (if any) that owns the management actions.
/// </summary>
public sealed class DeployedProviderGroup
{
    public V4LiveProviderView Provider { get; init; } = new();
    public HubDeploymentRecord? Deployment { get; init; }
    public IReadOnlyList<ControlPreviewEntry> Entries { get; init; } = Array.Empty<ControlPreviewEntry>();
    public HubProviderRuntimeRecord? Runtime { get; init; }

    public string ProviderId => Provider.Id;
    public string ProviderTitle => Provider.Title;
    public bool ProviderOnline => Provider.Online;
    public int ProviderOrder => Provider.Order;
    public string DeploymentId => Deployment?.DeploymentId ?? "";
}

/// <summary>
/// Provider-ordered grouping of active deployment records. Each deployment can
/// carry several blueprint groups; their blueprint order is preserved while
/// deployments sharing one provider are collapsed into a single bucket.
/// </summary>
public sealed class DeployedProviderRecordGroup
{
    public string ProviderId { get; init; } = "";
    public string ProviderTitle { get; init; } = "";
    public int ProviderOrder { get; init; }
    public IReadOnlyList<HubDeploymentRecord> Deployments { get; init; } = Array.Empty<HubDeploymentRecord>();
    public IReadOnlyList<ControlGroupV4> Groups { get; init; } = Array.Empty<ControlGroupV4>();
}

/// <summary>
/// Pure provider grouping/order helpers for the deployed section. The visual
/// list is driven by the validated live provider views (so an old or
/// unmanageable Hub still renders live previews without actions); active
/// deployment records only supply the one management binding per provider.
/// </summary>
public static class DeployedProviderGrouping
{
    public static IReadOnlyList<DeployedProviderGroup> FromLive(
        V4LiveSnapshotView? live,
        IReadOnlyList<HubDeploymentRecord>? activeDeployments = null,
        IReadOnlyDictionary<string, HubProviderRuntimeRecord>? runtimeByProvider = null)
    {
        if (live == null || live.Providers.Count == 0)
            return Array.Empty<DeployedProviderGroup>();

        var result = new List<DeployedProviderGroup>(live.Providers.Count);
        foreach (V4LiveProviderView provider in live.Providers
                     .Where(p => p != null)
                     .OrderBy(p => p.Order)
                     .ThenBy(p => string.IsNullOrWhiteSpace(p.Title) ? "" : p.Title,
                         StringComparer.CurrentCultureIgnoreCase))
        {
            var entries = new List<ControlPreviewEntry>(provider.Groups.Count);
            var groupIds = new List<string>(provider.Groups.Count);
            foreach (V4LiveGroupView group in provider.Groups)
            {
                if (group == null) continue;
                groupIds.Add(group.Id);
                entries.Add(ControlPreviewBuilder.FromPublished(provider, group));
            }
            // A managed Provider hidden for failed/needs_approval still projects
            // an empty live group list; keep its active deployment binding so
            // the operator can see the runtime status and recovery actions.
            HubDeploymentRecord? deployment =
                DeploymentManagement.FindForProvider(activeDeployments, provider.Id, groupIds);
            if (deployment != null && !deployment.IsActive) deployment = null;
            HubProviderRuntimeRecord? runtime = null;
            if (runtimeByProvider != null && !string.IsNullOrEmpty(provider.Id))
                runtimeByProvider.TryGetValue(provider.Id, out runtime);
            result.Add(new DeployedProviderGroup
            {
                Provider = provider,
                Deployment = deployment,
                Entries = entries.AsReadOnly(),
                Runtime = runtime,
            });
        }
        return result.AsReadOnly();
    }

    public static IReadOnlyList<DeployedProviderRecordGroup> ActiveDeploymentsByProvider(
        IReadOnlyList<HubDeploymentRecord>? records)
    {
        if (records == null || records.Count == 0)
            return Array.Empty<DeployedProviderRecordGroup>();

        var buckets = new Dictionary<string, Bucket>(StringComparer.Ordinal);
        foreach (HubDeploymentRecord? record in records)
        {
            if (record == null || !record.IsActive) continue;
            DeploymentProviderBinding? provider = record.Blueprint?.Provider;
            if (provider == null) continue;
            string providerId = provider.Id ?? "";
            if (providerId.Length == 0) continue;
            if (!buckets.TryGetValue(providerId, out Bucket? bucket))
            {
                bucket = new Bucket(providerId, provider.Title ?? "", provider.Order);
                buckets[providerId] = bucket;
            }
            bucket.Deployments.Add(record);
            foreach (ControlGroupV4? group in record.Blueprint?.Groups ?? Array.Empty<ControlGroupV4>())
            {
                if (group != null) bucket.Groups.Add(group);
            }
        }

        var result = new List<DeployedProviderRecordGroup>(buckets.Count);
        foreach (Bucket bucket in buckets.Values
                     .OrderBy(b => b.ProviderOrder)
                     .ThenBy(b => string.IsNullOrWhiteSpace(b.ProviderTitle) ? "" : b.ProviderTitle,
                         StringComparer.CurrentCultureIgnoreCase))
        {
            result.Add(new DeployedProviderRecordGroup
            {
                ProviderId = bucket.ProviderId,
                ProviderTitle = bucket.ProviderTitle,
                ProviderOrder = bucket.ProviderOrder,
                Deployments = bucket.Deployments.AsReadOnly(),
                Groups = bucket.Groups.AsReadOnly(),
            });
        }
        return result.AsReadOnly();
    }

    private sealed class Bucket
    {
        public Bucket(string providerId, string providerTitle, int providerOrder)
        {
            ProviderId = providerId;
            ProviderTitle = providerTitle;
            ProviderOrder = providerOrder;
        }

        public string ProviderId { get; }
        public string ProviderTitle { get; }
        public int ProviderOrder { get; }
        public List<HubDeploymentRecord> Deployments { get; } = new();
        public List<ControlGroupV4> Groups { get; } = new();
    }
}
