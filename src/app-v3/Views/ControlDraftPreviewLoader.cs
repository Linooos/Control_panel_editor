using System.Globalization;
using WinControlBar.App.Drafting;
using WinControlBar.App.Validation;

namespace WinControlBar.App.Views;

/// <summary>Immutable, read-only view data for one stored v4 draft.</summary>
internal sealed class ControlDraftPreviewItem
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Template { get; init; } = "";
    public string Status { get; init; } = "";
    public bool? ValidationOk { get; init; }
    public IReadOnlyList<ControlDraftItem> Items { get; init; } = Array.Empty<ControlDraftItem>();
}

internal enum ControlDraftLoadState
{
    Loading,
    Empty,
    Loaded,
    Error
}

/// <summary>Read-only visual classification for a stored draft item.</summary>
internal enum ControlDraftPreviewKind
{
    Unsupported,
    Slider,
    Icon,
    Text,
    Button,
    StateButton,
    SplitButton,
    TrailingButton,
    Spacer
}

internal sealed class ControlDraftPreviewNode
{
    public ControlDraftPreviewKind Kind { get; init; }
    public ControlPropsV4 Props { get; init; } = new();
    public bool Visible { get; init; }
    public double SpacerWidth { get; init; }
    public bool SpacerGrow { get; init; }
    public bool IsSpacer => Kind == ControlDraftPreviewKind.Spacer;
}

/// <summary>
/// Maps a validated draft item to its static preview shape. v4.spacer is a
/// blank layout node (fixed width or grow), never an "unsupported" placeholder,
/// and carries no text of its own.
/// </summary>
internal static class ControlDraftPreviewModel
{
    public static ControlDraftPreviewNode Describe(ControlDraftItem item)
    {
        ControlPropsV4 props = item.Props ?? new ControlPropsV4();
        ControlDraftPreviewKind kind = item.Kind switch
        {
            "v4.slider" => ControlDraftPreviewKind.Slider,
            "v4.icon" => ControlDraftPreviewKind.Icon,
            "v4.text" => ControlDraftPreviewKind.Text,
            "v4.button" => ControlDraftPreviewKind.Button,
            "v4.state_button" => ControlDraftPreviewKind.StateButton,
            "v4.split_state_button" => ControlDraftPreviewKind.SplitButton,
            "v4.slider_trailing_button" => ControlDraftPreviewKind.TrailingButton,
            "v4.spacer" => ControlDraftPreviewKind.Spacer,
            _ => ControlDraftPreviewKind.Unsupported
        };
        if (kind == ControlDraftPreviewKind.Spacer)
        {
            double width = props.Width is double raw && double.IsFinite(raw)
                ? Math.Clamp(raw, 0, 480)
                : 0;
            return new ControlDraftPreviewNode
            {
                Kind = kind,
                Props = props,
                Visible = props.EffectiveVisible,
                SpacerWidth = width,
                SpacerGrow = props.EffectiveGrow
            };
        }
        return new ControlDraftPreviewNode
        {
            Kind = kind,
            Props = props,
            Visible = props.EffectiveVisible
        };
    }
}

internal sealed class ControlDraftLoadResult
{
    public ControlDraftLoadState State { get; init; }
    public bool Changed { get; init; } = true;
    public string? Signature { get; init; }
    public IReadOnlyList<ControlDraftPreviewItem> Drafts { get; init; } = Array.Empty<ControlDraftPreviewItem>();
}

/// <summary>
/// Read-only loader for the control-group page's review-draft area. It only
/// reads the default v4 draft store when the store already exists, never
/// creates the root, never executes a draft, never touches the network or a
/// device, and maps every failure to one generic state with no path or token.
/// </summary>
internal static class ControlDraftPreviewLoader
{
    private const string DraftsDirectoryName = "drafts";

    public static ControlDraftLoadResult Load(string? previousSignature = null, string? rootOverride = null)
    {
        try
        {
            string root = rootOverride ?? ControlGroupDraftStore.DefaultRoot;
            if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("draft root");
            string draftsDir = Path.Combine(root, DraftsDirectoryName);
            // The store constructor creates its layout. Do not even construct
            // it unless the draft root and drafts folder already exist.
            if (!ExistingDirectory(root) || !ExistingDirectory(draftsDir))
            {
                return new ControlDraftLoadResult
                {
                    State = ControlDraftLoadState.Empty,
                    Changed = previousSignature != "",
                    Signature = ""
                };
            }
            string signature = ComputeSignature(draftsDir);
            if (previousSignature != null && string.Equals(previousSignature, signature, StringComparison.Ordinal))
            {
                return new ControlDraftLoadResult
                {
                    State = ControlDraftLoadState.Loaded,
                    Changed = false,
                    Signature = signature
                };
            }
            var store = new ControlGroupDraftStore(root);
            IReadOnlyList<ControlDraftRecord> records = store.ListDrafts();
            var drafts = new List<ControlDraftPreviewItem>(records.Count);
            foreach (ControlDraftRecord listed in records)
            {
                // Re-read through the public store API so the card shows the
                // committed envelope that passed the store's v4 validation.
                ControlDraftRecord record = store.ReadDraft(listed.Envelope.Id);
                ControlDraftEnvelope envelope = record.Envelope;
                drafts.Add(new ControlDraftPreviewItem
                {
                    Id = envelope.Id,
                    Title = envelope.Title,
                    Template = envelope.Template,
                    Status = record.Status,
                    ValidationOk = record.Validation is null ? null : record.Validation.Ok,
                    Items = envelope.Items
                });
            }
            return new ControlDraftLoadResult
            {
                State = drafts.Count == 0 ? ControlDraftLoadState.Empty : ControlDraftLoadState.Loaded,
                Changed = true,
                Signature = signature,
                Drafts = drafts
            };
        }
        catch
        {
            // Never surface exception messages, file paths, draft contents or
            // tokens to the UI. The caller shows one localized generic message.
            return new ControlDraftLoadResult
            {
                State = ControlDraftLoadState.Error,
                Changed = true,
                Signature = null
            };
        }
    }

    /// <summary>
    /// Distinguishes "not there" from "cannot inspect". Directory.Exists
    /// swallows UnauthorizedAccessException and would misreport a denied
    /// draft folder as an empty one; let permission/IO failures reach the
    /// generic fail-closed error path instead.
    /// </summary>
    private static bool ExistingDirectory(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.Directory) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static string ComputeSignature(string draftsDir)
    {
        var parts = new List<string>();
        foreach (string dir in Directory.GetDirectories(draftsDir))
        {
            string name = Path.GetFileName(dir);
            parts.Add(name + "|" + Stamp(Path.Combine(dir, "envelope.json")) + "|" + Stamp(Path.Combine(dir, "meta.json")));
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Join(";", parts);
    }

    private static string Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return "missing";
            return info.Length.ToString(CultureInfo.InvariantCulture) + ":" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }
        catch { return "unreadable"; }
    }
}
