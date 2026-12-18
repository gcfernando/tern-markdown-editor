using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Styling;
using Tern.App.Commands;
using Tern.App.Help;
using Tern.App.Palette;
using Tern.Desktop.Services;
using Tern.Desktop.Themes;

namespace Tern.Desktop.Views;

/// <summary>Browse commands and edit shortcuts in a private registry until saving succeeds.</summary>
public sealed partial class ShortcutsWindow : Window
{

    private readonly CommandRegistry _registry;
    private readonly CommandRegistry _liveRegistry;
    private readonly Action? _commit;
    private readonly Func<Task>? _commitAsync;
    private readonly Func<Action, Action, Task>? _commitTransactionAsync;
    private readonly List<Control> _commitControls = [];
    internal CommandRegistry WorkingRegistry => _registry;
    private readonly ListBox _list = new();
    private static readonly string[] AllCategories = ["All categories"];
    private static readonly string[] Filters = ["Popular", "All commands", "Customized", "Unassigned"];
    private static readonly string[] Popular =
    [
        CommandIds.Save, CommandIds.OpenFile, CommandIds.NewFile, CommandIds.Find, CommandIds.Undo,
        CommandIds.Bold, CommandIds.Italic, CommandIds.ToggleTask, CommandIds.ToggleTaskAtCaret,
        CommandIds.QuickOpen, CommandIds.CommandPalette, CommandIds.ExportAs
    ];
    private readonly Grid _browser = new() { RowDefinitions = new("Auto,Auto,Auto,*,Auto,Auto") };
    private readonly Decorator _editor = new() { IsVisible = false };
    private readonly TextBlock _empty = GuideParts.Body("No matching commands. Try another search or choose All commands.");
    private readonly ComboBox _filter = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _categories = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _undo = new() { Content = "Undo", IsVisible = false };
    private readonly StackPanel _pending = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly Action<string> _showHelp;
    private readonly Dictionary<string, FeatureHelp> _features;
    private bool _compact;
    private readonly TextBlock _message = MessageTones.Follow(new() { TextWrapping = TextWrapping.Wrap });
    private readonly TextBox _search = new() { PlaceholderText = "Search commands or keys, e.g. Save, Ctrl+S" };
    private Dictionary<string, string> _appliedBindings = [];
    private HashSet<string> _appliedExplicit = [];
    private bool _closingDecision;
    private bool _closeApproved;
    private bool _committing;

