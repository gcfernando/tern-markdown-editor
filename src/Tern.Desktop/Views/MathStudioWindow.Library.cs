using Avalonia.Automation;
using Avalonia.Controls;
using Tern.App.Editing;

namespace Tern.Desktop.Views;

internal sealed partial class MathStudioWindow
{
    private void BuildLibrary()
    {
        var search = new TextBox { PlaceholderText = "Search by name, like area or speed" };
        var categories = EquationLibrary.All.Select(x => x.Topic).Distinct().Prepend("All topics").ToArray();
        var topics = new ComboBox { ItemsSource = categories,
            SelectedIndex = Math.Max(0, Array.IndexOf(categories, Preferences.Topic)), MinWidth = 160 };
        AutomationProperties.SetName(search, "Search formulas");
        AutomationProperties.SetName(topics, "Formula category");
        var list = new ListBox { Height = GuideParts.Scaled(340) };
        AutomationProperties.SetName(list, "Formula library");
        var title = GuideParts.Title("");
        var explanation = GuideParts.Body("");
        var customize = ButtonFor("Customize formula", () =>
        {
            if (_beforeLibrary != null) Remember(_undo, _beforeLibrary);
            _beforeLibrary = null;
            _draft = new(_draft.Source, true, _template);
            _redo.Clear();
            Switch(Page.Build);
        });
        var preview = GuideParts.Card(GuideParts.Vertical(title, explanation, PreviewStage(), customize,
            GuideParts.Caption("Customize to enter your own values, or insert the formula as shown.")));
        var generation = _generation;
        void Select()
        {
            if (_generation != generation) return;
            _template = list.SelectedItem as EquationTemplate;
            title.Text = _template?.Name ?? "No matching formulas";
            explanation.Text = _template?.Description ?? "Try another search or choose All topics.";
            customize.IsEnabled = _template != null;
            if (_template != null) { _draft = new(_template.Latex, true); Review(); }
            else Review();
        }
        void Filter()
        {
            var query = search.Text?.Trim() ?? "";
            var visible = EquationLibrary.All.Where(x => (topics.SelectedIndex == 0 || Equals(topics.SelectedItem, x.Topic))
                && (x.Name + " " + x.Description + " " + x.Topic + " " + x.Parameters).Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            var preferred = _template;
            list.ItemsSource = visible;
            list.SelectedItem = visible.FirstOrDefault(x => x == preferred) ?? visible.FirstOrDefault();
            Select();
        }
        list.SelectionChanged += (_, _) => Select();
        search.TextChanged += (_, _) => Filter();
        topics.SelectionChanged += (_, _) =>
        {
            if (generation != _generation) return;
            Preferences = Preferences with { Topic = topics.SelectedItem as string ?? "All topics" };
            Filter();
        };
        _body.Children.Add(Strong("Choose a formula   ·   " + EquationLibrary.All.Count + " examples"));
        _body.Children.Add(Split(search, topics, "*,Auto"));
        _body.Children.Add(Split(list, preview, "*,*"));
        Filter();
    }
}
