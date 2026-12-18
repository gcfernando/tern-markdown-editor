using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Avalonia.Controls.Primitives;
using Tern.App.Palette;
using Tern.Desktop.Views;
using Tern.App.Settings;
using Tern.App.Help;

namespace Tern.Desktop.Tests;

public sealed class MenuGroupingTests
{
    [AvaloniaFact]
    public void Menu_actions_have_individual_vector_icons_and_keep_their_labels()
    {
        using var f = new DesktopFixture();
        var icons = new HashSet<PathIcon>();
        foreach (var root in f.Window.ApplicationMenu.Items.OfType<MenuItem>())
            Check(root);
        Check(f.Window.Editor.ContextMenu!);
        Check(f.Window.TabStrip.ContextMenu!);
        Assert.NotEmpty(icons);

        void Check(ItemsControl parent)
        {
            foreach (var item in parent.Items.OfType<MenuItem>())
            {
                Assert.False(string.IsNullOrWhiteSpace(item.Header?.ToString()));
                var icon = Assert.IsType<PathIcon>(item.Icon);
                Assert.True(icons.Add(icon));
                Assert.True(icon.Data is { Bounds.Width: > 0, Bounds.Height: > 0 }, item.Header?.ToString());
                Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(icon));
                Check(item);
            }
        }
    }

    [AvaloniaFact]
    public void Sibling_menu_mnemonics_are_unique_and_survive_shortcut_changes()
    {
        using var f = new DesktopFixture();
        Check(f.Window.ApplicationMenu);
        Assert.True(f.Shell.Registry.SetBinding(CommandIds.Replace, "Ctrl+Alt+F12").Succeeded);
        f.Window.ApplySettings();
        Check(f.Window.ApplicationMenu);
        var edit = Root(f, "Edit");
        Assert.Contains("_R", Command(edit, CommandIds.Redo).Header!.ToString());
        Assert.Contains("_p", Command(edit, CommandIds.Replace).Header!.ToString());

        static void Check(ItemsControl parent)
        {
            var siblings = parent.Items.OfType<MenuItem>().ToArray();
            var keys = siblings.Select(item => Mnemonic(item.Header as string)).Where(key => key is not null).ToArray();
            Assert.Equal(keys.Length, keys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            foreach (var item in siblings) Check(item);
        }

        static string? Mnemonic(string? header)
        {
            if (header is null) return null;
            for (var index = 0; index + 1 < header.Length; index++)
            {
                if (header[index] != '_') continue;
                if (header[index + 1] == '_') { index++; continue; }
                return header[(index + 1)..(index + 2)];
            }
            return null;
        }
    }

    [AvaloniaFact]
    public void Every_command_is_in_the_palette_and_every_shortcut_hint_follows_the_effective_binding()
    {
        using var f = new DesktopFixture();
        var palette = CommandPaletteModel.Filter(f.Shell.Registry, "").Select(entry => entry.CommandId).ToHashSet(StringComparer.Ordinal);
        Assert.All(f.Shell.Registry.Commands, command => Assert.Contains(command.Id, palette));

        Assert.True(f.Shell.Registry.SetBinding(CommandIds.Replace, "Ctrl+Alt+F12").Succeeded);
        f.Shell.Registry.ClearBinding(CommandIds.Save);
        f.Window.ApplySettings();
        Settle(f.Window);
        var items = CommandSurfaceTests.Entries(f.Window.ApplicationMenu).ToArray();
        foreach (var item in items)
        {
            var effective = item.Tag is string id && f.Shell.Registry.TryGet(id, out _)
                ? MainWindow.DesktopGesture(f.Shell.Registry.GetGesture(id)) : null;
            Assert.Equal(effective?.ToString(), item.InputGesture?.ToString());
        }
        Assert.Null(Assert.Single(items, item => Equals(item.Tag, CommandIds.Save)).InputGesture);
        var tip = ToolTip.GetTip(f.Window.FindControl<ToggleButton>("FindReplaceToggle")!) as string;
        Assert.Contains(Gesture.Describe(f.Shell.Registry.GetGesture(CommandIds.Replace)), tip);
        Assert.DoesNotContain("Ctrl+H", tip);
        Assert.DoesNotContain("Ctrl+S", ToolTip.GetTip(f.Window.GetVisualDescendants().OfType<Button>()
            .First(button => Equals(button.Tag, CommandIds.Save))) as string);
    }

    [AvaloniaFact]
    public void Installed_help_paths_match_actual_nested_menu_routes()
    {
        using var f = new DesktopFixture();
        var help = FeatureCatalog.Search(f.Shell.Registry, null);
        var actual = f.Window.ApplicationMenu.Items.OfType<MenuItem>()
            .SelectMany(root => Paths(root, "")).ToDictionary(pair => pair.id, pair => pair.path);
        Assert.DoesNotContain(CommandIds.Welcome, actual.Keys);
        foreach (var id in new[] { CommandIds.Help, CommandIds.Reset, CommandIds.CommandPalette, CommandIds.Shortcuts, CommandIds.About, CommandIds.NewWorkspaceFile, CommandIds.NewFolder, CommandIds.OpenFolder,
                     CommandIds.OpenWorkspace, CommandIds.CreateWorkspace, CommandIds.PromoteFolder, CommandIds.CloseWorkspace,
                     CommandIds.CloseAllWorkspaces, CommandIds.Rename, CommandIds.MoveDocument, CommandIds.DuplicateDocument,
                     CommandIds.RevealInExplorer, CommandIds.GitDiff, CommandIds.ReloadFromDisk,
                     CommandIds.ReviewSaveFragments, CommandIds.WorkspacePrivacy, CommandIds.ClearFileHistory,
                     CommandIds.ClearWorkspaceHistory, CommandIds.ReopenWithEncoding, CommandIds.ChangeEncoding, CommandIds.ChangeLineEnding,
                     CommandIds.Heading1, CommandIds.InsertTable, CommandIds.LibraryFiles, CommandIds.LibraryRecent })
            Assert.Equal(actual[id], Assert.Single(help, entry => entry.Id == id).MenuPath);
        foreach (var id in new[] { CommandIds.HeadingUp, CommandIds.HeadingDown, CommandIds.ToggleReference })
        {
            Assert.DoesNotContain(id, actual.Keys);
            Assert.Null(Assert.Single(help, entry => entry.Id == id).MenuPath);
        }

        static IEnumerable<(string id, string path)> Paths(MenuItem item, string parent)
        {
            var title = item.Header!.ToString()!.Replace("_", "", StringComparison.Ordinal);
            var path = parent.Length == 0 ? title : parent + " → " + title;
            if (item.Tag is string id && id is not ("System" or "Paper" or "Midnight")) yield return (id, path);
            foreach (var child in item.Items.OfType<MenuItem>())
                foreach (var pair in Paths(child, path)) yield return pair;
        }
    }

    [AvaloniaFact]
    public void Every_command_guide_reports_its_real_menu_route_or_only_the_palette()
    {
        using var fixture = new DesktopFixture();
        var actual = fixture.Window.ApplicationMenu.Items.OfType<MenuItem>()
            .SelectMany(root => Paths(root, ""))
            .Where(item => fixture.Shell.Registry.TryGet(item.id, out _))
            .ToDictionary(item => item.id, item => item.path, StringComparer.Ordinal);
        var guides = FeatureCatalog.Search(fixture.Shell.Registry, null)
            .Where(feature => fixture.Shell.Registry.TryGet(feature.Id, out _))
            .ToDictionary(feature => feature.Id, StringComparer.Ordinal);
        var mismatches = fixture.Shell.Registry.Commands
            .Select(command => (command.Id, Expected: actual.GetValueOrDefault(command.Id), Actual: guides[command.Id].MenuPath))
            .Where(item => item.Expected != item.Actual)
            .Select(item => $"{item.Id}: menu={item.Expected ?? "(none)"}, guide={item.Actual ?? "(none)"}")
            .ToArray();

        Assert.True(mismatches.Length == 0, string.Join(Environment.NewLine, mismatches));

        static IEnumerable<(string id, string path)> Paths(MenuItem item, string parent)
        {
            var title = item.Header?.ToString()?.Replace("_", "", StringComparison.Ordinal) ?? "";
            var path = parent.Length == 0 ? title : parent + " → " + title;
            if (item.Tag is string id) yield return (id, path);
            foreach (var child in item.Items.OfType<MenuItem>())
                foreach (var pair in Paths(child, path)) yield return pair;
        }
    }

    [AvaloniaFact]
    public void Guide_text_does_not_direct_people_to_removed_top_level_menu_entries()
    {
        using var fixture = new DesktopFixture();
        var nestedPaths = fixture.Window.ApplicationMenu.Items.OfType<MenuItem>()
            .SelectMany(root => Paths(root, ""))
            .Where(item => fixture.Shell.Registry.TryGet(item.id, out _))
            .Select(item => item.path.Split(" → ", StringSplitOptions.None))
            .Where(parts => parts.Length > 2)
            .Select(parts => $"{parts[0]} → {parts[^1].TrimEnd('…', '.')}")
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var texts = FeatureCatalog.Search(fixture.Shell.Registry, null)
            .Select(feature => (feature.Id, Text: string.Join(" ", new[]
                { feature.Description, feature.Prerequisite, feature.AdvancedDetails ?? "" }.Concat(feature.Steps))))
            .Concat(BeginnerLessons.For(fixture.Shell.Registry).Select(lesson =>
                (Id: "beginner." + lesson.Id, Text: string.Join(" ", new[]
                    { lesson.When, lesson.Why, lesson.Prerequisite, lesson.Example, lesson.Result, lesson.Troubleshooting }
                    .Concat(lesson.Steps.SelectMany(step => new[] { step.Title, step.Action, step.Expected }))))));
        var stale = texts.SelectMany(text => nestedPaths
                .Where(path => text.Text.Contains(path, StringComparison.Ordinal))
                .Select(path => $"{text.Id}: {path}"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.True(stale.Length == 0, string.Join(Environment.NewLine, stale));

        static IEnumerable<(string id, string path)> Paths(MenuItem item, string parent)
        {
            var title = item.Header?.ToString()?.Replace("_", "", StringComparison.Ordinal) ?? "";
            var path = parent.Length == 0 ? title : parent + " → " + title;
            if (item.Tag is string id) yield return (id, path);
            foreach (var child in item.Items.OfType<MenuItem>())
                foreach (var pair in Paths(child, path)) yield return pair;
        }
    }

    [AvaloniaFact]
    public void Placement_map_matches_installed_commands_routes_mnemonics_and_defaults()
    {
        using var fixture = new DesktopFixture();
        var rows = File.ReadAllLines(Path.Combine(Screenshots.RepositoryRoot, "docs", "command-placement.md"))
            .Where(line => line.StartsWith("| `", StringComparison.Ordinal))
            .Select(line => line.Split('|', StringSplitOptions.TrimEntries))
            .ToDictionary(parts => parts[1].Trim('`'), StringComparer.Ordinal);
        var actual = fixture.Window.ApplicationMenu.Items.OfType<MenuItem>()
            .SelectMany(root => Paths(root, ""))
            .Where(entry => fixture.Shell.Registry.TryGet(entry.id, out _))
            .ToDictionary(entry => entry.id, StringComparer.Ordinal);

        Assert.Equal(fixture.Shell.Registry.Commands.Count, rows.Count);
        foreach (var command in fixture.Shell.Registry.Commands)
        {
            Assert.True(rows.TryGetValue(command.Id, out var row), command.Id);
            var documentedPath = row[2];
            Assert.Equal(command.Title, row[3]);
            Assert.Equal(command.DefaultGesture ?? "-", row[5]);
            if (documentedPath.StartsWith("Settings > ", StringComparison.Ordinal) || documentedPath == "Command Palette")
            {
                Assert.DoesNotContain(command.Id, actual.Keys);
                continue;
            }
            Assert.Equal(actual[command.Id].path, documentedPath);
            Assert.Equal(actual[command.Id].mnemonic, row[4]);
        }

        static IEnumerable<(string id, string path, string mnemonic)> Paths(MenuItem item, string parent)
        {
            var header = item.Header?.ToString() ?? "";
            var title = header.Replace("_", "", StringComparison.Ordinal);
            var path = parent.Length == 0 ? title : parent + " > " + title;
            var marker = header.IndexOf('_');
            var mnemonic = marker >= 0 && marker + 1 < header.Length ? char.ToUpperInvariant(header[marker + 1]).ToString() : "-";
            if (item.Tag is string id) yield return (id, path, mnemonic);
            foreach (var child in item.Items.OfType<MenuItem>())
                foreach (var entry in Paths(child, path)) yield return entry;
        }
    }

    [AvaloniaFact]
    public async Task Grouped_document_actions_keep_real_target_and_reload_behavior()
    {
        using var f = new DesktopFixture();
        var file = Root(f, "File");
        var document = Group(file, "Document actions");
        var recovery = Group(file, "History and recovery");
        var reveal = Command(document, CommandIds.RevealInExplorer);
        var reload = Command(recovery, CommandIds.ReloadFromDisk);
        Assert.True(document.IsEnabled);
        Assert.False(reveal.IsEnabled);
        Assert.False(reload.IsEnabled);
        var path = await f.WriteAsync("grouped-menu.md", "Original\r\n");
        var tab = await f.Shell.OpenFileAsync(path);
        Settle(f.Window);
        Assert.True(reveal.IsEnabled);
        Assert.True(reload.IsEnabled);
        reveal.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(path, Assert.Single(f.Launcher.Revealed));
        await File.WriteAllTextAsync(path, "Changed outside Tern\r\n");
        reload.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        for (var attempt = 0; attempt < 100 && tab!.CurrentText != "Changed outside Tern\r\n"; attempt++)
        { await Task.Delay(10, TestContext.Current.CancellationToken); Settle(f.Window); }
        Assert.Equal("Changed outside Tern\r\n", tab!.CurrentText);
        Assert.Equal(tab.CurrentText, f.Window.EditorControl.Text);
        Assert.Equal("Changed outside Tern\r\n", await File.ReadAllTextAsync(path));
        Assert.False(tab.IsDirty);
    }

    [AvaloniaFact]
    public void Nested_heading_and_table_commands_remain_undoable_and_use_registry_gestures()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument("## Keep these words\n");
        Settle(f.Window);
        f.Window.EditorControl.CaretOffset = 5;
        var heading = Command(Group(Root(f, "Format"), "Paragraph style"), CommandIds.Heading1);
        heading.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Settle(f.Window);
        Assert.Equal("# Keep these words\n", tab.CurrentText);
        f.Window.EditorControl.Document.UndoStack.Undo();
        Assert.Equal("## Keep these words\n", tab.CurrentText);
        var table = Command(Group(Root(f, "Format"), "Table"), CommandIds.InsertTable);
        Assert.True(table.IsEnabled);
        Assert.NotNull(table.InputGesture);
        Assert.Equal(Key.D4, table.InputGesture.Key);
        Assert.True(f.Shell.Registry.SetBinding(CommandIds.InsertTable, "Ctrl+Alt+F12").Succeeded);
        f.Window.ApplySettings();
        Settle(f.Window);
        Assert.Equal(Key.F12, table.InputGesture!.Key);
        Assert.Equal(KeyModifiers.Control | KeyModifiers.Alt, table.InputGesture.KeyModifiers);
    }

    [AvaloniaFact]
    public void Semantic_groups_have_clear_headers_and_clean_separators_with_common_file_actions_direct()
    {
        using var f = new DesktopFixture();
        foreach (var name in new[] { "File", "Edit", "Format", "View" })
        {
            var root = Root(f, name);
            foreach (var group in new[] { root }.Concat(CommandSurfaceTests.Entries(root).Where(item => item.ItemCount > 0)))
            {
                Assert.IsNotType<Separator>(group.Items[0]);
                Assert.IsNotType<Separator>(group.Items[^1]);
                for (var index = 1; index < group.ItemCount; index++)
                    Assert.False(group.Items[index - 1] is Separator && group.Items[index] is Separator);
                Assert.False(string.IsNullOrWhiteSpace(group.Header?.ToString()));
            }
        }
        var file = Root(f, "File");
        Assert.InRange(file.Items.OfType<MenuItem>().Count(), 1, 20);
        foreach (var id in new[] { CommandIds.NewFile, CommandIds.NewFromTemplate, CommandIds.OpenFile,
                     CommandIds.Save, CommandIds.SaveAs, CommandIds.SaveAll, CommandIds.ExportAs, CommandIds.Print, CommandIds.CloseTab })
            Assert.Single(file.Items.OfType<MenuItem>(), item => Equals(item.Tag, id));
        foreach (var title in new[] { "Folders and workspaces", "Document actions", "History and recovery", "Encoding and line endings" })
            Assert.Equal(title, AutomationProperties.GetName(Group(file, title)));
        var view = Root(f, "View");
        Assert.Equal("Library views", AutomationProperties.GetName(Group(view, "Library views")));
        Assert.Contains(view.Items.OfType<MenuItem>(), item => item.Tag is CommandIds.ToggleSidebar && item.ToggleType == MenuItemToggleType.CheckBox);
    }

    [AvaloniaTheory]
    [InlineData(ThemeChoice.Paper)]
    [InlineData(ThemeChoice.Midnight)]
    public async Task Capture_actual_grouped_menu_popups_for_review(ThemeChoice theme)
    {
        using var f = new DesktopFixture();
        f.Shell.Settings.Theme = theme;
        f.Window.ApplyTheme();
        f.Window.ApplySettings();
        var path = await f.WriteAsync("menu-review.md", "# Review note\n\n| Name | Value |\n| --- | --- |\n| Item | One |\n");
        await f.Shell.OpenFileAsync(path);
        var folder = Path.Combine(Screenshots.Folder, "reported-menus", theme.ToString());
        Directory.CreateDirectory(folder);
        var measurements = new List<object>();
        foreach (var name in new[] { "File", "Edit", "Format", "View" })
        {
            var root = Root(f, name);
            root.IsSubMenuOpen = true;
            await Capture(root, name.ToLowerInvariant());
            foreach (var label in name switch
            {
                "File" => new[] { "Folders and workspaces", "Document actions", "History and recovery", "Encoding and line endings" },
                "Format" => new[] { "Paragraph style", "Table" },
                "View" => new[] { "Library views" },
                _ => Array.Empty<string>(),
            })
            {
                var submenu = Group(root, label);
                submenu.IsSubMenuOpen = true;
                await Capture(submenu, name.ToLowerInvariant() + "-" + label.Replace(' ', '-').ToLowerInvariant());
                submenu.IsSubMenuOpen = false;
            }
            root.IsSubMenuOpen = false;
        }
        File.WriteAllText(Path.Combine(folder, "popup-bounds.json"), System.Text.Json.JsonSerializer.Serialize(measurements));

        async Task Capture(MenuItem owner, string name)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Settle(f.Window);
            var child = owner.Items.OfType<MenuItem>().First();
            var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(child));
            popup.UpdateLayout();
            Assert.True(popup.Bounds.Width > 0 && popup.Bounds.Height > 0);
            var actions = owner.Items.OfType<MenuItem>().ToArray();
            var first = actions[0].TranslatePoint(default, popup);
            var last = actions[^1].TranslatePoint(new Point(0, actions[^1].Bounds.Height), popup);
            measurements.Add(new { menu = name, renderHostWidth = popup.Bounds.Width, renderHostHeight = popup.Bounds.Height,
                firstActionTop = first?.Y, lastActionBottom = last?.Y,
                windowWidth = f.Window.Bounds.Width, windowHeight = f.Window.Bounds.Height });
            using var bitmap = popup.CaptureRenderedFrame();
            Assert.NotNull(bitmap);
            using var stream = File.Create(Path.Combine(folder, name + ".png"));
            bitmap.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
    }

    private static MenuItem Root(DesktopFixture fixture, string name) => Assert.Single(
        fixture.Window.ApplicationMenu.Items.OfType<MenuItem>(), item => item.Header?.ToString()?.Replace("_", "", StringComparison.Ordinal) == name);
    private static MenuItem Group(MenuItem root, string title) => Assert.Single(root.Items.OfType<MenuItem>(), item => Equals(item.Header, title));
    private static MenuItem Command(MenuItem root, string id) => Assert.Single(root.Items.OfType<MenuItem>(), item => Equals(item.Tag, id));
    private static void Settle(Window window) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
}
