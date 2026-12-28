using WinControlBar.Hub.Core.Validation;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>
/// Effective v4 capability set after the compiled table and optional narrowing
/// catalog are applied. A null set means "all compiled capabilities".
/// </summary>
public sealed class CatalogCapabilities
{
    private CatalogCapabilities(IReadOnlySet<string>? templates, IReadOnlySet<string>? primitives)
    {
        Templates = templates;
        Primitives = primitives;
    }

    public IReadOnlySet<string>? Templates { get; }
    public IReadOnlySet<string>? Primitives { get; }

    public static CatalogCapabilities CompiledDefault { get; } =
        new(null, null);

    public static CatalogCapabilities FromCatalog(ControlCatalogV4 catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return new CatalogCapabilities(
            new HashSet<string>(catalog.Templates.Keys, StringComparer.Ordinal),
            new HashSet<string>(catalog.Primitives.Keys, StringComparer.Ordinal));
    }

    public bool AllowsTemplate(string template) => Templates is null || Templates.Contains(template);
    public bool AllowsPrimitive(string primitive) => Primitives is null || Primitives.Contains(primitive);
}
