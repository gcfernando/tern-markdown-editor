using Tern.App.Commands;
using Tern.App.Help;

namespace Tern.App.Palette;

public sealed record PaletteEntry(string CommandId, string Title, string Category, string Shortcut);

/// <summary>Ranks command titles, categories, aliases and relevant help matches for the palette.</summary>
public static class CommandPaletteModel
{
    private static readonly Dictionary<string, string[]> Aliases = new Dictionary<string, string[]>
    {
        [CommandIds.Heading1] = ["make a title", "add a title", "big heading"],
        [CommandIds.InsertImage] = ["add a picture", "insert photo", "add image"],
        [CommandIds.InsertLink] = ["add a link", "link a page", "add website"],
        [CommandIds.ExportAs] = ["make pdf", "create pdf", "save as pdf"],
        [CommandIds.SaveAs] = ["save a copy"],
        [CommandIds.ZoomIn] = ["make text bigger", "increase text size"],
        [CommandIds.ZoomOut] = ["make text smaller"],
        [CommandIds.Settings] = ["check spelling", "spell check", "dark mode", "light mode"],
        [CommandIds.GitDiff] = ["previous versions", "git history"],
        [CommandIds.ChangeEncoding] = ["change language encoding"],
        [CommandIds.Find] = ["find word", "search text"],
        [CommandIds.Replace] = ["replace word"],
        [CommandIds.AskAI] = ["ask ai"],
        [CommandIds.InsertTable] = ["make a table", "add columns"],
        [CommandIds.ToggleTask] = ["make a checklist", "add a todo", "checkbox"],
        [CommandIds.ToggleTaskAtCaret] = ["tick task", "complete task", "mark done"],
        [CommandIds.InsertCodeBlock] = ["add code", "code example"],
    };
    public static IReadOnlyList<PaletteEntry> Filter(CommandRegistry registry, string? query)
    {
        var words = (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var ranked = new List<(int Rank, PaletteEntry Entry)>();
        var helpWords = GuideQuery.Words(query);
        var correctedWords = helpWords.Select(GuideQuery.CorrectHelpTerm).Distinct(StringComparer.Ordinal).ToArray();
        var features = FeatureCatalog.Search(registry, query);
        bool MatchesPaletteDetails(FeatureHelp feature, IReadOnlyList<string> terms)
        {
            // Command steps mention incidental actions that should not become palette aliases.
            var taskDetails = registry.TryGet(feature.Id, out _) ? "" : string.Join(' ', feature.TutorialSteps ?? []);
            var content = $"{feature.Name} {feature.Category} {feature.Description} {feature.AdvancedDetails} {taskDetails}";
            return GuideQuery.Matches(content, terms);
        }
        var matchingFeatures = features.Where(feature => MatchesPaletteDetails(feature, helpWords)).ToArray();
        if (matchingFeatures.Length == 0 && !helpWords.SequenceEqual(correctedWords, StringComparer.Ordinal))
            matchingFeatures = features.Where(feature => MatchesPaletteDetails(feature, correctedWords)).ToArray();
        var helpMatches = matchingFeatures.Select(f => f.LaunchCommandId ?? f.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var command in registry.Commands)
        {
            var rank = Rank(command, words);
            if (rank < 0 && Aliases.TryGetValue(command.Id, out var aliases)
                && aliases.Any(alias => words.All(word => alias.Contains(word, StringComparison.OrdinalIgnoreCase)))) rank = 2;
            if (rank < 0)
            {
                if (!helpMatches.Contains(command.Id)) continue;
                rank = 10;
            }

            var gesture = registry.GetGesture(command.Id);
            ranked.Add((rank, new PaletteEntry(command.Id, command.Title, command.Category, gesture is null ? string.Empty : Gesture.Describe(gesture))));
        }

        return [.. ranked.OrderBy(r => r.Rank).ThenBy(r => r.Entry.Category, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Entry.Title, StringComparer.OrdinalIgnoreCase).Select(r => r.Entry)];
    }

    private static int Rank(CommandDefinition command, string[] words)
    {
        if (words.Length == 0)
        {
            return 1;
        }

        var rank = 0;
        foreach (var word in words)
        {
            if (command.Title.StartsWith(word, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (command.Title.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                rank++;
            }
            else if (command.Category.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                rank += 2;
            }
            else
            {
                return -1;
            }
        }

        return rank;
    }
}
