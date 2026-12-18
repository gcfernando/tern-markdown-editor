using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Tern.App.Commands;
using Tern.Desktop.Themes;

namespace Tern.Desktop.Views;

public sealed partial class ShortcutsWindow
{
    private (Dictionary<string, string> Bindings, HashSet<string> Explicit)? _previous;

    private void EndEdit()
    {
        if (_committing) return;
        _editor.IsVisible = false;
        _editor.Child = null;
        _browser.IsVisible = true;
        _list.Focus();
    }

    private async Task SaveChangeAsync(string? id, string confirmation)
    {
        if (await CommitAsync() && !HasPendingChanges())
            _message.Text = confirmation + (Owner is SettingsWindow ? " Choose Apply in Settings to save." : "");
        Rebuild(id);
        EndEdit();
    }

    private async Task UndoAsync()
    {
        if (_previous is not { } previous || _committing) return;
        _registry.LoadOverrides(previous.Bindings, previous.Explicit);
        if (await CommitAsync())
        {
            _previous = null;
            _message.Text = Owner is SettingsWindow ? "Change undone in Settings." : "Shortcut change undone.";
        }
        Rebuild(null);
    }

    private async Task RestoreAllAsync()
    {
        var count = _registry.Overrides.Count;
        if (count == 0) { _message.Text = "All shortcuts already use their defaults."; return; }
        if (await PromptWindow.AskAsync(this, "Restore all default shortcuts?",
            $"This removes {count} saved shortcut {(count == 1 ? "change" : "changes")}, including inactive assignments. Documents and other settings stay unchanged.",
            ["Restore defaults", "Cancel"], 1, 1, destructiveIndex: 0) != 0) return;
        _registry.ResetAll();
        await SaveChangeAsync(null, "Default shortcuts restored.");
    }

