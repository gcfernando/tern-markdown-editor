using System.Text.RegularExpressions;
using Tern.App.Commands;
using Tern.App.Help;

namespace Tern.App.Tests;

/// <summary>QA-06: every route and shortcut a guide teaches must exist in the real command catalog.</summary>
public sealed partial class GuideCatalogIntegrityTests
{
    [GeneratedRegex(@"\b(?:File|Edit|Format|Navigate|View|Go|Help|Settings|Workspace|Library)\s→\s")]
    private static partial Regex MenuRoute();

    [GeneratedRegex(@"\b(?:Ctrl|Alt|Shift)(?:\+(?:Ctrl|Alt|Shift))*\+(?:Enter|Tab|Space|Escape|Esc|Delete|Backspace|Home|End|Up|Down|Left|Right|PageUp|PageDown|F\d{1,2}\b|[A-Z0-9]\b|[,.\-=\[\]/\\`;'])")]
    private static partial Regex ShortcutText();

    private static IEnumerable<(string Id, string Text)> AllGuideText(CommandRegistry registry)
    {
        foreach (var feature in FeatureCatalog.Search(registry, null))
        {
            yield return (feature.Id, string.Join("\n", new[] { feature.Name, feature.Description, feature.Prerequisite, feature.MenuPath, feature.ExpectedResult, feature.Troubleshooting }
                .Concat(feature.Steps).Where(text => !string.IsNullOrWhiteSpace(text))));
        }
        foreach (var lesson in BeginnerLessons.For(registry))
        {
            yield return ("lesson." + lesson.Id, string.Join("\n", new[] { lesson.Name, lesson.Why, lesson.Prerequisite, lesson.Result, lesson.Troubleshooting }
                .Concat(lesson.Steps.Select(step => step.Title + " " + step.Action + " " + step.Expected))));
        }
    }

    [Fact]
    public void Guide_and_lesson_ids_are_unique_and_lesson_fields_are_complete()
    {
        var registry = CommandRegistry.CreateDefault();
        var ids = FeatureCatalog.Search(registry, null).Select(feature => feature.Id).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        var lessons = BeginnerLessons.For(registry);
        Assert.Equal(lessons.Count, lessons.Select(lesson => lesson.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(lessons, lesson =>
        {
            Assert.False(string.IsNullOrWhiteSpace(lesson.Name), lesson.Id);
            Assert.NotEmpty(lesson.Steps);
            Assert.All(lesson.Steps, step => Assert.False(string.IsNullOrWhiteSpace(step.Action), lesson.Id));
        });
    }

    [Fact]
    public void Every_guide_menu_route_names_a_real_command_in_that_menu()
    {
        var registry = CommandRegistry.CreateDefault();
        var routes = RealMenuRoutes(registry);
        Assert.True(routes.Count > 100, "The real menu tree was not read.");
        var stale = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (id, text) in AllGuideText(registry))
        {
            foreach (Match start in MenuRoute().Matches(text))
            {
                var rest = text[start.Index..];
                if (!routes.Any(route => rest.StartsWith(route, StringComparison.Ordinal)
                    && (rest.Length == route.Length || !char.IsLetterOrDigit(rest[route.Length]))))
                    stale.Add($"{id}: {rest[..Math.Min(rest.Length, 60)].Split('\n')[0]}");
            }
        }
        Assert.True(stale.Count == 0, "Guides name routes that the real menu does not provide:\n" + string.Join("\n", stale));
    }

    /// <summary>Every menu path in MainWindow.axaml (submenus and commands), written as it appears in guides.</summary>
    private static List<string> RealMenuRoutes(CommandRegistry registry)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Tern.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var document = System.Xml.Linq.XDocument.Load(Path.Combine(directory.FullName, "src", "Tern.Desktop", "Views", "MainWindow.axaml"));
        var menu = document.Descendants().First(element => element.Name.LocalName == "Menu");
        var routes = new List<string>();
        void Walk(System.Xml.Linq.XElement parent, string prefix)
        {
            foreach (var item in parent.Elements().Where(element => element.Name.LocalName == "MenuItem"))
            {
                var tag = (string?)item.Attribute("Tag");
                var header = ((string?)item.Attribute("Header") ?? "").Replace("_", "", StringComparison.Ordinal);
                var title = tag is not null ? registry.Commands.FirstOrDefault(command => command.Id == tag)?.Title : header;
                if (string.IsNullOrWhiteSpace(title) || title.StartsWith('{')) continue;
                var route = prefix.Length == 0 ? title : prefix + " → " + title;
                routes.Add(route);
                if (route.EndsWith('…')) routes.Add(route[..^1]);
                Walk(item, route);
            }
        }
        Walk(menu, "");
        // Settings is a window, not a menu: its pages are the real categories. Fields below a page are not validated here.
        routes.AddRange(SettingsNavigation.Categories.Select(category => "Settings → " + category.Title));
        // Longest routes first so a command is not matched as its shorter submenu.
        return [.. routes.OrderByDescending(route => route.Length)];
    }

    [Fact]
    public void Every_shortcut_a_guide_shows_is_assigned_to_a_command_or_is_an_explicit_dialog_key()
    {
        var registry = CommandRegistry.CreateDefault();
        var assigned = registry.Commands.Select(command => Gesture.Describe(registry.GetGesture(command.Id))).Where(binding => !string.IsNullOrWhiteSpace(binding))
            .Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var invented = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (id, text) in AllGuideText(registry))
        {
            foreach (Match shortcut in ShortcutText().Matches(text))
            {
                var key = Normalize(shortcut.Value);
                // MainWindow.Commands handles both Find keys. RichTextBlock also accepts Shift+Enter on a link.
                var contextKey = (id, key) is ("controls.findkeys", "Ctrl+Alt+Enter" or "Shift+Enter")
                    or ("controls.readinglinks", "Shift+Enter");
                if (!assigned.Contains(key) && !DialogKeys.Contains(key) && !contextKey)
                    invented.Add($"{id}: {shortcut.Value}");
            }
        }
        Assert.True(invented.Count == 0, "Guides show shortcuts no command is assigned:\n" + string.Join("\n", invented));
    }

    // Keys handled by a control or the main window outside the command registry (MainWindow.Commands.cs handles F3 and F6).
    private static readonly HashSet<string> DialogKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Ctrl+Enter", "Ctrl+A", "Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+Z", "Ctrl+Y", "Shift+Tab", "Shift+F3", "Shift+F6"
    };

    private static string Plain(string value) => value.Trim().TrimEnd('…', '.', ' ');

    private static string Normalize(string shortcut) => string.Join("+", shortcut.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .OrderBy(part => part is "Ctrl" ? 0 : part is "Alt" ? 1 : part is "Shift" ? 2 : 3));
}
