using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

internal static class ErrorHelpRow
{
    internal static Control Create(TextBlock message, Button help, DialogActions actions)
    {
        message.TextWrapping = TextWrapping.Wrap;
        message.VerticalAlignment = VerticalAlignment.Center;
        var viewport = new ScrollViewer
        {
            Content = message,
            VerticalAlignment = VerticalAlignment.Center,
            [!Layoutable.MaxHeightProperty] = GuideParts.Space(140).ToBinding(),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        var row = new Grid { Children = { help, viewport, actions } };
        row[!Grid.ColumnSpacingProperty] = GuideParts.Space(12).ToBinding();
        void Arrange()
        {
            var beside = help.IsVisible && row.Bounds.Width >= GuideParts.Scaled(540);
            var compact = help.IsVisible && !beside;
            row.ColumnDefinitions = new(beside ? "3*,2*" : compact ? "Auto,*" : "*");
            row.RowDefinitions = new("Auto,Auto");
            row.RowSpacing = GuideParts.Scaled(8);
            Grid.SetRow(viewport, help.IsVisible ? 1 : 0);
            Grid.SetColumnSpan(viewport, compact ? 2 : 1);
            Grid.SetRow(actions, compact ? 0 : 1);
            Grid.SetColumn(actions, help.IsVisible ? 1 : 0);
        }
        row.SizeChanged += (_, e) => { if (e.WidthChanged) Arrange(); };
        help.PropertyChanged += (_, change) => { if (change.Property == Visual.IsVisibleProperty) Arrange(); };
        Arrange();
        return row;
    }

    internal static Button CreateHelp(Window owner, Func<ConnectionTroubleshooting> snapshot)
    {
        var help = new Button { Content = "Help with this error", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
        help.Click += (_, _) => HelpWindow.ShowFor(owner,
            () => new HelpWindow(Tern.App.Commands.CommandRegistry.CreateDefault(),
                workspace: new AIWorkspaceService(Tern.App.Shell.AppPaths.Default().SettingsDirectory)),
            troubleshooting: snapshot());
        return help;
    }
}
