using WinControlBar.Hub.Core.Validation;

namespace WinControlBar.Hub.Core.Models;

public enum DeploymentStatus
{
    Active,
    Retired,
}

public sealed class ProviderBinding
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public int Order { get; init; }
}

public sealed class DeploymentBlueprint
{
    public ProviderBinding Provider { get; init; } = new();
    public IReadOnlyList<ControlGroupV4> Groups { get; init; } = Array.Empty<ControlGroupV4>();
}

/// <summary>
/// Immutable approved deployment revision (the <c>status</c>/<c>rollbackOf</c>
/// fields are metadata added by the Hub when it becomes current).
/// </summary>
public sealed class DeploymentRecord
{
    public string DeploymentId { get; init; } = "";
    public long Revision { get; init; }
    public string ApprovedAt { get; init; } = "";
    public string? ApprovedBy { get; init; }
    public string Digest { get; init; } = "";
    public double ActivatedAt { get; init; }
    public DeploymentStatus Status { get; init; } = DeploymentStatus.Active;
    public long? RollbackOf { get; init; }
    public DeploymentBlueprint Blueprint { get; init; } = new();
}

public sealed class DeploymentPutRequest
{
    public string DeploymentId { get; init; } = "";
    public long Revision { get; init; }
    public long BaseRevision { get; init; }
    public string ApprovedAt { get; init; } = "";
    public string? ApprovedBy { get; init; }
    public DeploymentBlueprint Blueprint { get; init; } = new();
}

public sealed class RollbackRequest
{
    public long BaseRevision { get; init; }
    public long ToRevision { get; init; }
}

public sealed class RetireRequest
{
    public long BaseRevision { get; init; }
}

public sealed class DeploymentSlotState
{
    public string DeploymentId { get; init; } = "";
    public DeploymentStatus Status { get; init; }
    public long CurrentRevision { get; init; }
    public IReadOnlyList<DeploymentRecord> Revisions { get; init; } = Array.Empty<DeploymentRecord>();
}

/// <summary>Durable state owned by <c>IDeploymentStore</c>.</summary>
public sealed class DeploymentStoreState
{
    public IReadOnlyList<DeploymentSlotState> Slots { get; init; } = Array.Empty<DeploymentSlotState>();
}
