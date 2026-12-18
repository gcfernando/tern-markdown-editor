using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tern.Desktop.Themes;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

/// <summary>A small modal window that asks a question and answers with the index of the pressed button.</summary>
public sealed class PromptWindow : Window
{
    private readonly List<Button> _buttons = [];

    public PromptWindow(string title, string message, IReadOnlyList<string> buttons, int defaultIndex = 0, int cancelIndex = -1, int destructiveIndex = -1)
    {
        // A destructive action is never the default button.
        if (defaultIndex == destructiveIndex) defaultIndex = -1;
        DialogParts.Setup(this, title, 520, 360, DialogGuidance.Confirmation, fitContentOnFirstOpen: true,
            sizeFamily: destructiveIndex >= 0 ? DialogSizeFamily.DestructiveConfirmation :
                buttons.Count > 1 ? DialogSizeFamily.Confirmation : DialogSizeFamily.Prompt);
        MaxHeight = 720;
        MinWidth = 360;
        MinHeight = 120;

        for (var i = 0; i < buttons.Count; i++)
        {
            var index = i;
            var button = new Button { Content = buttons[i], MinWidth = 88, MinHeight = 36 };
            AutomationProperties.SetName(button, buttons[i]);
            button.Click += (_, _) => Close(index);
            if (i == defaultIndex)
            {
                button.Classes.Add("accent");
                button.IsDefault = true;
            }
            if (i == cancelIndex) button.IsCancel = true;
            if (i == destructiveIndex) button.Classes.Add("danger");

            _buttons.Add(button);
        }
        Control row;
        if (_buttons.Count == 0) row = GuideParts.ButtonRow();
        else
        {
            var primary = defaultIndex >= 0 && defaultIndex < _buttons.Count ? defaultIndex
                : cancelIndex >= 0 && cancelIndex < _buttons.Count ? cancelIndex : 0;
            var cancel = cancelIndex >= 0 && cancelIndex < _buttons.Count ? cancelIndex : primary;
            row = GuideParts.Actions(_buttons[primary], _buttons[cancel],
                [.. _buttons.Where((_, index) => index != primary && index != cancel)]);
            for (var i = 0; i < _buttons.Count; i++)
            {
                _buttons[i].IsDefault = i == defaultIndex;
                _buttons[i].IsCancel = i == cancelIndex;
                _buttons[i].Classes.Set("accent", i == defaultIndex);
            }
        }

        var messageScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
        };
        // The native title already names the decision. Keep the message and its
        // actions together without duplicate headings or generic instruction text.
        var frame = new Grid
        {
            Margin = new Thickness(20), RowDefinitions = new RowDefinitions("*,Auto"), [!Grid.RowSpacingProperty] = GuideParts.Space(16).ToBinding(),
            Children = { messageScroller, row },
        };
        Grid.SetRow(row, 1);
        frame.SizeChanged += (_, _) =>
        {
            row.Measure(new Size(Math.Max(1, frame.Bounds.Width), double.PositiveInfinity));
            MinHeight = Math.Min(MaxHeight, row.DesiredSize.Height + 56
                + Math.Min(24, ((Control)messageScroller.Content!).DesiredSize.Height));
        };
        Content = frame;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close(cancelIndex);
                e.Handled = true;
            }
        };
        // With no default button, focus the safe choice so Enter or Space can never confirm a destructive action.
        Opened += (_, _) => (defaultIndex >= 0 && defaultIndex < _buttons.Count ? _buttons[defaultIndex]
            : cancelIndex >= 0 && cancelIndex < _buttons.Count ? _buttons[cancelIndex]
            : _buttons.FirstOrDefault(button => !button.Classes.Contains("danger")))?.Focus();
    }

    public static async Task<int> AskAsync(Window owner, string title, string message, IReadOnlyList<string> buttons, int defaultIndex = 0, int cancelIndex = -1, int destructiveIndex = -1)
    {
        var prompt = new PromptWindow(title, message, buttons, defaultIndex, cancelIndex, destructiveIndex);
        Avalonia.Platform.Screen? screen;
        try { screen = owner.Screens.ScreenFromWindow(owner); }
        catch (ObjectDisposedException) { return cancelIndex; }
        if (screen is not null)
        {
            prompt.Width = Math.Min(prompt.Width, Math.Max(1, screen.WorkingArea.Width / screen.Scaling - 32));
            prompt.Height = Math.Min(prompt.Height, Math.Max(1, screen.WorkingArea.Height / screen.Scaling - 64));
        }
        return await prompt.ShowDialog<int?>(owner) ?? cancelIndex;
    }
}

internal static class DialogStyle
{
    public static WindowIcon? AppIcon()
    {
        using var stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://Tern/Assets/tern.ico"));
        return new WindowIcon(stream);
    }
}
