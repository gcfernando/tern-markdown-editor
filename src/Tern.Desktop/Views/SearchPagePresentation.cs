using Tern.Search;

namespace Tern.Desktop.Views;

internal static class SearchPagePresentation
{
    internal static string Describe(SearchPage page)
    {
        if (page.Error is { } error) return "Search unavailable: " + error;
        var prefix = page.Restarted ? "Search content changed; returned to the first page. " : string.Empty;
        if (page.Hits.Count == 0) return prefix + "No matching documents.";
        if (page.Offset == 0)
            return prefix + (page.HasMore
                ? $"Showing first {page.Hits.Count}; more matches available."
                : $"Showing all {page.Hits.Count} match(es).");
        return prefix + $"Showing matches {(long)page.Offset + 1}-{(long)page.Offset + page.Hits.Count}; " +
            (page.HasMore ? "more matches available." : "no more matches.");
    }
}