    private void OpenEditor(ShortcutRow? row)
    {
        if (_committing) return;
        var lookup = row is null;
        var known = row is null || _registry.TryGet(row.Id, out _);
        if (row is not null) _list.SelectedItem = row;
        var title = GuideParts.Title(lookup ? "Find by keys" : row!.Title.TrimEnd('…'));
        var details = GuideParts.Body("");
        var binding = GuideParts.Caption("");
        AutomationProperties.SetName(details, "Selected command details");
        AutomationProperties.SetName(binding, "Current and default shortcut");
        var capture = new TextBox { IsReadOnly = true, PlaceholderText = "Press a shortcut now", IsVisible = known };
        AutomationProperties.SetName(capture, lookup ? "Find shortcut" : "New shortcut");
        var feedback = GuideParts.Body("");
        IDisposable? tone = null;
        feedback.DetachedFromVisualTree += (_, _) => tone?.Dispose();
        void Report(string? message, string color)
        {
            feedback.Text = message;
            tone?.Dispose();
            tone = feedback.Bind(TextBlock.ForegroundProperty, feedback.GetResourceObservable(color));
        }
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        var caps = new Decorator();
        var save = new Button { Content = lookup ? "Change shortcut" : "Save", IsEnabled = false,
            IsVisible = known, IsDefault = known, Classes = { "accent" } };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var remove = new Button { Content = "Remove shortcut", IsVisible = row is not null &&
            (row.Gesture.Length > 0 || _registry.QuarantinedBindings.ContainsKey(row.Id)) };
        var reset = new Button { Content = "Restore default", IsVisible = known && row?.Customized == true };
        var help = new Button { Content = "Learn how to use", IsVisible = !lookup && known, Classes = { "flat" } };
        string? target = row?.Id;
        string? candidate = null;
        void Describe(string id)
        {
            if (!_registry.TryGet(id, out var command))
            {
                details.Text = "This command is unavailable. Its saved shortcut is inactive.";
                binding.Text = $"Saved: {_registry.Overrides[id]} · {_registry.QuarantinedBindings[id]}";
                return;
            }
            var feature = _features.GetValueOrDefault(id);
            details.Text = string.Join("\n", new[] { feature?.MenuPath, feature?.Description, feature?.Prerequisite }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            static string Display(string? key) => key is null ? "Not assigned" : Gesture.Describe(key);
            binding.Text = $"Current: {Display(_registry.GetGesture(id))}     Default: {Display(command.DefaultGesture)}";
            if (_registry.QuarantinedBindings.TryGetValue(id, out var reason))
                binding.Text += $"\nInactive: {_registry.Overrides[id]} · {reason}";
        }
        if (target is not null) Describe(target);
        void Record(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift) return;
            e.Handled = true;
            if (e.Key == Key.Escape) { EndEdit(); return; }
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && save.IsEnabled)
            {
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return;
            }
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift
                or Key.RightShift or Key.LWin or Key.RWin) return;
            var m = e.KeyModifiers;
            var raw = new Gesture(m.HasFlag(KeyModifiers.Control), m.HasFlag(KeyModifiers.Alt),
                m.HasFlag(KeyModifiers.Shift), m.HasFlag(KeyModifiers.Meta), e.Key.ToString()).ToString();
            save.IsEnabled = false;
            if (!Gesture.TryParse(raw, out var key))
            {
                candidate = capture.Text = null;
                caps.Child = null;
                if (lookup)
                {
                    target = null;
                    help.IsVisible = false;
                    details.Text = binding.Text = "";
                }
                else save.Content = "Save";
                Report("Choose a recognized key combination.", ThemeManager.Danger);
                return;
            }
            candidate = key.ToString();
            capture.Text = Gesture.Describe(candidate);
            caps.Child = Keys(capture.Text);
            if (lookup)
            {
                target = _registry.FindCommandFor(key);
                details.Text = binding.Text = "";
                save.IsEnabled = help.IsVisible = target is not null;
                if (target is not null && _registry.TryGet(target, out var found))
                {
                    Report(found.Title, ThemeManager.Success);
                    Describe(target);
                }
                else Report("No command uses these keys. Try another shortcut.", ThemeManager.Muted);
                return;
            }
            var check = _registry.CheckBinding(row!.Id, candidate);
            var same = Gesture.TryParse(_registry.GetGesture(row.Id), out var old) && old == key;
            var conflict = check.Problem == BindingProblem.Conflict;
            save.Content = conflict ? "Review move" : "Save";
            save.IsEnabled = !same && (conflict || check.Succeeded);
            var color = same ? ThemeManager.Info : conflict ? ThemeManager.Warning
                : check.Succeeded ? ThemeManager.Success : ThemeManager.Danger;
            Report((same ? "Already assigned to this command." :
                conflict && check.ConflictingCommandId is { } other && _registry.TryGet(other, out var owner)
                    ? $"Already used by {owner.Title.TrimEnd('…')}. Moving these keys will leave that command without a shortcut."
                    : check.Succeeded ? "Available. Press another combination to change it." : check.Detail)
                + AltGrWarning(candidate), color);
            feedback.BringIntoView();
        }
        capture.AddHandler(KeyDownEvent, Record, RoutingStrategies.Tunnel);
        cancel.Click += (_, _) => EndEdit();
        help.Click += (_, _) => { if (target is not null) _showHelp(target); };
        save.Click += async (_, _) =>
        {
            if (_committing || target is null || candidate is null || !save.IsEnabled) return;
            if (lookup)
            {
                _filter.SelectedIndex = 1;
                _categories.SelectedIndex = 0;
                _search.Text = "";
                Rebuild(target);
                if (_list.SelectedItem is ShortcutRow selected) OpenEditor(selected);
                return;
            }
            if (await TryAssignAsync(target, candidate))
                await SaveChangeAsync(target, $"{row!.Title} now uses {Gesture.Describe(candidate)}.");
        };
        remove.Click += async (_, _) =>
        {
            if (!_registry.RemoveUnavailableBinding(row!.Id)) _registry.ClearBinding(row.Id);
            await SaveChangeAsync(row.Id, $"Shortcut removed from {row.Title}.");
        };
        reset.Click += async (_, _) =>
        {
            if (!_registry.TryGet(row!.Id, out var definition)) return;
            var result = _registry.ResetBinding(row.Id);
            if (result.Problem == BindingProblem.Conflict && definition.DefaultGesture is { } defaultKey)
            {
                if (!await TryAssignAsync(row.Id, defaultKey)) return;
                result = _registry.ResetBinding(row.Id);
            }
            if (result.Succeeded) await SaveChangeAsync(row.Id, $"Default restored for {row.Title}.");
            else feedback.Text = result.Detail ?? "Could not restore this shortcut.";
        };
        var instructions = GuideParts.Caption(lookup ? "Press keys to see their command without running it." :
            "Press the new keys together. Escape cancels. Tab moves to the buttons.");
        var body = GuideParts.Vertical(title);
        if (known)
        {
            body.Children.Add(instructions);
            body.Children.Add(capture);
            body.Children.Add(caps);
            body.Children.Add(feedback);
        }
        if (Owner is SettingsWindow && !lookup)
            body.Children.Add(GuideParts.Caption("Changes stay in Settings until you choose Apply there."));
        body.Children.Add(binding);
        body.Children.Add(details);
        body.Children.Add(GuideParts.ButtonRow(help, reset, remove));
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var actions = GuideParts.ButtonRow(save, cancel);
        Grid.SetRow(actions, 1);
        _editor.Child = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 12, Margin = new Thickness(18),
            MaxWidth = GuideParts.Scaled(610), Children = { scroll, actions } };
        _browser.IsVisible = false;
        _editor.IsVisible = true;
        _editor.UpdateLayout();
        if (known) capture.Focus(); else remove.Focus();
    }
}
