using System.Net;
using System.Text.RegularExpressions;

namespace Tern.Desktop.Services;

internal static partial class PublicModelGuide
{
    [GeneratedRegex(@"<span\b[^>]*\bdata-catalogue-label(?:\s*=\s*""[^""]*"")?[^>]*>([^<>]*)</span>", RegexOptions.NonBacktracking | RegexOptions.IgnoreCase)]
    private static partial Regex Labels();

    [GeneratedRegex(@"<span\b[^>]*>\s*([^<>]+?)\s*</span>", RegexOptions.NonBacktracking | RegexOptions.IgnoreCase)]
    private static partial Regex Values();

    public static AIConnectionCheck Apply(AIConnectionCheck catalog, string html)
    {
        var labels = Labels().Matches(html);
        var available = catalog.Models.ToHashSet(StringComparer.Ordinal);
        var choices = catalog.ReasoningChoices.ToDictionary(StringComparer.Ordinal);
        var fast = catalog.RecommendedFastModel;
        var smart = catalog.RecommendedSmartModel;
        for (var index = 1; index + 2 < labels.Count; index++)
        {
            if (Label(index) != "Model ID" || Label(index + 1) != "Reasoning") continue;
            var ids = Between(index);
            var id = ids.Length == 1 ? ids[0] : null;
            if (id is null || !available.Contains(id) || catalog.TextGeneration.GetValueOrDefault(id) == false) continue;
            var role = Label(index - 1);
            if (role.Contains("flagship", StringComparison.OrdinalIgnoreCase)) smart ??= id;
            if (role.Contains("most efficient", StringComparison.OrdinalIgnoreCase)) fast ??= id;
            if (catalog.ModelsWithCapabilityMetadata.Contains(id) || choices.GetValueOrDefault(id)?.Count > 0) continue;
            var levels = Between(index + 1);
            if (levels.Length > 0 && levels.All(level => level.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
                choices[id] = levels;
        }
        return catalog with { ReasoningChoices = choices, RecommendedFastModel = fast, RecommendedSmartModel = smart };

        string Label(int index) => WebUtility.HtmlDecode(labels[index].Groups[1].Value).Trim();
        string[] Between(int index)
        {
            var start = labels[index].Index + labels[index].Length;
            return Values().Matches(html[start..labels[index + 1].Index]).Select(match =>
                WebUtility.HtmlDecode(match.Groups[1].Value).Trim()).Where(value => value.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        }
    }
}
