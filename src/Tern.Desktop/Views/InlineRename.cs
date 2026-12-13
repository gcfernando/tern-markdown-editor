using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tern.Desktop.Views;

/// <summary>A name shown as text. Double-click or F2 edits it in place; Enter validates and saves, Escape cancels.</summary>
internal sealed class InlineRename : StackPanel
{
    private readonly TextBlock _label;
    private readonly TextBox _box;
    private readonly TextBlock _problem;
    private readonly Func<string, string?> _commit;
    private string _original;
    private bool _committing;

    public InlineRename(string name, string accessibleName, Func<string, string?> commit, bool emphasized = false)
    {
        _original = name; _commit = commit;
        Focusable = true; Spacing = 2;
        _label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, FontWeight = emphasized ? FontWeight.SemiBold : FontWeight.Normal };
        _box = new TextBox { MaxLength = 80, IsVisible = false };
        _problem = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap };
        _problem[!TextBlock.ForegroundProperty] = _problem.GetResourceObservable(Tern.Desktop.Themes.ThemeManager.Danger).ToBinding();
        AutomationProperties.SetName(this, accessibleName);
        AutomationProperties.SetName(_box, "New name for " + name);
        ToolTip.SetTip(this, "Double-click or press F2 to rename");
        Children.Add(_label); Children.Add(_box); Children.Add(_problem);
        _label.DoubleTapped += (_, e) => { Begin(); e.Handled = true; };
        KeyDown += (_, e) => { if (e.Key == Key.F2 && !_box.IsVisible) { Begin(); e.Handled = true; } };
        // Parent windows may mark Enter handled to stop a default button, so listen even for handled keys.
        _box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key == Key.Escape) { End(); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        _box.LostFocus += (_, _) => { if (!_committing && _problem.IsVisible == false) End(); };
    }

    public bool IsEditing => _box.IsVisible;

    public void Begin()
    {
        _box.Text = _original; _problem.IsVisible = false;
        _label.IsVisible = false; _box.IsVisible = true;
        _box.Focus(); _box.SelectAll();
    }

    private void Commit()
    {
        var value = (_box.Text ?? "").Trim();
        if (value == _original) { End(); return; }
        _committing = true;
        try
        {
            var error = _commit(value);
            if (error is not null) { _problem.Text = error; _problem.IsVisible = true; return; }
            _original = value; _label.Text = value;
            End();
        }
        finally { _committing = false; }
    }

    private void End()
    {
        _problem.IsVisible = false; _box.IsVisible = false; _label.IsVisible = true;
        Focus();
    }
}
