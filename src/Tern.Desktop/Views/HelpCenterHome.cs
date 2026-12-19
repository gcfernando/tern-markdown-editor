using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Tern.App.Commands;
using Tern.App.Help;

namespace Tern.Desktop.Views;

internal sealed class HelpCenterHome : UserControl
{
    internal TextBox Query { get; } = new()
    {
        PlaceholderText = "Ask a question or search for a control…", MaxLength = 8000,
        VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 44
    };

    internal HelpCenterHome(IReadOnlyList<FeatureHelp> all, Action<string> search, Action<string> open,
        Action<string?> browse, Action<string> ask, Action close)
    {
        AutomationProperties.SetName(Query, "Search Help Center");
        static Button Link(string label, Action click)
        {
            var button = new Button { Content = label };
            button.Click += (_, _) => click();
            return button;
        }
        void Find()
        {
            if (string.IsNullOrWhiteSpace(Query.Text)) browse(null);
            else search(Query.Text.Trim());
        }
        var find = Link("Search", Find);
        find.Classes.Add("accent");
        find.IsDefault = true;
        var field = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8, Children = { Query, find } };
        Grid.SetColumn(find, 1);
        Query.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Find();
        };
        var suggestions = new StackPanel { Spacing = 4 };
        void Suggest()
        {
            suggestions.Children.Clear();
            if (string.IsNullOrWhiteSpace(Query.Text)) return;
            var terms = GuideQuery.Words(Query.Text);
            if (terms.Length == 0) return;
            // Keep typing local and cheap. Full article search runs on submission.
            var task = GuideQuery.TaskGuide(terms);
            foreach (var item in all.Where(f => f.Id == task || GuideQuery.Matches(f.Name, terms))
                .OrderByDescending(f => f.Id == task).ThenBy(f => f.Name.Length).Take(4))
                suggestions.Children.Add(Topic(item.Name, item.Id));
        }
        Query.TextChanged += (_, _) => Suggest();
        Button Topic(string label, string id)
        {
            var button = Link(label, () => open(id));
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Classes.Add("flat");
            var text = GuideParts.Body(label);
            var arrow = new VectorIcon { Kind = "ChevronRight", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(arrow, 1);
            button.Content = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12, Children = { text, arrow } };
            AutomationProperties.SetName(button, label);
            return button;
        }
        var popular = GuideParts.Card(GuideParts.Vertical(
            Topic("Write and save my first note", "beginner.write"),
            Topic("Create a checklist and mark tasks done", "help.checklist"),
            Topic("Insert a table", CommandIds.InsertTable),
            Topic("Write an equation with Math Studio", CommandIds.MathEquation),
            Topic("Add a picture", "beginner.images"),
            Topic("Export a PDF", "beginner.pdf"),
            Topic("Change a keyboard shortcut", "help.shortcuts")));
        var categories = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        categories.Children.Add(Link("All features", () => browse(null)));
        categories.Children.Add(Link("Learning courses", () => browse("courses")));
        categories.Children.Add(Link("Troubleshooting", () => browse("Troubleshooting")));
        categories.Children.Add(Link("Controls and tools", () => browse("Controls and tools")));
        categories.Children.Add(Link("Session activity", () => open("controls.activity")));
        categories.Children.Add(Link("Markdown styles", () => open("controls.styles")));
        var askButton = Link("Ask & learn", () => ask(Query.Text ?? ""));
        var exit = Link("Close", close);
        exit.IsCancel = true;
        var topics = GuideParts.Vertical(GuideParts.Title("What would you like to do?"), field,
            GuideParts.Caption("Search installed guides offline. Ask & learn lets you review a question before sending it."),
            suggestions, GuideParts.Title("Popular questions"), popular, GuideParts.Title("Explore Tern"), categories);
        topics.MaxWidth = 860;
        var scroll = new ScrollViewer { Content = topics,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var actions = GuideParts.ButtonRow(askButton, exit);
        Grid.SetRow(actions, 1);
        Content = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 12, Margin = new Thickness(20),
            Children = { scroll, actions } };
    }
}