    public ShortcutsWindow(CommandRegistry registry, Func<string, Task>? openFeature = null, Func<string, Task>? askAI = null,
        Func<string, CancellationToken, Task<string>>? answerAI = null, Action? commit = null, Func<Task>? commitAsync = null,
        Func<Action, Action, Task>? commitTransactionAsync = null)
    {
        _liveRegistry = registry;
        _registry = new CommandRegistry(registry.Commands);
        _registry.LoadOverrides(registry.Overrides, registry.ExplicitOverrideIds);
        RememberApplied();
        _commit = commit;
        _commitAsync = commitAsync;
        _commitTransactionAsync = commitTransactionAsync;
        DialogParts.Setup(this, "Keyboard shortcuts", 1080, 740, DialogGuidance.Shortcuts,
            sizeFamily: DialogSizeFamily.Shortcuts);
        CanMaximize = true;
        MinWidth = 620;
        MinHeight = 520;
        _showHelp = id => HelpWindow.ShowFor(this, () => new HelpWindow(_registry, id, openFeature, askAI, answerAI), id);
        _features = FeatureCatalog.Search(_registry, null).Where(f => _registry.TryGet(f.Id, out _)).ToDictionary(f => f.Id);
        AutomationProperties.SetName(_search, "Search keyboard shortcuts");
        AutomationProperties.SetName(_list, "Commands and shortcuts");
        AutomationProperties.SetName(_categories, "Shortcut categories");
        AutomationProperties.SetName(_filter, "Shortcut filter");
        AutomationProperties.SetLiveSetting(_message, AutomationLiveSetting.Polite);
        _categories.ItemsSource = AllCategories
            .Concat(registry.Commands.Select(c => c.Category).Distinct().Order())
            .Concat(_registry.QuarantinedBindings.Keys.Any(id => !_registry.TryGet(id, out _)) ? ["Unavailable commands"] : [])
            .ToArray();
        _categories.SelectedIndex = 0;
        _filter.ItemsSource = Filters;
        _filter.SelectedIndex = 0;
        _categories.SelectionChanged += (_, _) =>
        {
            if (_categories.SelectedIndex > 0 && _filter.SelectedIndex == 0) _filter.SelectedIndex = 1;
            else Rebuild(null);
        };
        _filter.SelectionChanged += (_, _) =>
        {
            if (_filter.SelectedIndex == 0) _categories.SelectedIndex = 0;
            Rebuild(null);
        };
        _search.TextChanged += (_, _) => Rebuild(null);
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _list.SelectedItem is not null) { _list.Focus(); e.Handled = true; }
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (_list.SelectedItem is ShortcutRow match) OpenEditor(match);
            }
        };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedItem is ShortcutRow row && e.Source is not Button)
            { e.Handled = true; OpenEditor(row); }
        };
        _list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<ShortcutRow>((row, _) =>
            row is null ? new Grid() : CommandRow(row));
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        _list.Styles.Add(new Style(s => s.OfType<ListBoxItem>())
        {
            Setters = { new Setter(ListBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) }
        });

        var lookup = new Button { Content = "Find by keys" };
        lookup.Click += (_, _) => OpenEditor(null);
        var search = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10, Children = { _search, lookup } };
        Grid.SetColumn(lookup, 1);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        for (var i = 0; i < Filters.Length; i++)
        {
            var index = i;
            var button = new Button { Content = Filters[i] };
            button.Click += (_, _) => _filter.SelectedIndex = index;
            tabs.Children.Add(button);
        }
        void MarkTab()
        {
            for (var i = 0; i < tabs.Children.Count; i++)
            {
                tabs.Children[i].Classes.Set("flat", i != _filter.SelectedIndex);
            }
        }
        MarkTab();
        _filter.SelectionChanged += (_, _) => MarkTab();
        var filters = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 8, Children = { tabs, _filter, _categories } };
        Grid.SetColumn(_categories, 1);
        var more = new Button { Content = "More options" };
        var customized = new Button { Content = "View customized shortcuts" };
        var restore = new Button { Content = "Restore all defaults", Classes = { "danger" } };
        var flyout = new Flyout { Content = GuideParts.Vertical(customized, restore) };
        customized.Click += (_, _) => { flyout.Hide(); _search.Text = ""; _categories.SelectedIndex = 0; _filter.SelectedIndex = 2; };
        restore.Click += async (_, _) => { flyout.Hide(); await RestoreAllAsync(); };
        more.Flyout = flyout;
        var close = new Button { Content = "Close" };
        AutomationProperties.SetName(close, "Close shortcuts");
        close.Click += (_, _) => Close();
        var apply = new Button { Content = "Apply" };
        apply.Click += async (_, _) => { await CommitAsync(); Rebuild(null); };
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => Close();
        _pending.Children.Add(apply);
        _pending.Children.Add(cancel);
        _undo.Click += async (_, _) => await UndoAsync();
        var actions = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8,
            Children = { more, _undo, close, _pending } };
        Grid.SetColumn(_undo, 1);
        Grid.SetColumn(close, 2);
        Grid.SetColumn(_pending, 2);
        _pending.IsVisible = false;
        _undo.HorizontalAlignment = HorizontalAlignment.Left;
        void UpdateActions()
        {
            close.IsVisible = !_pending.IsVisible;
            more.IsVisible = !_pending.IsVisible;
            close.IsDefault = close.IsCancel = close.IsVisible && !_editor.IsVisible;
            apply.IsDefault = cancel.IsCancel = _pending.IsVisible && !_editor.IsVisible;
            close.Classes.Set("accent", close.IsDefault);
            apply.Classes.Set("accent", apply.IsDefault);
        }
        UpdateActions();
        _pending.PropertyChanged += OnVisibilityChanged;
        _editor.PropertyChanged += OnVisibilityChanged;
        void OnVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty) UpdateActions();
        }
        var title = GuideParts.Title("Keyboard shortcuts");
        var status = new ScrollViewer { Content = _message, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var results = new Grid { Children = { _list, _empty } };
        _browser.Children.AddRange([title, search, filters, results, status, actions]);
        for (var i = 0; i < _browser.Children.Count; i++) Grid.SetRow(_browser.Children[i], i);
        _commitControls.AddRange([_browser, _editor]);
        Content = new Grid { Children = { _browser, _editor } };
        if (_registry.QuarantinedBindings.Count > 0)
            _message.Text = "Some saved shortcuts are inactive. Choose Customized to review them.";
        else if (_registry.UnknownProvenanceIds.Count > 0)
            _message.Text = "Earlier assignments were kept. Review them under Customized.";
        void Arrange()
        {
            var compact = ClientSize.Width < GuideParts.Scaled(810);
            var shortWindow = ClientSize.Height < GuideParts.Scaled(530);
            _browser.Margin = new Thickness(compact || shortWindow ? 12 : 24);
            _browser.RowSpacing = shortWindow ? 5 : 12;
            title.IsVisible = !shortWindow;
            tabs.IsVisible = !compact;
            _filter.IsVisible = compact;
            filters.ColumnDefinitions[1].Width = compact ? GridLength.Star : GridLength.Auto;
            status.MaxHeight = Math.Max(40, ClientSize.Height * .14);
            if (_compact == compact) return;
            _compact = compact;
            Rebuild((_list.SelectedItem as ShortcutRow)?.Id);
        }
        SizeChanged += (_, _) => Arrange();
        Opened += (_, _) => { Arrange(); _search.Focus(); };
        Rebuild(null);
        Closing += async (_, e) =>
        {
            if (e.Cancel) return;
            if (_committing) { e.Cancel = true; return; }
            if (_closeApproved || !HasPendingChanges()) return;
            e.Cancel = true;
            if (_closingDecision) return;
            _closingDecision = true;
            try
            {
                var choice = await PromptWindow.AskAsync(this, "Unapplied shortcut changes",
                    "Apply or discard changes made since the last Apply? Previously applied assignments are kept.",
                    ["Apply changes", "Discard changes", "Keep editing"], 2, 2, destructiveIndex: 1);
                if (choice == 1 || choice == 0 && await CommitAsync() && !HasPendingChanges())
                {
                    _closeApproved = true;
                    Close();
                }
                else if (choice == 0 && HasPendingChanges() && _message.Text == "Shortcuts applied.")
                    _message.Text = "Earlier shortcuts were applied. Newer edits are still pending.";
            }
            finally { _closingDecision = false; }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            if (_editor.IsVisible) EndEdit();
            else Close();
            e.Handled = true;
        };
    }

    private void RememberApplied()
    {
        RememberApplied(_registry.Overrides, _registry.ExplicitOverrideIds);
    }

    private void RememberApplied(IReadOnlyDictionary<string, string> bindings, IReadOnlyCollection<string> explicitIds)
    {
        _appliedBindings = bindings.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        _appliedExplicit = explicitIds.ToHashSet(StringComparer.Ordinal);
    }

    private bool HasPendingChanges()
    {
        var current = _registry.Overrides;
        return current.Count != _appliedBindings.Count
            || current.Any(pair => !_appliedBindings.TryGetValue(pair.Key, out var value) || value != pair.Value)
            || !_appliedExplicit.SetEquals(_registry.ExplicitOverrideIds);
    }

    private async Task<bool> CommitAsync()
    {
        if (_committing) return false;
        _committing = true;
        foreach (var control in _commitControls) control.IsEnabled = false;
        _message.Text = "Saving shortcuts...";
        var pendingBindings = _registry.Overrides.ToDictionary();
        var pendingExplicit = _registry.ExplicitOverrideIds;
        Dictionary<string, string>? previous = null;
        IReadOnlyCollection<string>? previousExplicit = null;
        void Apply()
        {
            previous = _liveRegistry.Overrides.ToDictionary();
            previousExplicit = _liveRegistry.ExplicitOverrideIds;
            _liveRegistry.LoadOverrides(pendingBindings, pendingExplicit);
        }
        void Rollback()
        {
            if (previous is not null && previousExplicit is not null)
                _liveRegistry.LoadOverrides(previous, previousExplicit);
        }
        try
        {
            if (_commitTransactionAsync is not null) await _commitTransactionAsync(Apply, Rollback);
            else
            {
                Apply();
                try { _commit?.Invoke(); if (_commitAsync is not null) await _commitAsync(); }
                catch { Rollback(); throw; }
            }
            _previous = (_appliedBindings, _appliedExplicit);
            RememberApplied(pendingBindings, pendingExplicit);
            _message.Text = "Shortcuts applied.";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            _message.Text = "Shortcuts could not be applied. Your pending edits are kept here for retry. " + Tern.App.Shell.UserProblem.Plain(ex);
            return false;
        }
        finally
        {
            _committing = false;
            foreach (var control in _commitControls) control.IsEnabled = true;
            _pending.IsVisible = HasPendingChanges();
            _undo.IsVisible = !_pending.IsVisible && _previous is not null;
        }
    }

    internal sealed record ShortcutRow(string Id, string Title, string Category, string Gesture, bool Customized);
    internal ListBox Commands => _list;
    internal string Message => _message.Text ?? string.Empty;

    private static WrapPanel Keys(string gesture)
    {
        var panel = new WrapPanel { ItemSpacing = 4, LineSpacing = 3 };
        if (gesture.Length == 0) panel.Children.Add(GuideParts.Caption("Not assigned"));
        else foreach (var key in gesture.Split('+'))
        {
            var cap = new Border
            {
                Child = GuideParts.Body(key), Padding = new Thickness(7, 2),
                CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1, 1, 1, 2)
            };
            cap.Bind(Border.BackgroundProperty, cap.GetResourceObservable(ThemeManager.Surface));
            cap.Bind(Border.BorderBrushProperty, cap.GetResourceObservable(ThemeManager.ControlBorder));
            panel.Children.Add(cap);
        }
        return panel;
    }

    private Grid CommandRow(ShortcutRow row)
    {
        var inactive = _registry.QuarantinedBindings.ContainsKey(row.Id);
        var label = row.Title + (inactive ? "  ·  Inactive" : row.Customized ? "  ·  Customized" : "");
        var title = GuideParts.Body(label);
        title.FontWeight = FontWeight.SemiBold;
        var summary = row.Id switch
        {
            CommandIds.Save => "Save the current document.",
            CommandIds.OpenFile => "Open one or more files in separate tabs.",
            CommandIds.NewFile => "Start a blank document.",
            CommandIds.ToggleTask => "Turn selected lines into a checklist.",
            CommandIds.ToggleTaskAtCaret => "Mark a task complete or reopen it.",
            _ => _features.GetValueOrDefault(row.Id)?.Description ?? "Saved command unavailable in this version."
        };
        var end = summary.IndexOf(". ", StringComparison.Ordinal);
        var description = GuideParts.Caption(end >= 0 ? summary[..(end + 1)] : summary);
        description.MaxLines = 2;
        description.TextTrimming = TextTrimming.CharacterEllipsis;
        var text = new StackPanel { Spacing = 2, Children = { title, description } };
        if (row.Customized && _registry.TryGet(row.Id, out var command))
            text.Children.Add(GuideParts.Caption("Default: " + (command.DefaultGesture is null ? "Not assigned" : Gesture.Describe(command.DefaultGesture))));
        var keys = Keys(row.Gesture);
        keys.VerticalAlignment = VerticalAlignment.Center;
        var edit = new Button { Content = inactive ? "Review" : row.Gesture.Length == 0 ? "Add shortcut" : "Change" };
        AutomationProperties.SetName(edit, $"{edit.Content} · {row.Title}");
        edit.Click += (_, _) => OpenEditor(row);
        var grid = new Grid { ColumnDefinitions = new(_compact ? "Auto,*,Auto" : "Auto,*,Auto,Auto"),
            RowDefinitions = new(_compact ? "Auto,Auto" : "Auto"), ColumnSpacing = 12, RowSpacing = 6,
            Margin = new Thickness(3, 5), Children = { text, keys, edit } };
        if (MenuIconExtension.NameFor(row.Id) is { } icon)
            grid.Children.Add(MenuIconExtension.Create(icon));
        Grid.SetColumn(text, 1);
        Grid.SetColumnSpan(text, _compact ? 2 : 1);
        Grid.SetColumn(keys, _compact ? 1 : 2);
        Grid.SetColumn(edit, _compact ? 2 : 3);
        if (_compact) { Grid.SetRow(keys, 1); Grid.SetRow(edit, 1); }
        return grid;
    }

    private void Rebuild(string? select)
    {
        var query = _search.Text?.Trim() ?? "";
        var saved = _registry.Overrides;
        var byKey = Gesture.TryParse(query, out var gesture) ? _registry.FindCommandFor(gesture) : null;
        var rows = _registry.Commands.Select(c => new ShortcutRow(c.Id, c.Title, c.Category,
            Gesture.Describe(_registry.GetGesture(c.Id)), saved.ContainsKey(c.Id) ||
            Gesture.Describe(_registry.GetGesture(c.Id)) != Gesture.Describe(c.DefaultGesture)))
            .Concat(_registry.QuarantinedBindings.Keys.Where(id => !_registry.TryGet(id, out _))
                .Select(id => new ShortcutRow(id, id, "Unavailable commands", "", true)))
            .Where(r => _categories.SelectedIndex == 0 || r.Category == _categories.SelectedItem as string)
            .Where(r => _filter.SelectedIndex switch
            {
                0 => query.Length > 0 || Popular.Contains(r.Id),
                2 => r.Customized,
                3 => r.Gesture.Length == 0 && !_registry.QuarantinedBindings.ContainsKey(r.Id),
                _ => true
            });
        if (query.Length > 0)
        {
            var ranks = CommandPaletteModel.Filter(_registry, query).Select((entry, i) => (entry.CommandId, i))
                .ToDictionary(pair => pair.CommandId, pair => pair.i);
            rows = rows.Where(r => byKey is not null ? r.Id == byKey : ranks.ContainsKey(r.Id)
                || r.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || r.Gesture.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.Id == byKey ? -1 : ranks.GetValueOrDefault(r.Id, int.MaxValue));
        }
        else rows = _filter.SelectedIndex == 0 ? rows.OrderBy(r => Array.IndexOf(Popular, r.Id))
            : rows.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase);
        var result = rows.ToList();
        _list.ItemsSource = result;
        _list.SelectedItem = result.Find(r => r.Id == select) ?? result.FirstOrDefault();
        if (_list.SelectedItem is { } selected) _list.ScrollIntoView(selected);
        _empty.IsVisible = result.Count == 0;
        _pending.IsVisible = HasPendingChanges();
        _undo.IsVisible = !_pending.IsVisible && _previous is not null;
    }

    internal static string AltGrWarning(string? gesture) =>
        Gesture.TryParse(gesture, out var parsed) && parsed.CollidesWithAltGr
            ? " Warning: on keyboard layouts with an AltGr key, Ctrl+Alt+letter or digit types a character (for example ś, ² or @), so this shortcut may not work there."
            : string.Empty;

    /// <summary>Binds <paramref name="gesture"/> to a command; if another command owns it, asks before moving it over.</summary>
    internal async Task<bool> TryAssignAsync(string commandId, string gesture)
    {
        var result = _registry.SetBinding(commandId, gesture);
        if (result.Succeeded)
        {
            _message.Text = "Shortcut ready to apply." + AltGrWarning(gesture);
            Rebuild(commandId);
            return true;
        }

        if (result.Problem == BindingProblem.Conflict && result.ConflictingCommandId is { } other)
        {
            var otherTitle = _registry.TryGet(other, out var definition) ? definition.Title : other;
            var answer = await PromptWindow.AskAsync(this, "Shortcut already in use", $"{gesture} is used by “{otherTitle}”. Move it to this command? Any other saved assignments using these keys will also be unbound.", ["Move shortcut", "Cancel"], 1, 1);
            if (answer == 0)
            {
                var moved = _registry.ForceBinding(commandId, gesture);
                if (!moved.Succeeded) { _message.Text = moved.Detail ?? "That shortcut could not be assigned."; return false; }
                _message.Text = $"Moved from “{otherTitle}”." + AltGrWarning(gesture);
                Rebuild(commandId);
                return true;
            }

            return false;
        }

        _message.Text = result.Detail ?? "That is not a valid shortcut.";
        return false;
    }

}
