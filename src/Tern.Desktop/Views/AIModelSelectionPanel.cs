using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tern.Desktop.Views;

/// <summary>Shared model-selection presentation for API and CLI connections.</summary>
internal static class AIModelSelectionPanel
{
    private sealed class ModelPicker : AutoCompleteBox
    {
        protected override Type StyleKeyOverride => typeof(AutoCompleteBox);
        internal bool OpeningCatalog { get; set; }
    }

    internal static bool OpeningCatalog(AutoCompleteBox picker) => picker is ModelPicker { OpeningCatalog: true };

    internal static AutoCompleteBox CreatePicker(string placeholder)
    {
        var picker = new ModelPicker
        {
            PlaceholderText = placeholder,
            MinimumPrefixLength = 0,
            FilterMode = AutoCompleteFilterMode.Contains,
            IsTextCompletionEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var browse = new Button { Content = "Browse" };
        string? previousValue = null;
        bool browsing = false;
        AutomationProperties.SetName(browse, "Browse " + placeholder);
        browse.Click += (_, _) =>
        {
            previousValue = picker.Text;
            browsing = true;
            picker.OpeningCatalog = true;
            try { picker.Text = ""; }
            finally { picker.OpeningCatalog = false; }
            picker.Focus();
            picker.IsDropDownOpen = true;
        };
        picker.DropDownClosed += (_, _) =>
        {
            if (browsing && string.IsNullOrEmpty(picker.Text)) picker.Text = previousValue;
            browsing = false;
        };
        picker.InnerRightContent = browse;
        return picker;
    }

    internal static Border Create(AutoCompleteBox fast, AutoCompleteBox smart, ComboBox reasoning,
        TextBox customReasoning, Button validateReasoning, Button recommend, Button howItWorks, Control help, TextBlock status,
        TextBlock reasoningNote, TextBlock notes, out Grid modelActions, Control? modelError = null, Button? inspect = null,
        params Control[] stateControls)
    {
        var header = new Grid { ColumnDefinitions = new("*,Auto") };
        header.Children.Add(GuideParts.Title("Choose models"));
        header.Children.Add(howItWorks);
        Grid.SetColumn(howItWorks, 1);
        var content = GuideParts.Vertical(header, help, status);
        foreach (var state in stateControls) content.Children.Add(state);
        content.Children.Add(Label("Fast model", fast));
        content.Children.Add(Label("Smart model", smart));
        if (modelError is not null) content.Children.Add(modelError);
        content.Children.Add(Label("Reasoning", reasoning));
        var customSection = GuideParts.Vertical(Label("Custom reasoning value", customReasoning), GuideParts.ButtonRow(validateReasoning));
        customSection.Bind(Visual.IsVisibleProperty, customReasoning.GetObservable(Visual.IsVisibleProperty));
        content.Children.Add(customSection);
        content.Children.Add(reasoningNote);
        modelActions = new Grid { ColumnDefinitions = new("Auto,*") };
        var recommendations = inspect is null ? GuideParts.ButtonRow(recommend) : GuideParts.ButtonRow(recommend, inspect);
        Grid.SetColumn(recommendations, 1);
        modelActions.Children.Add(recommendations);
        content.Children.Add(modelActions);
        content.Children.Add(notes);
        return GuideParts.Card(content);
    }

    internal static string? CustomProblem(string value, IEnumerable<string?> models,
        Func<string, IReadOnlyList<string>> options)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Enter the exact provider value, or select Provider default in Reasoning.";
        if (!Services.AIWireOptions.IsValidEffort(value)) return "Remove leading or trailing spaces and control characters, then choose Validate reasoning.";
        var reported = models.OfType<string>().Where(model => model.Length > 0).Distinct(StringComparer.Ordinal)
            .Select(model => (Model: model, Levels: options(model))).Where(row => row.Levels.Count > 0).ToArray();
        foreach (var row in reported)
        {
            if (row.Levels.Contains(value, StringComparer.Ordinal)) continue;
            var shared = reported.Skip(1).Aggregate(reported[0].Levels.AsEnumerable(),
                (levels, next) => levels.Intersect(next.Levels, StringComparer.Ordinal)).ToArray();
            var matches = shared.Where(level => WithinOneEdit(value, level)).Take(2).ToArray();
            var fix = matches.Length == 1 ? $"Enter '{matches[0]}' and choose Validate reasoning."
                : shared.Length > 0 ? $"Enter one of these values exactly and choose Validate reasoning: {string.Join(", ", shared)}."
                : "Choose Provider default, or select two models that report a common reasoning level.";
            return $"'{value}' is not a reported reasoning level for {row.Model}. {fix}";
        }
        return null;
    }

    private static bool WithinOneEdit(string left, string right)
    {
        if (left.Length > right.Length) return WithinOneEdit(right, left);
        if (right.Length - left.Length > 1) return false;
        int i = 0, j = 0, edits = 0;
        while (i < left.Length && j < right.Length)
        {
            if (char.ToUpperInvariant(left[i]) == char.ToUpperInvariant(right[j])) { i++; j++; continue; }
            if (++edits > 1) return false;
            if (left.Length == right.Length) i++;
            j++;
        }
        return edits + right.Length - j <= 1;
    }

    internal static void PlaceErrorHelp(Button help, Grid modelActions, Panel pageStack, bool choosingModels)
    {
        Panel destination = choosingModels ? modelActions : pageStack;
        if (ReferenceEquals(help.Parent, destination)) return;
        if (help.Parent is Panel previous) previous.Children.Remove(help);
        if (choosingModels) modelActions.Children.Insert(0, help);
        else pageStack.Children.Add(help);
    }

    internal static Button ErrorHelp(Window owner, Func<string> question)
    {
        var help = new Button { Content = "Help with this error", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
        help.Click += (_, _) => HelpWindow.ShowFor(owner,
            () => new HelpWindow(Tern.App.Commands.CommandRegistry.CreateDefault()), question: question());
        return help;
    }

    private static StackPanel Label(string text, Control control)
    {
        var label = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLabeledBy(control, label);
        return GuideParts.Vertical(label, control);
    }
}
