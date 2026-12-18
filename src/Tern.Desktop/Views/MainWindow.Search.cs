using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tern.App.Commands;
using Tern.App.Palette;
using Tern.App.Shell;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private enum SearchArea { All, Files, Headings, Commands, Open, Recent }
    private static readonly string[] CommandGroups = ["All commands", "Suggested", "Favorites", "Recent commands"];
    private static readonly string[] ActivityTerms = ["session activity", "show errors", "show warnings"];

    internal void ShowPalette() => ShowCommands("");

    private void SearchControls(SearchArea area)
    {
        var picker = _picker!;
        picker.Compact = true;
        picker.Input.PlaceholderText = area switch
        {
            SearchArea.All => "Search files, headings or commands…",
            SearchArea.Commands => "What would you like to do? Try “make PDF”…",
            SearchArea.Open => "Search open documents…",
            _ => $"Search {area.ToString().ToLowerInvariant()}…"
        };
        void SwitchTo(SearchArea target)
        {
            if (target == area || !ReferenceEquals(_picker, picker)) return;
            var query = (picker.Input.Text ?? "").TrimStart('#', '>', '@').TrimStart();
            HideOverlay();
            ShowSearch(target, query);
        }
        var tabs = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
        var fields = Enum.GetValues<SearchArea>();
        static string Title(SearchArea target) => target == SearchArea.Open ? "Open tabs" : target.ToString();
        foreach (var target in fields)
        {
            var button = new Button { Content = Title(target) };
            button.Classes.Add(target == area ? "accent" : "flat");
            button.Click += (_, _) => SwitchTo(target);
            tabs.Children.Add(button);
        }
        var scope = new ComboBox { ItemsSource = fields.Select(Title).ToArray(), SelectedIndex = (int)area };
        Avalonia.Automation.AutomationProperties.SetName(scope, "Search in");
        scope.SelectionChanged += (_, _) => { if (scope.SelectedIndex >= 0) SwitchTo(fields[scope.SelectedIndex]); };
        var navigation = new ContentControl();
        picker.Options(navigation);
        var actions = GuideParts.ButtonRow();
        foreach (var (label, id) in new[] { ("New document", CommandIds.NewFile), ("Open file", CommandIds.OpenFile),
                     ("Open folder", CommandIds.OpenFolder), ("Open workspace", CommandIds.OpenWorkspace) })
        {
            var button = new Button { Content = label, Classes = { "flat" }, IsEnabled = CanRunCommand(id) };
            button.Click += (_, _) => RunFromSearch(id);
            actions.Children.Add(button);
        }
        void UpdateActions() => actions.IsVisible = picker.Results.ItemCount == 0
            || picker.Results.SelectedItem is PickerItem { IsEnabled: false };
        picker.Results.SelectionChanged += (_, _) => UpdateActions();
        UpdateActions();
        picker.Footer(actions);
        var help = GuideParts.Caption("");
        picker.Footer(help);
        void ArrangeSearch(double width)
        {
            bool narrow = width < (area == SearchArea.Commands ? 670 : 510) * _shell.Settings.UiScale;
            navigation.Content = narrow ? scope : tabs;
            help.Text = narrow ? "↑ ↓ Navigate    Enter Open    Esc Close"
                : "↑ ↓ Navigate    Enter Open    Esc Close     ·     # Headings    > Commands    @ Open tabs";
        }
        picker.SizeChanged += (_, e) => ArrangeSearch(e.NewSize.Width);
        ArrangeSearch(picker.Bounds.Width > 0 ? picker.Bounds.Width : picker.MaxWidth);
        picker.FitAvailableBounds(OverlayLayer.Bounds.Size);
    }

    private PickerItem[] OpenRows(string query) => _shell.Tabs
        .Where(tab => tab.DisplayName.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(tab => tab == _shown).Take(40)
        .Select(tab => new PickerItem(tab.DisplayName, tab.FilePath ?? "Unsaved document",
            tab == _shown ? "Current" : "Open", tab, Icon: "document_text")).ToArray();

    private void ShowCommands(string initial)
    {
        var categories = CommandGroups
            .Concat(_shell.Registry.Commands.Select(c => c.Category).Distinct().Order()).ToArray();
        var category = new ComboBox { ItemsSource = categories, SelectedIndex = initial.Length == 0 ? 1 : 0, MaxWidth = 280 };
        Avalonia.Automation.AutomationProperties.SetName(category, "Command category");
        ShowPicker("Find a command", initial, query => CommandRows(query.TrimStart('>').TrimStart(),
            query.Length > 0 && category.SelectedIndex == 1 ? "All commands" : category.SelectedItem as string),
            RunPaletteItem, emptyTextProvider: _ => category.SelectedIndex switch
            {
                2 => "Select the star beside a command to add it to Favorites.",
                3 => "Commands you run here will appear in this list.",
                _ => "Try a different word or choose All commands."
            }, commandPalette: true);
        SearchControls(SearchArea.Commands);
        var picker = _picker!;
        picker.Options(category);
        picker.Input.TextChanged += (_, _) =>
        {
            if (!ReferenceEquals(picker, _picker) || picker.Input.Text is not { Length: > 0 } query) return;
            if (query[0] is '#' or '@')
            {
                HideOverlay();
                ShowSearch(query[0] == '#' ? SearchArea.Headings : SearchArea.Open, query[1..]);
            }
            else if (category.SelectedIndex == 1) category.SelectedIndex = 0;
        };
        category.SelectionChanged += (_, _) =>
        {
            picker.RefreshResults();
            picker.Input.Focus();
        };
    }

    private PickerItem[] CommandRows(string query, string? category = null)
    {
        var settings = _shell.Settings;
        var suggested = new List<string>();
        if (_shown is { } tab)
        {
            if (tab.IsChangedOnDisk) suggested.Add(CommandIds.ReloadFromDisk);
            if (tab.Session.HasFile && tab.Session.Baseline is null) suggested.Add(CommandIds.SaveAs);
            if (tab.IsDirty) suggested.Add(CommandIds.Save);
            if (EditorControl.SelectionLength > 0) suggested.AddRange([CommandIds.Copy, CommandIds.Bold, CommandIds.Italic, CommandIds.AskAI]);
            if (CanRunCommand(CommandIds.TableInsertRowBelow)) suggested.AddRange([CommandIds.TableInsertRowBelow, CommandIds.TableInsertColumnRight]);
            suggested.AddRange([CommandIds.Find, CommandIds.ExportAs, CommandIds.Print]);
        }
        suggested.AddRange([CommandIds.NewFile, CommandIds.OpenFile, CommandIds.OpenFolder]);
        IEnumerable<PaletteEntry> commands = CommandPaletteModel.Filter(_shell.Registry, query);
        commands = category switch
        {
            "Suggested" => commands.Where(c => (suggested.Contains(c.CommandId) || settings.FavoriteCommands.Contains(c.CommandId)
                || settings.RecentCommands.Contains(c.CommandId)) && CanRunCommand(c.CommandId)),
            "Favorites" => commands.Where(c => settings.FavoriteCommands.Contains(c.CommandId)),
            "Recent commands" => commands.Where(c => settings.RecentCommands.Contains(c.CommandId)),
            "All commands" or null => commands,
            _ => commands.Where(c => c.Category == category)
        };
        if (string.IsNullOrWhiteSpace(query))
        {
            var priority = category == "Recent commands" ? settings.RecentCommands :
                settings.FavoriteCommands.Concat(suggested).Concat(settings.RecentCommands).Distinct().ToList();
            commands = commands.OrderBy(c =>
            {
                var index = priority.IndexOf(c.CommandId);
                return index < 0 ? int.MaxValue : index;
            });
            if (category == "Suggested") commands = commands.Take(8);
        }
        var rows = commands.Select(c =>
        {
            var id = c.CommandId;
            var reason = CommandDisabledReason(id);
            var detail = settings.FavoriteCommands.Contains(id) ? "Favorite · " + c.Category :
                settings.RecentCommands.Contains(id) ? "Recent · " + c.Category : c.Category;
            return new PickerItem(c.Title, reason ?? detail, c.Shortcut, id, IsEnabled: CanRunCommand(id),
                DisabledReason: reason, Icon: MenuIconExtension.NameFor(id),
                ToggleFavorite: () =>
                {
                    if (!settings.FavoriteCommands.Remove(id)) settings.FavoriteCommands.Add(id);
                    _picker?.RefreshResults();
                    _ = _shell.SaveSettingsAsync();
                }, Favorite: settings.FavoriteCommands.Contains(id));
        }).ToList();
        if (category is null or "All commands" && query.Length >= 3 &&
            ActivityTerms.Any(s => s.StartsWith(query, StringComparison.OrdinalIgnoreCase)))
            rows.Insert(0, new PickerItem("Session activity", "Review progress, warnings and errors", "", SearchArea.Commands, Icon: "history"));
        return rows.ToArray();
    }

    private void RunPaletteItem(PickerItem item)
    {
        if (item.Payload is SearchArea) { HideOverlay(); OnActivityClick(this, new RoutedEventArgs()); return; }
        if (item.Payload is string id) RunFromSearch(id);
    }

    private void RunFromSearch(string id)
    {
        if (!CanRunCommand(id))
        {
            _shell.SetStatus(CommandDisabledReason(id) ?? "This command is unavailable.", StatusSeverity.Info);
            return;
        }
        var recent = _shell.Settings.RecentCommands;
        recent.Remove(id);
        recent.Insert(0, id);
        if (recent.Count > 10) recent.RemoveRange(10, recent.Count - 10);
        HideOverlay();
        Dispatcher.UIThread.Post(async () => await RunCommandAsync(id));
    }
}
