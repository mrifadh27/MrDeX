using MrDeX.Core.Companion;

namespace MrDeX.Core.Library;

/// <summary>Search, categories and sorting for the app library.</summary>
public static class AppCatalogFilter
{
    public const string AllCategories = "all";
    public const string OtherCategory = "other";

    private static readonly Dictionary<string, string> CategoryNames = new(StringComparer.Ordinal)
    {
        ["game"] = "Games",
        ["audio"] = "Music and audio",
        ["video"] = "Video",
        ["image"] = "Photos",
        ["social"] = "Social",
        ["news"] = "News",
        ["maps"] = "Maps and navigation",
        ["productivity"] = "Productivity",
        [OtherCategory] = "Other",
    };

    public static string Normalize(string? category)
    {
        var id = (category ?? "").Trim().ToLowerInvariant();
        return CategoryNames.ContainsKey(id) ? id : OtherCategory;
    }

    public static string CategoryName(string id) => id == AllCategories ? "All apps" : CategoryNames.GetValueOrDefault(Normalize(id), "Other");

    /// <summary>The categories that actually occur, by display name, with "Other" last.</summary>
    public static IReadOnlyList<string> CategoryIds(IEnumerable<AppEntry> apps) =>
    [
        .. apps.Select(a => Normalize(a.Category)).Distinct(StringComparer.Ordinal)
            .OrderBy(id => id == OtherCategory ? 1 : 0)
            .ThenBy(CategoryName, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>Every search word must occur in the name or the package name; results are sorted by name.</summary>
    public static IReadOnlyList<AppEntry> Apply(IEnumerable<AppEntry> apps, string? query, string? category, bool includeSystem)
    {
        var terms = (query ?? "").Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var wanted = string.IsNullOrWhiteSpace(category) || category == AllCategories ? null : Normalize(category);
        return
        [
            .. apps
                .Where(a => includeSystem || !a.SystemApp)
                .Where(a => wanted is null || Normalize(a.Category) == wanted)
                .Where(a => terms.All(t => a.Label.Contains(t, StringComparison.OrdinalIgnoreCase) || a.Package.Contains(t, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(a => a.Label, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Package, StringComparer.Ordinal),
        ];
    }
}
